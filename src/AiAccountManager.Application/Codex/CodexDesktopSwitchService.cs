using System.Security.Cryptography;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Security;
using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Application.Codex;

/// <summary>
/// 保存 Codex Desktop 登入快照，並以「正常關閉、取代 `auth.json`、重新開啟」切換 Desktop 帳號。
/// </summary>
public sealed class CodexDesktopSwitchService : IDisposable {
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(20);
    private readonly IAccountCatalogRepository catalogRepository;
    private readonly ICodexDesktopSnapshotRepository snapshotRepository;
    private readonly ICodexDesktopAuthStore authStore;
    private readonly ICodexDesktopProcessController processController;
    private readonly IIdentityFingerprinter identityFingerprinter;
    private readonly IClock clock;
    private readonly ISessionEndingState sessionEndingState;
    private readonly IBusyCoordinator busyCoordinator;
    private readonly SemaphoreSlim operationGate = new(1, 1);

    /// <summary>
    /// 建立 Codex Desktop 切換服務。
    /// </summary>
    /// <param name="catalogRepository">Codex 帳號 catalog。</param>
    /// <param name="snapshotRepository">Desktop 快照與交易紀錄存放區。</param>
    /// <param name="authStore">Codex Desktop `auth.json` 存取 adapter。</param>
    /// <param name="processController">Codex Desktop 程序控制 adapter。</param>
    /// <param name="identityFingerprinter">產生帳號身分指紋的服務。</param>
    /// <param name="clock">目前 UTC 時間來源。</param>
    /// <param name="sessionEndingState">Windows 工作階段結束狀態。</param>
    /// <param name="busyCoordinator">追蹤進行中作業的協調器。</param>
    public CodexDesktopSwitchService(
        IAccountCatalogRepository catalogRepository,
        ICodexDesktopSnapshotRepository snapshotRepository,
        ICodexDesktopAuthStore authStore,
        ICodexDesktopProcessController processController,
        IIdentityFingerprinter identityFingerprinter,
        IClock clock,
        ISessionEndingState sessionEndingState,
        IBusyCoordinator busyCoordinator
    ) {
        this.catalogRepository = catalogRepository;
        this.snapshotRepository = snapshotRepository;
        this.authStore = authStore;
        this.processController = processController;
        this.identityFingerprinter = identityFingerprinter;
        this.clock = clock;
        this.sessionEndingState = sessionEndingState;
        this.busyCoordinator = busyCoordinator;
    }

    /// <summary>
    /// 於快照或交易狀態變更時發生。
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 讀取已保存快照的帳號與未完成交易，並清除已不在 catalog 的孤立快照。
    /// </summary>
    /// <param name="cancellationToken">取消讀取作業的權杖。</param>
    /// <returns>切換狀態。</returns>
    public async Task<SwitchState> GetStateAsync(CancellationToken cancellationToken) {
        await operationGate.WaitAsync(cancellationToken);
        try {
            IAccountCatalogRepository.Snapshot catalog = await catalogRepository.LoadAsync(cancellationToken);
            IReadOnlySet<Guid> snapshotAccounts = await snapshotRepository.ListAsync(cancellationToken);
            HashSet<Guid> catalogAccounts = catalog.Accounts.Select(account => account.AccountId).ToHashSet();
            JournalReference? journal = await LoadJournalSummaryAsync(cancellationToken);
            HashSet<Guid> retained = [];
            foreach (Guid accountId in snapshotAccounts) {
                bool referencedByJournal = journal is not null
                    && (journal.SourceAccountId == accountId || journal.TargetAccountId == accountId);
                if (catalogAccounts.Contains(accountId)) {
                    retained.Add(accountId);
                } else if (!referencedByJournal) {
                    await snapshotRepository.DeleteAsync(accountId, cancellationToken);
                }
            }

            return new(retained, journal is not null);
        } finally {
            operationGate.Release();
        }
    }

    /// <summary>
    /// 將 Codex Desktop 目前的登入保存為唯一對應帳號的快照。
    /// </summary>
    /// <param name="cancellationToken">取消作業的權杖。</param>
    /// <returns>保存結果。</returns>
    /// <exception cref="OperationCanceledException">應用程式停止接受作業，或保存前被取消。</exception>
    public async Task<OperationResult> CaptureCurrentAsync(CancellationToken cancellationToken) {
        await using OperationScope scope = await EnterOperationAsync(cancellationToken);
        cancellationToken = scope.CancellationToken;
        if (await snapshotRepository.LoadJournalAsync(cancellationToken) is { } journal) {
            ClearJournal(journal);
            return Failed(Outcome.RecoveryRequired, "有尚未完成的 Codex Desktop 切換，請先還原 Desktop 登入。");
        }

        IAccountCatalogRepository.Snapshot catalog = await catalogRepository.LoadAsync(cancellationToken);
        ICodexDesktopAuthStore.ReadResult current = await authStore.ReadAsync(cancellationToken);
        try {
            if (current.Status != CodexLocalAuthReadStatus.Success || current.Content is null || current.Identity is null) {
                return Failed(Outcome.CurrentLoginUnavailable, ReadFailureMessage(current.Status));
            }

            CodexAccountProfile? account = FindUniqueAccount(catalog.Accounts, current.Identity);
            if (account is null) {
                return Failed(
                    Outcome.CurrentLoginNotSaved,
                    "Codex Desktop 目前登入的帳號沒有唯一對應的已保存帳號。請先以同一帳號加入額度帳號。"
                );
            }

            await snapshotRepository.SaveAsync(account.AccountId, current.Content, cancellationToken);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return new(Outcome.Succeeded, account.AccountId, $"已保存 {DisplayName(account)} 的 Codex Desktop 登入。");
        } finally {
            Clear(current.Content);
            current.Identity?.Clear();
        }
    }

    /// <summary>
    /// 將 Codex Desktop 切換為指定帳號，失敗時還原原本的登入。
    /// </summary>
    /// <param name="targetAccountId">目標 Codex 帳號識別碼。</param>
    /// <param name="cancellationToken">取消尚未寫入前作業的權杖。</param>
    /// <returns>切換結果。</returns>
    /// <exception cref="OperationCanceledException">應用程式停止接受作業，或在寫入交易紀錄前被取消且未要求關閉 Codex Desktop。已要求關閉時改回傳 <see cref="Outcome.Cancelled" />。</exception>
    public async Task<OperationResult> SwitchAsync(Guid targetAccountId, CancellationToken cancellationToken) {
        OperationScope scope = await EnterOperationAsync(cancellationToken);
        try {
            return await SwitchCoreAsync(targetAccountId, scope.CancellationToken);
        } finally {
            await scope.DisposeAsync();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 處理尚未完成的切換。`auth.json` 不存在或仍是目標帳號的登入時寫回交易紀錄中的原始內容，已換成其他登入時保留目前內容，完成後刪除交易紀錄；
    /// 無法讀取時不做任何變更並保留紀錄。
    /// </summary>
    /// <param name="cancellationToken">取消作業的權杖。</param>
    /// <returns>還原結果。</returns>
    /// <exception cref="OperationCanceledException">應用程式停止接受作業，或還原前被取消。</exception>
    public async Task<OperationResult> RecoverAsync(CancellationToken cancellationToken) {
        OperationScope scope = await EnterOperationAsync(cancellationToken);
        cancellationToken = scope.CancellationToken;
        try {
            ICodexDesktopSnapshotRepository.SwitchJournal? journal = await snapshotRepository
                .LoadJournalAsync(cancellationToken);
            if (journal is null) {
                return new(Outcome.Succeeded, null, "沒有需要還原的 Codex Desktop 切換。");
            }

            try {
                CodexDesktopProcessStatus status = await processController.GetStatusAsync(cancellationToken);
                if (status != CodexDesktopProcessStatus.NotRunning) {
                    return Failed(
                        Outcome.DesktopNotClosed,
                        "請先完全結束 Codex Desktop（含系統匣），再還原 Desktop 登入。"
                    );
                }

                return await RecoverStoppedAsync(journal, cancellationToken);
            } finally {
                ClearJournal(journal);
            }
        } finally {
            await scope.DisposeAsync();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 刪除指定帳號的 Desktop 快照，用於移除帳號後的清理。
    /// </summary>
    /// <param name="accountId">Codex 帳號識別碼。</param>
    /// <param name="cancellationToken">取消作業的權杖。</param>
    /// <exception cref="OperationCanceledException">應用程式停止接受作業，或刪除前被取消。</exception>
    public async Task ForgetAsync(Guid accountId, CancellationToken cancellationToken) {
        await using (OperationScope scope = await EnterOperationAsync(cancellationToken)) {
            await snapshotRepository.DeleteAsync(accountId, scope.CancellationToken);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose() {
        operationGate.Dispose();
    }

    private async Task<OperationScope> EnterOperationAsync(CancellationToken cancellationToken) {
        // 先等本服務的閘門再取得協調器租約，關閉流程只等待已經開始的作業。停止接受新作業後，取得租約會擲出取消例外。
        await operationGate.WaitAsync(cancellationToken);
        try {
            IOperationLease lease = await busyCoordinator
                .BeginOperationAsync(new BusyOperationOptions(), cancellationToken);
            return new OperationScope(
                operationGate,
                lease,
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.CancellationToken)
            );
        } catch {
            operationGate.Release();
            throw;
        }
    }

    private async Task<OperationResult> RecoverStoppedAsync(
        ICodexDesktopSnapshotRepository.SwitchJournal journal,
        CancellationToken cancellationToken
    ) {
        // 只有讀取接受取消；開始寫入後做完，取消例外因此代表沒有任何變更。
        IAccountCatalogRepository.Snapshot catalog = await catalogRepository.LoadAsync(cancellationToken);
        ICodexDesktopAuthStore.ReadResult current = await authStore.ReadAsync(cancellationToken);
        try {
            if (current.Status == CodexLocalAuthReadStatus.FileMissing) {
                return await RestoreOriginalAsync(journal);
            }

            CodexAccountProfile? account = null;
            if (current.Status == CodexLocalAuthReadStatus.Success
                && current.Content is not null && current.Identity is not null
            ) {
                if (current.Content.AsSpan().SequenceEqual(journal.OriginalAuthContent)) {
                    await EnsureSourceSnapshotAsync(journal, catalog);
                    await snapshotRepository.DeleteJournalAsync(CancellationToken.None);
                    return new(Outcome.Succeeded, journal.SourceAccountId, "已還原切換前的 Codex Desktop 登入。");
                }

                account = FindUniqueAccount(catalog.Accounts, current.Identity)
                    ?? FindSwitchTarget(catalog.Accounts, journal, current.Identity);
                if (account is not null) {
                    await snapshotRepository.SaveAsync(account.AccountId, current.Content, CancellationToken.None);
                    if (account.AccountId == journal.TargetAccountId) {
                        return await RestoreOriginalAsync(journal);
                    }
                }
            } else if (current.Status != CodexLocalAuthReadStatus.UnsupportedAuth) {
                return Failed(
                    Outcome.CurrentLoginUnavailable,
                    $"{ReadFailureMessage(current.Status)}尚未還原。請在 Codex Desktop 重新登入或登出後，再還原 Desktop 登入。"
                );
            }

            // 目前的登入比交易紀錄新，保留不覆寫。
            await EnsureSourceSnapshotAsync(journal, catalog);
            await snapshotRepository.DeleteJournalAsync(CancellationToken.None);
            string message = "已保留 Codex Desktop 目前的登入，未還原切換前的登入。";
            CodexAccountProfile? source = catalog.Accounts
                .FirstOrDefault(candidate => candidate.AccountId == journal.SourceAccountId);
            if (account is null && source is not null) {
                message += $"{DisplayName(source)} 的登入仍保存在本工具。";
            }

            return new(Outcome.Succeeded, account?.AccountId, message);
        } finally {
            Clear(current.Content);
            current.Identity?.Clear();
        }
    }

    private async Task<OperationResult> RestoreOriginalAsync(ICodexDesktopSnapshotRepository.SwitchJournal journal) {
        // 讀取後 Codex Desktop 可能已啟動並更新登入，寫回前再確認一次。
        if (!await IsStoppedAsync(CancellationToken.None)) {
            return Failed(
                Outcome.DesktopNotClosed,
                "Codex Desktop 在還原期間啟動，尚未還原。請完全結束 Codex Desktop（含系統匣）後再試。"
            );
        }

        await authStore.ReplaceAsync(journal.OriginalAuthContent, CancellationToken.None);
        await snapshotRepository.DeleteJournalAsync(CancellationToken.None);
        return new(Outcome.Succeeded, journal.SourceAccountId, "已還原切換前的 Codex Desktop 登入。");
    }

    private async Task EnsureSourceSnapshotAsync(
        ICodexDesktopSnapshotRepository.SwitchJournal journal,
        IAccountCatalogRepository.Snapshot catalog
    ) {
        // 不寫回原始內容就刪除交易紀錄時，紀錄可能是來源帳號登入的唯一副本。既有快照不覆寫。
        if (!catalog.Accounts.Any(account => account.AccountId == journal.SourceAccountId)) {
            return;
        }

        IReadOnlySet<Guid> saved = await snapshotRepository.ListAsync(CancellationToken.None);
        if (!saved.Contains(journal.SourceAccountId)) {
            await snapshotRepository.SaveAsync(
                journal.SourceAccountId,
                journal.OriginalAuthContent,
                CancellationToken.None
            );
        }
    }

    private async Task<OperationResult> SwitchCoreAsync(Guid targetAccountId, CancellationToken cancellationToken) {
        if (await snapshotRepository.LoadJournalAsync(cancellationToken) is { } pending) {
            ClearJournal(pending);
            return Failed(Outcome.RecoveryRequired, "有尚未完成的 Codex Desktop 切換，請先還原 Desktop 登入。");
        }

        IAccountCatalogRepository.Snapshot catalog = await catalogRepository.LoadAsync(cancellationToken);
        CodexAccountProfile? target = catalog.Accounts.FirstOrDefault(account => account.AccountId == targetAccountId);
        if (target is null) {
            return Failed(Outcome.TargetUnavailable, "找不到要切換的 Codex 帳號，請重新載入。");
        }

        byte[]? targetContent = await snapshotRepository.LoadAsync(targetAccountId, cancellationToken);
        byte[]? originalContent = null;
        try {
            if (targetContent is null) {
                return Failed(Outcome.TargetUnavailable, $"{DisplayName(target)} 尚未保存 Codex Desktop 登入。");
            }

            if (!IdentityMatches(authStore.Parse(targetContent), target)) {
                return Failed(Outcome.TargetUnavailable, $"{DisplayName(target)} 的 Desktop 登入資料與帳號身分不符，請重新保存。");
            }

            ICodexDesktopAuthStore.ReadResult before = await authStore.ReadAsync(cancellationToken);
            CodexAccountProfile? source;
            try {
                if (before.Status != CodexLocalAuthReadStatus.Success || before.Identity is null) {
                    return Failed(Outcome.CurrentLoginUnavailable, ReadFailureMessage(before.Status));
                }

                source = FindUniqueAccount(catalog.Accounts, before.Identity);
            } finally {
                Clear(before.Content);
                before.Identity?.Clear();
            }

            if (source is null) {
                return Failed(
                    Outcome.CurrentLoginNotSaved,
                    "Codex Desktop 目前登入的帳號尚未加入本工具。切換會覆蓋這個登入，請先以同一帳號加入額度帳號並保存 Desktop 登入。"
                );
            }

            if (source.AccountId == target.AccountId) {
                return new(Outcome.Succeeded, target.AccountId, $"Codex Desktop 已在使用 {DisplayName(target)}。");
            }

            CodexDesktopProcessStatus status = await processController.GetStatusAsync(cancellationToken);
            if (status == CodexDesktopProcessStatus.Unknown) {
                return Failed(Outcome.DesktopNotClosed, "無法確認 Codex Desktop 的程序狀態，未進行切換。");
            }

            bool relaunch = status == CodexDesktopProcessStatus.Running;
            string? appUserModelId = null;
            cancellationToken.ThrowIfCancellationRequested();
            try {
                if (relaunch) {
                    ICodexDesktopProcessController.CloseResult close = await CloseDesktopAsync(cancellationToken);
                    appUserModelId = close.AppUserModelId;
                    if (!close.Closed) {
                        return Failed(
                            Outcome.DesktopNotClosed,
                            "Codex Desktop 未在時限內結束，未進行切換。請從視窗或系統匣完全結束 Codex Desktop 後重試。"
                        );
                    }
                }

                if (!await IsStoppedAsync(cancellationToken)) {
                    return Failed(Outcome.DesktopNotClosed, "Codex Desktop 在關閉後又重新啟動，未進行切換。");
                }

                ICodexDesktopAuthStore.ReadResult closed = await authStore.ReadAsync(cancellationToken);
                try {
                    if (closed.Status != CodexLocalAuthReadStatus.Success || closed.Content is null
                        || closed.Identity is null || !IdentityMatches(closed.Identity, source)) {
                        return Failed(Outcome.CurrentLoginUnavailable, "關閉 Codex Desktop 後登入資料已改變，未進行切換。");
                    }

                    originalContent = closed.Content.ToArray();
                } finally {
                    Clear(closed.Content);
                    closed.Identity?.Clear();
                }

                await snapshotRepository.SaveAsync(source.AccountId, originalContent, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                ICodexDesktopSnapshotRepository.SwitchJournal journal = new(
                    Guid.NewGuid(),
                    source.AccountId,
                    target.AccountId,
                    originalContent.ToArray(),
                    relaunch,
                    appUserModelId,
                    clock.UtcNow
                );
                try {
                    // 交易紀錄的寫入不接受取消，避免紀錄是否落地取決於存放區的實作。
                    await snapshotRepository.SaveJournalAsync(journal, CancellationToken.None);
                } finally {
                    ClearJournal(journal);
                }
            } catch (OperationCanceledException) when (relaunch && cancellationToken.IsCancellationRequested) {
                // 已要求關閉 Codex Desktop 而登入資料尚未變更。一般關閉時重新開啟，登出或關機時不開。
                string cancelled = "已取消切換，Codex Desktop 登入沒有變更。";
                if (!await RelaunchAsync(relaunch, appUserModelId)) {
                    cancelled += "Codex Desktop 可能已關閉，請手動開啟。";
                }

                return Failed(Outcome.Cancelled, cancelled);
            }

            string? failure = await ApplyTargetAsync(target, targetContent);
            if (failure is not null) {
                (bool restored, string rollbackMessage) = await RollBackAsync(originalContent);
                if (restored) {
                    await RelaunchAsync(relaunch, appUserModelId);
                }

                return Failed(restored ? Outcome.RolledBack : Outcome.RecoveryRequired, $"{failure}{rollbackMessage}");
            }

            await snapshotRepository.DeleteJournalAsync(CancellationToken.None);
            string message = $"Codex Desktop 已切換為 {DisplayName(target)}。";
            if (relaunch && !await RelaunchAsync(relaunch, appUserModelId)) {
                message += "無法自動重新開啟 Codex Desktop，請手動開啟。";
            }

            return new(Outcome.Succeeded, target.AccountId, message);
        } finally {
            Clear(targetContent);
            Clear(originalContent);
        }
    }

    private async Task<ICodexDesktopProcessController.CloseResult> CloseDesktopAsync(
        CancellationToken cancellationToken
    ) {
        // 一般關閉視窗時讓關閉要求做完，才能取得重新開啟所需的 AUMID，等待上限仍是 `CloseTimeout`。
        // 登出或關機時不需要重新開啟，立即取消等待。
        using CancellationTokenSource closeCancellation = new();
        using CancellationTokenRegistration registration = cancellationToken.Register(() => {
            if (sessionEndingState.IsSessionEnding) {
                closeCancellation.Cancel();
            }
        });

        return await processController.CloseGracefullyAsync(CloseTimeout, closeCancellation.Token);
    }

    private async Task<string?> ApplyTargetAsync(CodexAccountProfile target, byte[] targetContent) {
        // 已寫入交易紀錄後不再接受取消，避免停在 `auth.json` 與紀錄不一致的狀態。
        if (!await IsStoppedAsync(CancellationToken.None)) {
            return "Codex Desktop 在切換期間重新啟動，已停止切換。";
        }

        try {
            await authStore.ReplaceAsync(targetContent, CancellationToken.None);
        } catch (Exception failure) when (failure is not OperationCanceledException) {
            return "無法寫入 Codex Desktop 登入檔。";
        }

        ICodexDesktopAuthStore.ReadResult written = await authStore.ReadAsync(CancellationToken.None);
        try {
            if (written.Status != CodexLocalAuthReadStatus.Success || written.Identity is null
                || !IdentityMatches(written.Identity, target)) {
                return "切換後的登入身分與目標帳號不符。";
            }
        } finally {
            Clear(written.Content);
            written.Identity?.Clear();
        }

        if (!await IsStoppedAsync(CancellationToken.None)) {
            return "Codex Desktop 在切換期間重新啟動，已停止切換。";
        }

        return null;
    }

    private async Task<(bool Restored, string Message)> RollBackAsync(byte[] originalContent) {
        if (!await IsStoppedAsync(CancellationToken.None)) {
            return (false, "Codex Desktop 正在執行，無法自動還原；請完全結束 Codex Desktop 後使用「還原 Desktop 登入」。");
        }

        try {
            await authStore.ReplaceAsync(originalContent, CancellationToken.None);
            await snapshotRepository.DeleteJournalAsync(CancellationToken.None);
            return (true, "已還原切換前的登入。");
        } catch (Exception failure) when (failure is not OperationCanceledException) {
            return (false, "自動還原失敗，請使用「還原 Desktop 登入」重試。");
        }
    }

    private async Task<bool> RelaunchAsync(bool relaunch, string? appUserModelId) {
        if (!relaunch) {
            return true;
        }

        // 登出或關機時不重新啟動 Codex Desktop，由呼叫端走啟動失敗的收尾。
        if (string.IsNullOrWhiteSpace(appUserModelId) || sessionEndingState.IsSessionEnding) {
            return false;
        }

        try {
            await processController.LaunchAsync(appUserModelId, CancellationToken.None);
            return true;
        } catch (Exception failure) when (failure is not OperationCanceledException) {
            return false;
        }
    }

    private async Task<bool> IsStoppedAsync(CancellationToken cancellationToken) {
        return await processController.GetStatusAsync(cancellationToken)
            == CodexDesktopProcessStatus.NotRunning;
    }

    private async Task<JournalReference?> LoadJournalSummaryAsync(CancellationToken cancellationToken) {
        ICodexDesktopSnapshotRepository.SwitchJournal? journal = await snapshotRepository
            .LoadJournalAsync(cancellationToken);
        if (journal is null) {
            return null;
        }

        ClearJournal(journal);
        return new JournalReference(journal.SourceAccountId, journal.TargetAccountId);
    }

    private CodexAccountProfile? FindUniqueAccount(
        IReadOnlyList<CodexAccountProfile> accounts,
        CodexLocalAuthIdentity identity
    ) {
        CodexAccountProfile[] matches = accounts.Where(account => IdentityMatches(identity, account)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private CodexAccountProfile? FindSwitchTarget(
        IReadOnlyList<CodexAccountProfile> accounts,
        ICodexDesktopSnapshotRepository.SwitchJournal journal,
        CodexLocalAuthIdentity identity
    ) {
        // 同一身分可能保存成多個帳號，交易紀錄可指出其中哪一個是切換目標。
        // 切換前的帳號也是同一身分時，無法分辨目前的登入屬於哪一方，視為沒有對應。
        CodexAccountProfile[] matches = accounts.Where(account => IdentityMatches(identity, account)).ToArray();
        return Array.Exists(matches, account => account.AccountId == journal.SourceAccountId)
            ? null
            : Array.Find(matches, account => account.AccountId == journal.TargetAccountId);
    }

    private bool IdentityMatches(CodexLocalAuthReadResult result, CodexAccountProfile account) {
        try {
            return result.Status == CodexLocalAuthReadStatus.Success
                && result.Identity is not null
                && IdentityMatches(result.Identity, account);
        } finally {
            result.Identity?.Clear();
        }
    }

    private bool IdentityMatches(CodexLocalAuthIdentity identity, CodexAccountProfile account) {
        string fingerprint = identityFingerprinter.CreateFingerprint(identity.AccountId, identity.Email, "chatgpt");
        return identity.AccountId is not null
            ? string.Equals(account.IdentityFingerprint, fingerprint, StringComparison.Ordinal)
            : string.Equals(account.FallbackIdentityFingerprint, fingerprint, StringComparison.Ordinal);
    }

    private static string ReadFailureMessage(CodexLocalAuthReadStatus status) {
        return status switch {
            CodexLocalAuthReadStatus.FileMissing => "Codex Desktop 尚未登入，找不到本機登入資料。",
            CodexLocalAuthReadStatus.UnsupportedAuth => "Codex Desktop 目前使用不支援的登入方式（例如 API key）。",
            CodexLocalAuthReadStatus.SharingViolation or CodexLocalAuthReadStatus.ChangedDuringRead
                => "Codex Desktop 正在更新登入資料，請稍後重試。",
            _ => "無法讀取 Codex Desktop 的本機登入資料。"
        };
    }

    private static string DisplayName(CodexAccountProfile account) {
        return string.IsNullOrWhiteSpace(account.Alias) ? account.MaskedIdentity : account.Alias;
    }

    private static OperationResult Failed(Outcome outcome, string message) {
        return new(outcome, null, message);
    }

    private static void Clear(byte[]? content) {
        if (content is not null) {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    private static void ClearJournal(ICodexDesktopSnapshotRepository.SwitchJournal journal) {
        CryptographicOperations.ZeroMemory(journal.OriginalAuthContent);
    }

    /// <summary>
    /// 定義 Codex Desktop 保存與切換作業的結果。
    /// </summary>
    public enum Outcome {
        /// <summary>作業完成。</summary>
        Succeeded,

        /// <summary>有未完成的切換交易需要還原。</summary>
        RecoveryRequired,

        /// <summary>無法讀取目前的 Desktop 登入。</summary>
        CurrentLoginUnavailable,

        /// <summary>目前的 Desktop 登入沒有唯一對應的已保存帳號。</summary>
        CurrentLoginNotSaved,

        /// <summary>目標帳號不存在或沒有可用的 Desktop 快照。</summary>
        TargetUnavailable,

        /// <summary>Codex Desktop 未關閉或狀態無法確認。</summary>
        DesktopNotClosed,

        /// <summary>寫入後失敗並已嘗試還原。</summary>
        RolledBack,

        /// <summary>要求關閉 Codex Desktop 之後、寫入交易紀錄之前被取消，登入資料未變更。</summary>
        Cancelled
    }

    /// <summary>
    /// 回傳 Codex Desktop 保存或切換作業的結果。
    /// </summary>
    /// <param name="Outcome">作業結果。</param>
    /// <param name="AccountId">相關的 Codex 帳號識別碼；失敗時可能為 <see langword="null" />。</param>
    /// <param name="Message">可供畫面顯示的結果訊息。</param>
    public sealed record OperationResult(Outcome Outcome, Guid? AccountId, string Message);

    /// <summary>
    /// 描述 Codex Desktop 切換的頁面狀態。
    /// </summary>
    /// <param name="AccountsWithSnapshot">已保存 Desktop 快照的帳號。</param>
    /// <param name="RecoveryRequired">有未完成交易需要還原時為 <see langword="true" />。</param>
    public sealed record SwitchState(IReadOnlySet<Guid> AccountsWithSnapshot, bool RecoveryRequired);

    private sealed record JournalReference(Guid SourceAccountId, Guid TargetAccountId);

    private sealed class OperationScope : IAsyncDisposable {
        private readonly SemaphoreSlim gate;
        private readonly IOperationLease lease;
        private readonly CancellationTokenSource linked;

        public OperationScope(SemaphoreSlim gate, IOperationLease lease, CancellationTokenSource linked) {
            this.gate = gate;
            this.lease = lease;
            this.linked = linked;
        }

        public CancellationToken CancellationToken => linked.Token;

        public async ValueTask DisposeAsync() {
            linked.Dispose();
            await lease.DisposeAsync();
            gate.Release();
        }
    }
}
