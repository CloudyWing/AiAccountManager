using System.Security.Cryptography;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Security;

namespace CloudyWing.AiAccountManager.Application.Claude;

/// <summary>
/// 編排 Claude 帳號的新增流程：清除 Desktop 登入資料、等待使用者登入、保存新帳號或還原原本的登入狀態，
/// 並提供不清除登入資料的「保存目前帳號」。
/// </summary>
public sealed class ClaudeAddAccountService {
    private const string ClearCleanupPendingCode = ClaudeAddAccountSession.ClearCleanupPendingFailureCode;
    private const int MaximumAliasLength = 80;
    private const string SignInIncompleteMessage = "尚未偵測到 Claude Desktop 完成登入。請登入後再按「完成並保存」。";
    private const string DesktopStillRunningMessage = "Claude Desktop 未能正常關閉。請結束 Claude Desktop 後再按「取消」。";
    private const string RecoveryRequiredMessage = "取消沒有完成，請再按一次「取消」。";
    private const string CancelNotRecordedMessage
        = "已還原原本的登入資料，但無法記錄新增帳號已結束，請重新載入後再按「取消」。";
    private const string PreparedNotRecordedMessage
        = "Claude Desktop 的登入資料沒有變動，但無法記錄新增帳號已結束，請重新載入後再按「取消」。";
    private const string CompleteNotRecordedMessage
        = "新帳號已保存，但無法記錄新增帳號已結束，請重新載入後再按「完成並保存」。";
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(20);

    private readonly IClaudeAccountRepository accountRepository;
    private readonly IClaudeDesktopInstallationLocator installationLocator;
    private readonly IClaudeDesktopProcessController processController;
    private readonly IClaudeDesktopProfileStore profileStore;
    private readonly ClaudeDesktopIdentityReader identityReader;
    private readonly ClaudeAccountService accounts;
    private readonly ClaudeOperationGate operationGate;
    private readonly IClock clock;
    private readonly ISessionEndingState sessionEndingState;

    /// <summary>
    /// 建立 Claude 新增帳號流程服務。
    /// </summary>
    /// <param name="accountRepository">Claude profile、快照與流程 journal 存放區。</param>
    /// <param name="installationLocator">Claude Desktop 安裝定位器。</param>
    /// <param name="processController">Claude Desktop 程序控制 adapter。</param>
    /// <param name="profileStore">提供身分讀取、快照擷取與清除交易的 Desktop adapter。</param>
    /// <param name="oauthClient">Claude OAuth profile API client。</param>
    /// <param name="identityFingerprinter">遮蔽 API 回應中的 email。</param>
    /// <param name="accounts">提供保存核心與頁面狀態的 Claude 帳號服務。</param>
    /// <param name="operationGate">Claude 作業閘門。</param>
    /// <param name="clock">目前 UTC 時間來源。</param>
    /// <param name="sessionEndingState">Windows 工作階段結束狀態。</param>
    public ClaudeAddAccountService(
        IClaudeAccountRepository accountRepository,
        IClaudeDesktopInstallationLocator installationLocator,
        IClaudeDesktopProcessController processController,
        IClaudeDesktopProfileStore profileStore,
        IClaudeOAuthClient oauthClient,
        IIdentityFingerprinter identityFingerprinter,
        ClaudeAccountService accounts,
        ClaudeOperationGate operationGate,
        IClock clock,
        ISessionEndingState sessionEndingState
    ) {
        this.accountRepository = accountRepository;
        this.installationLocator = installationLocator;
        this.processController = processController;
        this.profileStore = profileStore;
        this.identityReader = new(profileStore, oauthClient, identityFingerprinter, accountRepository);
        this.accounts = accounts;
        this.operationGate = operationGate;
        this.clock = clock;
        this.sessionEndingState = sessionEndingState;
    }

    /// <summary>
    /// 於新增帳號流程的階段或結果更新時發生。
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 開始新增帳號：必要時關閉 Claude Desktop，清除登入資料後重新啟動，等待使用者登入。
    /// </summary>
    /// <param name="alias">新帳號的別名；空白表示不設定。</param>
    /// <param name="reloginConfirmed">使用者已確認清除尚未保存或已失效的登入資料時為 <see langword="true" />。</param>
    /// <param name="cancellationToken">取消作業的權杖。</param>
    /// <returns>開始結果、可顯示的訊息與需要確認時的原帳號名稱。</returns>
    /// <exception cref="OperationCanceledException">作業被取消。登入資料已清除時，流程先保存為等待登入才擲出，之後仍可完成或取消。</exception>
    public async Task<StartResult> StartAsync(
        string? alias,
        bool reloginConfirmed,
        CancellationToken cancellationToken
    ) {
        string? normalizedAlias = NormalizeAlias(alias);
        if (normalizedAlias is { Length: > MaximumAliasLength }) {
            return new(StartOutcome.Blocked, "帳號別名最多 80 個字元。", null);
        }

        await using ClaudeOperationGate.Lease lease = await operationGate.EnterAsync(cancellationToken);
        StartResult result = await StartCoreAsync(normalizedAlias, reloginConfirmed, lease.CancellationToken);
        if (result.Outcome is StartOutcome.Started or StartOutcome.Failed) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private async Task<StartResult> StartCoreAsync(
        string? alias,
        bool reloginConfirmed,
        CancellationToken token
    ) {
        IClaudeAccountRepository.Snapshot catalog = await accountRepository.LoadProfilesAsync(token);
        ClaudeSwitchTransaction? transaction = await accountRepository.LoadSwitchTransactionAsync(token);
        if (IsSwitchBlocking(transaction)) {
            return new(
                StartOutcome.Blocked,
                "有尚未完成的帳號切換，完成復原或清理後才能新增帳號。",
                null
            );
        }

        ClaudeAddAccountSession? previous = await accountRepository.LoadAddAccountSessionAsync(token);
        if (previous is { IsTerminal: false }) {
            return new(StartOutcome.Blocked, "新增帳號已在進行中。", null);
        }

        // 前一次留下的清除交易逐筆重試；仍清不掉的帶入新流程的日誌，新日誌會覆寫前一筆，
        // 不帶入就無從再清理。清理失敗不擋下新增帳號，之後每次新增帳號前與載入頁面時再試。
        IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup> pendingCleanups = previous is null
            ? []
            : await accounts.RetryClearCleanupsAsync(previous.CollectPendingCleanups(), token);
        if (pendingCleanups.Count > ClaudeAddAccountSession.MaximumPendingCleanups) {
            return new(
                StartOutcome.Blocked,
                "先前新增帳號留下的暫存資料過多且仍無法清除，請稍後再按「新增帳號」。",
                null
            );
        }

        DesktopLocation location = await LocateDesktopAsync(catalog.Profiles, token);
        if (location.Installation is null) {
            return new(StartOutcome.Blocked, "請先開啟 Claude Desktop，再按「新增帳號」。", null);
        }

        if (location.Status == IClaudeDesktopProcessController.ProcessStatus.Unknown) {
            return new(StartOutcome.Blocked, "目前無法確認 Claude Desktop 的狀態，請稍後重試。", null);
        }

        ClaudeDesktopIdentityReader.Result? identity = await ReadIdentityAsync(
            location.Installation,
            catalog.Profiles,
            token
        );
        if (identity is null || identity.Status == ClaudeAccountService.IdentityStatus.Unknown) {
            return new(StartOutcome.Blocked, "目前無法驗證 Claude Desktop 帳號，請稍後重試。", null);
        }

        ClaudeAccountProfile? originalProfile = identity.Status == ClaudeAccountService.IdentityStatus.Verified
            ? identity.MatchedProfile
            : null;
        if (originalProfile is null && !reloginConfirmed) {
            string message = string.IsNullOrWhiteSpace(identity.MaskedEmail)
                ? "目前 Claude Desktop 的帳號尚未保存或登入已失效，清除後要重新登入這個帳號。"
                : $"{identity.MaskedEmail} 尚未保存或登入已失效，清除後要重新登入這個帳號。";
            return new(StartOutcome.ConfirmationRequired, message, identity.MaskedEmail);
        }

        bool desktopWasRunning = location.Status == IClaudeDesktopProcessController.ProcessStatus.Running;
        if (desktopWasRunning && !await CloseAsync(location.Installation, token)) {
            return new(StartOutcome.Failed, "Claude Desktop 未能正常關閉，沒有清除登入資料。", null);
        }

        IClaudeDesktopInstallationLocator.Installation? stopped = await ResolveStoppedAsync(
            location,
            catalog.Profiles,
            token
        );
        if (stopped is null) {
            await RelaunchIfNeededAsync(desktopWasRunning, location.Installation);
            return new(StartOutcome.Failed, "請先開啟 Claude Desktop，再按「新增帳號」。", null);
        }

        Guid? originalProfileId = null;
        long? originalProfileRevision = null;
        if (originalProfile is not null) {
            CaptureOriginal original = await ResaveOriginalAsync(catalog, stopped, originalProfile, token);
            if (original.Installation is null) {
                await RelaunchIfNeededAsync(desktopWasRunning, stopped);
                return new(StartOutcome.Failed, "無法更新目前帳號的保存資料，沒有清除登入資料。", null);
            }

            stopped = original.Installation;
            originalProfileId = original.Profile!.ProfileId;
            originalProfileRevision = original.Profile.ProfileRevision;
        }

        IClaudeDesktopInstallationLocator.Installation? bound = await EnsureBindingAsync(
            stopped,
            catalog.Profiles,
            token
        );
        if (bound?.Binding is null) {
            await RelaunchIfNeededAsync(desktopWasRunning, stopped);
            return new(StartOutcome.Failed, "無法清除 Claude Desktop 的登入資料，已還原原本的狀態。", null);
        }

        return await ClearAndLaunchAsync(
            bound,
            alias,
            originalProfileId,
            originalProfileRevision,
            desktopWasRunning,
            pendingCleanups,
            token
        );
    }

    private async Task<StartResult> ClearAndLaunchAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        string? alias,
        Guid? originalProfileId,
        long? originalProfileRevision,
        bool desktopWasRunning,
        IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup> pendingCleanups,
        CancellationToken token
    ) {
        DateTimeOffset now = clock.UtcNow;
        ClaudeAddAccountSession session = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            installation.InstallationId,
            installation.DataRootFingerprint,
            installation.Binding!,
            originalProfileId,
            originalProfileRevision,
            alias,
            ClaudeAddAccountSession.Stage.Prepared,
            null,
            now,
            now,
            null,
            PendingCleanups: pendingCleanups.Count == 0 ? null : pendingCleanups
        );

        try {
            await accountRepository.SaveAddAccountSessionAsync(session, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // journal 尚未建立，live 檔沒有變動，不需要復原。
            await RelaunchIfNeededAsync(desktopWasRunning, installation);
            return new(StartOutcome.Failed, "無法清除 Claude Desktop 的登入資料，已還原原本的狀態。", null);
        }

        ClaudeAddAccountSession.Stage failedStage = ClaudeAddAccountSession.Stage.Prepared;
        try {
            await profileStore.PrepareClearAuthAsync(installation, session.ClearTransactionId, token);
            failedStage = ClaudeAddAccountSession.Stage.ClearApplyStarted;
            session = await SaveStageAsync(session, ClaudeAddAccountSession.Stage.ClearApplyStarted, null, token);
            await profileStore.ApplyRestoreAsync(installation, session.ClearTransactionId, token);
            session = await SaveStageAsync(session, ClaudeAddAccountSession.Stage.Cleared, null, token);
        } catch (Exception) {
            return await RecoverFailedClearAsync(session, installation, failedStage, desktopWasRunning);
        }

        // 清除交易在流程結束前不提交，備份留作取消時的還原材料。
        // 登入資料已清除，之後的階段寫入不受取消影響，使用者下次仍可完成或取消。
        string message = "";
        const string launchFailedMessage = "Claude Desktop 沒有自動開啟，請自行開啟 Claude Desktop 並登入要加入的帳號。";
        try {
            session = await SaveStageAsync(session, ClaudeAddAccountSession.Stage.LaunchStarted, null, CancellationToken.None);
            if (sessionEndingState.IsSessionEnding) {
                message = launchFailedMessage;
            } else {
                await processController.LaunchAsync(installation, token);
            }
        } catch (Exception) {
            message = launchFailedMessage;
        }

        // 啟動或寫入 LaunchStarted 失敗時仍進入等待登入，使用者可自行開啟 Desktop 後完成或取消。
        await SaveStageAsync(session, ClaudeAddAccountSession.Stage.AwaitingSignIn, null, CancellationToken.None);
        token.ThrowIfCancellationRequested();
        return new(StartOutcome.Started, message, null);
    }

    private async Task<StartResult> RecoverFailedClearAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        ClaudeAddAccountSession.Stage failedStage,
        bool desktopWasRunning
    ) {
        // 回復步驟不受呼叫端取消影響，避免留下清除到一半的 Desktop 資料。
        bool restored = false;
        try {
            if (failedStage == ClaudeAddAccountSession.Stage.ClearApplyStarted) {
                await profileStore.RestoreTransactionAsync(
                    installation,
                    session.ClearTransactionId,
                    false,
                    CancellationToken.None
                );
                // 先記錄已還原，使寫入終態前中斷時，之後的取消不再還原登入資料。
                await SaveStageAsync(
                    session,
                    ClaudeAddAccountSession.Stage.Restored,
                    "clear_failed",
                    CancellationToken.None
                );
                restored = true;
            }

            // 登入資料已還原或從未變動，備份目錄提交失敗時仍結束流程，殘留目錄留待之後清理。
            bool committed = await TryCommitAsync(installation, session.ClearTransactionId);
            await SaveStageAsync(
                session,
                ClaudeAddAccountSession.Stage.Cancelled,
                committed ? "clear_failed" : ClearCleanupPendingCode,
                CancellationToken.None
            );
        } catch (Exception) {
            if (restored) {
                // 登入資料已還原，journal 停在已還原階段，之後按「取消」只會完成提交與終態寫入。
                await RelaunchIfNeededAsync(desktopWasRunning, installation);
                return new(StartOutcome.Failed, "無法清除 Claude Desktop 的登入資料，已還原原本的狀態。", null);
            }

            if (failedStage == ClaudeAddAccountSession.Stage.Prepared) {
                // 登入資料從未變動，不需要還原；journal 停在 Prepared，之後按「取消」即可結束流程。
                await RelaunchIfNeededAsync(desktopWasRunning, installation);
                return new(StartOutcome.Failed, PreparedNotRecordedMessage, null);
            }

            try {
                await SaveStageAsync(
                    session,
                    ClaudeAddAccountSession.Stage.RecoveryRequired,
                    "clear_restore_failed",
                    CancellationToken.None,
                    failedStage
                );
            } catch (Exception) {
                // journal 無法寫入時，下一次進入頁面仍會依既有 journal 的階段顯示復原入口。
            }

            return new(
                StartOutcome.Failed,
                "清除登入資料沒有完成。請在新增帳號視窗按「取消」還原。",
                null
            );
        }

        await RelaunchIfNeededAsync(desktopWasRunning, installation);
        return new(StartOutcome.Failed, "無法清除 Claude Desktop 的登入資料，已還原原本的狀態。", null);
    }

    private async Task<CaptureOriginal> ResaveOriginalAsync(
        IClaudeAccountRepository.Snapshot catalog,
        IClaudeDesktopInstallationLocator.Installation stopped,
        ClaudeAccountProfile matchedProfile,
        CancellationToken token
    ) {
        ClaudeAccountService.CaptureResult saved;
        try {
            saved = await accounts.CaptureResolvedCoreAsync(catalog, stopped, null, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return new(null, null);
        }

        if (saved.Outcome != ClaudeAccountService.CaptureOutcome.Saved
            || saved.Profile is null
            || saved.Profile.ProfileId != matchedProfile.ProfileId) {
            return new(null, null);
        }

        // 保存後以原帳號快照記錄的來源綁定重驗安裝，清除與還原都使用同一份綁定。
        ClaudeAccountProfile.DesktopSnapshot? snapshot = await accountRepository
            .LoadDesktopSnapshotAsync(saved.Profile.ProfileId, token);
        if (snapshot is null) {
            return new(null, null);
        }

        try {
            if (snapshot.RootBinding is not ClaudeDesktopRootBinding binding) {
                return new(null, null);
            }

            IClaudeDesktopInstallationLocator.LocateResult resolved = await installationLocator
                .ResolveBoundAsync(binding, token);
            return resolved.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
                && resolved.Installation?.Binding is not null
                ? new(resolved.Installation, saved.Profile)
                : new(null, null);
        } finally {
            ClearSnapshotBytes(snapshot);
        }
    }

    private async Task<IClaudeDesktopInstallationLocator.Installation?> EnsureBindingAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken token
    ) {
        if (installation.Binding is not null) {
            return installation;
        }

        if (installation.Observation is ClaudeDesktopRootBinding.Observation observation) {
            foreach (ClaudeAccountProfile profile in profiles) {
                ClaudeAccountProfile.DesktopSnapshot? snapshot;
                try {
                    snapshot = await accountRepository.LoadDesktopSnapshotAsync(profile.ProfileId, token);
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    throw;
                } catch (Exception) {
                    // 單一帳號的已保存快照損毀時略過，改用其他帳號的來源綁定或穩定快照。
                    continue;
                }

                if (snapshot is null) {
                    continue;
                }

                try {
                    if (snapshot.RootBinding is not ClaudeDesktopRootBinding savedBinding
                        || !ClaudeDesktopIdentityReader.HasSameSource(observation, savedBinding.Source)) {
                        continue;
                    }

                    IClaudeDesktopInstallationLocator.LocateResult resolved = await installationLocator
                        .ResolveBoundAsync(savedBinding, token);
                    if (resolved.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
                        && resolved.Installation?.Binding is not null) {
                        return resolved.Installation;
                    }
                } finally {
                    ClearSnapshotBytes(snapshot);
                }
            }
        }

        // 沒有可沿用的已保存來源時，以穩定快照記錄的來源綁定為準，不另行推測。
        try {
            await using IClaudeDesktopProfileStore.StableSnapshotLease lease = await profileStore
                .CaptureStableSnapshotAsync(installation, token);
            try {
                return lease.Snapshot.RootBinding is ClaudeDesktopRootBinding captured
                    ? installation with { Binding = captured }
                    : null;
            } finally {
                ClearSnapshotBytes(lease.Snapshot);
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return null;
        }
    }

    private async Task<DesktopLocation> LocateDesktopAsync(
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken token
    ) {
        IClaudeDesktopInstallationLocator.ObservationResult running = await installationLocator
            .ObserveRunningAsync(token);
        if (running.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
            && running.Observation is not null
            && running.Installation is not null
            && running.Installation.Observation == running.Observation) {
            IClaudeDesktopProcessController.ProcessStatus runningStatus = await ReadProcessStatusAsync(
                running.Installation,
                token
            );
            return new(running.Installation, running.Observation, runningStatus);
        }

        IClaudeDesktopInstallationLocator.LocateResult stopped = await accounts
            .ResolveStoppedSourceAsync(null, profiles, token);
        if (stopped.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found || stopped.Installation is null) {
            return new(null, null, IClaudeDesktopProcessController.ProcessStatus.Unknown);
        }

        IClaudeDesktopProcessController.ProcessStatus stoppedStatus = await ReadProcessStatusAsync(
            stopped.Installation,
            token
        );
        return new(stopped.Installation, null, stoppedStatus);
    }

    private async Task<IClaudeDesktopInstallationLocator.Installation?> ResolveStoppedAsync(
        DesktopLocation location,
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken token
    ) {
        if (location.Observation is null) {
            return location.Installation;
        }

        IClaudeDesktopInstallationLocator.LocateResult stopped = await accounts
            .ResolveStoppedSourceAsync(location.Observation, profiles, token);
        return stopped.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
            ? stopped.Installation
            : null;
    }

    private async Task<ClaudeDesktopIdentityReader.Result?> ReadIdentityAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken token
    ) {
        try {
            return await identityReader.ReadAsync(installation, profiles, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return null;
        }
    }

    /// <summary>
    /// 完成新增帳號：關閉 Desktop 後保存使用者剛登入的帳號，提交清除交易並重新開啟 Desktop。
    /// </summary>
    /// <param name="cancellationToken">取消保存前作業的權杖。</param>
    /// <returns>保存結果、保存的 profile 與可供畫面顯示的訊息。</returns>
    public async Task<CompleteResult> CompleteAsync(CancellationToken cancellationToken) {
        await using ClaudeOperationGate.Lease lease = await operationGate.EnterAsync(cancellationToken);
        CompleteResult result = await CompleteCoreAsync(lease.CancellationToken);
        if (result.Outcome != CompleteOutcome.Blocked) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private async Task<CompleteResult> CompleteCoreAsync(CancellationToken token) {
        ClaudeAddAccountSession? loaded = await accountRepository.LoadAddAccountSessionAsync(token);
        if (loaded is not {
            CurrentStage: ClaudeAddAccountSession.Stage.AwaitingSignIn or ClaudeAddAccountSession.Stage.Completing
        }) {
            return new(CompleteOutcome.Blocked, null, "目前沒有等待保存的新增帳號流程。");
        }

        ClaudeAddAccountSession session = await SaveStageAsync(
            loaded,
            ClaudeAddAccountSession.Stage.Completing,
            null,
            token
        );
        IClaudeDesktopInstallationLocator.Installation installation = session.CreateInstallation();
        IClaudeDesktopProcessController.ProcessStatus status = await ReadProcessStatusAsync(installation, token);
        if (status == IClaudeDesktopProcessController.ProcessStatus.Unknown) {
            await ReturnToAwaitingSignInAsync(session, token);
            return new(CompleteOutcome.NotSaved, null, "目前無法確認 Claude Desktop 已關閉，帳號沒有保存，請重試。");
        }

        if (status == IClaudeDesktopProcessController.ProcessStatus.Running && !await CloseAsync(installation, token)) {
            await ReturnToAwaitingSignInAsync(session, token);
            return new(CompleteOutcome.NotSaved, null, "Claude Desktop 未能正常關閉，帳號沒有保存，請重試。");
        }

        IClaudeDesktopInstallationLocator.LocateResult located = await installationLocator
            .ResolveBoundAsync(session.RootBinding, token);
        if (located.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found || located.Installation is null) {
            await ReturnToAwaitingSignInAsync(session, token);
            if (located.FailureCode == "data-layout-unknown") {
                // Cookie 尚未重建代表使用者還沒完成登入，重新開啟 Desktop 讓使用者繼續。
                await TryLaunchAsync(installation);
                return new(CompleteOutcome.SignInIncomplete, null, SignInIncompleteMessage);
            }

            return new(
                CompleteOutcome.NotSaved,
                null,
                "Claude Desktop 的資料與開始新增時不同，帳號沒有保存。請按「取消」結束新增流程。"
            );
        }

        IClaudeDesktopInstallationLocator.Installation resolved = located.Installation;
        IClaudeAccountRepository.Snapshot catalog = await accountRepository.LoadProfilesAsync(token);
        ClaudeDesktopIdentityReader.Result? identity = await ReadIdentityAsync(resolved, catalog.Profiles, token);
        if (identity is null || identity.Status == ClaudeAccountService.IdentityStatus.Unknown) {
            await ReturnToAwaitingSignInAsync(session, token);
            return new(CompleteOutcome.NotSaved, null, "目前無法驗證 Claude Desktop 帳號，帳號沒有保存，請重試。");
        }

        if (identity.Status != ClaudeAccountService.IdentityStatus.Verified) {
            await ReturnToAwaitingSignInAsync(session, token);
            await TryLaunchAsync(resolved);
            return new(CompleteOutcome.SignInIncomplete, null, SignInIncompleteMessage);
        }

        ClaudeAccountService.CaptureResult saved = await accounts
            .CaptureResolvedCoreAsync(catalog, resolved, session.Alias, token);
        if (saved.Outcome != ClaudeAccountService.CaptureOutcome.Saved || saved.Profile is null) {
            await ReturnToAwaitingSignInAsync(session, token);
            return new(CompleteOutcome.NotSaved, null, saved.Message);
        }

        // 先寫入終態再提交，提交完成後「取消」不會再對已刪除的交易目錄還原。
        try {
            session = await SaveStageAsync(
                session,
                ClaudeAddAccountSession.Stage.Completed,
                ClearCleanupPendingCode,
                token
            );
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // 帳號已保存，journal 仍停在 Completing，重新載入後再按「完成並保存」會重入並完成。
            await PublishPageStateAsync(token);
            return new(CompleteOutcome.SavedNotRecorded, saved.Profile, CompleteNotRecordedMessage);
        }

        try {
            await profileStore.CommitTransactionAsync(resolved, session.ClearTransactionId, CancellationToken.None);
            await SaveStageAsync(session, ClaudeAddAccountSession.Stage.Completed, null, CancellationToken.None);
        } catch (Exception) {
            // 保存已完成，殘留的清除交易由下一次開始新增前重試清理。
        }

        bool launched = await TryLaunchAsync(resolved);
        await PublishPageStateAsync(token);
        string displayName = GetDisplayName(saved.Profile);
        return launched
            ? new(CompleteOutcome.Saved, saved.Profile, $"已保存 {displayName}，Claude Desktop 已重新開啟。")
            : new(
                CompleteOutcome.SavedLaunchFailed,
                saved.Profile,
                $"已保存 {displayName}，但 Claude Desktop 沒有自動開啟，請自行開啟。"
            );
    }

    /// <summary>
    /// 取消新增帳號：關閉 Desktop，還原清除前的登入資料後重新開啟 Desktop。
    /// </summary>
    /// <param name="cancellationToken">取消還原前作業的權杖。</param>
    /// <returns>還原結果與可供畫面顯示的訊息。</returns>
    public async Task<CancelResult> CancelAsync(CancellationToken cancellationToken) {
        await using ClaudeOperationGate.Lease lease = await operationGate.EnterAsync(cancellationToken);
        CancelResult result = await CancelCoreAsync(lease.CancellationToken);
        if (result.Outcome != CancelOutcome.Blocked) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private async Task<CancelResult> CancelCoreAsync(CancellationToken token) {
        ClaudeAddAccountSession? session = await accountRepository.LoadAddAccountSessionAsync(token);
        if (session is null || session.IsTerminal) {
            return new(CancelOutcome.Blocked, "目前沒有進行中的新增帳號流程。");
        }

        IClaudeDesktopInstallationLocator.Installation installation = session.CreateInstallation();
        ClaudeAddAccountSession.Stage effectiveStage = session.CurrentStage == ClaudeAddAccountSession.Stage.RecoveryRequired
            ? session.RecoveryFromStage ?? ClaudeAddAccountSession.Stage.CancelStarted
            : session.CurrentStage;
        return effectiveStage switch {
            ClaudeAddAccountSession.Stage.Prepared => await CancelPreparedAsync(session, installation, token),
            ClaudeAddAccountSession.Stage.ClearApplyStarted => await CancelInterruptedClearAsync(
                session,
                installation,
                token
            ),
            ClaudeAddAccountSession.Stage.Restored => await CancelRestoredAsync(session, installation, token),
            _ => await CancelClearedAsync(session, installation, token)
        };
    }

    private async Task<CancelResult> CancelPreparedAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        // live 檔尚未變動，交易目錄可能還沒建立，只清理暫存，不還原；清理失敗時留待之後再清。
        bool committed = await TryCommitAsync(installation, session.ClearTransactionId);
        if (await ReadProcessStatusAsync(installation, token) == IClaudeDesktopProcessController.ProcessStatus.NotRunning) {
            await TryLaunchAsync(installation);
        }

        if (!await TrySaveTerminalAsync(
            session,
            ClaudeAddAccountSession.Stage.Cancelled,
            committed ? null : ClearCleanupPendingCode
        )) {
            await PublishPageStateAsync(token);
            return new(CancelOutcome.RestoredNotRecorded, PreparedNotRecordedMessage);
        }

        await PublishPageStateAsync(token);
        return new(CancelOutcome.RestoredOriginal, "已取消新增帳號，Claude Desktop 的登入資料沒有變動。");
    }

    private async Task<CancelResult> CancelInterruptedClearAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        if (!await EnsureStoppedAsync(installation, token)) {
            return new(CancelOutcome.DesktopStillRunning, DesktopStillRunningMessage);
        }

        try {
            await profileStore.RestoreTransactionAsync(
                installation,
                session.ClearTransactionId,
                true,
                CancellationToken.None
            );
            // 先記錄已還原，寫入終態前中斷時，下一次取消不再還原登入資料。
            await SaveStageAsync(session, ClaudeAddAccountSession.Stage.Restored, null, CancellationToken.None);
        } catch (Exception) {
            await MarkRecoveryRequiredAsync(session, ClaudeAddAccountSession.Stage.ClearApplyStarted);
            return new(CancelOutcome.RecoveryRequired, RecoveryRequiredMessage);
        }

        // 登入資料已還原，備份目錄提交失敗時仍結束流程，殘留目錄留待之後清理。
        bool committed = await TryCommitAsync(installation, session.ClearTransactionId);
        await TryLaunchAsync(installation);
        if (!await TrySaveTerminalAsync(
            session,
            ClaudeAddAccountSession.Stage.Cancelled,
            committed ? null : ClearCleanupPendingCode
        )) {
            await PublishPageStateAsync(token);
            return new(CancelOutcome.RestoredNotRecorded, CancelNotRecordedMessage);
        }

        await PublishPageStateAsync(token);
        return new(CancelOutcome.RestoredOriginal, "新增帳號沒有完成，已還原 Claude Desktop 原本的登入資料。");
    }

    private async Task<CancelResult> CancelClearedAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        ClaudeAddAccountSession cancelling = await SaveStageAsync(
            session,
            ClaudeAddAccountSession.Stage.CancelStarted,
            null,
            token
        );
        if (!await EnsureStoppedAsync(installation, token)) {
            await SaveStageAsync(
                session,
                session.CurrentStage,
                session.FailureCode,
                token,
                session.RecoveryFromStage
            );
            return new(CancelOutcome.DesktopStillRunning, DesktopStillRunningMessage);
        }

        try {
            // 還原內容為清除前的 config.json 與 Cookie 檔，流程中登入的帳號由此一併覆蓋。
            await profileStore.RestoreTransactionAsync(
                installation,
                session.ClearTransactionId,
                true,
                CancellationToken.None
            );
            // 先記錄已還原，寫入終態失敗時，下一次取消不再還原登入資料。
            await SaveStageAsync(cancelling, ClaudeAddAccountSession.Stage.Restored, null, CancellationToken.None);
        } catch (Exception) {
            await MarkRecoveryRequiredAsync(cancelling, ClaudeAddAccountSession.Stage.CancelStarted);
            return new(CancelOutcome.RecoveryRequired, RecoveryRequiredMessage);
        }

        // 登入資料已還原，備份目錄提交失敗時仍結束流程，殘留目錄留待之後清理。
        bool committed = await TryCommitAsync(installation, session.ClearTransactionId);
        bool launched = await TryLaunchAsync(installation);
        return await FinishRestoredCancelAsync(
            cancelling,
            installation,
            launched,
            committed ? null : ClearCleanupPendingCode,
            token
        );
    }

    private async Task<CancelResult> CancelRestoredAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        // 登入資料已還原，不再還原；交易目錄已提交而不存在時，提交為不需處理的重複清理，
        // 提交失敗時仍結束流程，殘留目錄留待之後清理。
        bool committed = await TryCommitAsync(installation, session.ClearTransactionId);
        IClaudeDesktopProcessController.ProcessStatus status = await ReadProcessStatusAsync(installation, token);
        bool launched = status == IClaudeDesktopProcessController.ProcessStatus.Running
            || await TryLaunchAsync(installation);
        return await FinishRestoredCancelAsync(
            session,
            installation,
            launched,
            committed ? null : ClearCleanupPendingCode,
            token
        );
    }

    private async Task<CancelResult> FinishRestoredCancelAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        bool launched,
        string? failureCode,
        CancellationToken token
    ) {
        CancelResult result;
        if (session.HasOriginalSnapshot) {
            result = await VerifyOriginalAsync(session, installation, launched, token);
        } else if (launched) {
            result = new(CancelOutcome.RestoredPrevious, "已取消新增帳號，Claude Desktop 已還原為清除前的登入狀態。");
        } else {
            result = new(
                CancelOutcome.RestoredUnverified,
                "已還原清除前的登入資料，但 Claude Desktop 沒有自動開啟，請自行開啟。"
            );
        }

        bool recorded = await TrySaveTerminalAsync(session, ClaudeAddAccountSession.Stage.Cancelled, failureCode);
        await PublishPageStateAsync(token);
        return recorded ? result : new(CancelOutcome.RestoredNotRecorded, CancelNotRecordedMessage);
    }

    private async Task<CancelResult> VerifyOriginalAsync(
        ClaudeAddAccountSession session,
        IClaudeDesktopInstallationLocator.Installation installation,
        bool launched,
        CancellationToken token
    ) {
        const string unverifiedMessage = "已還原原帳號的登入資料，但無法確認 Claude Desktop 已登入原帳號。請按「重新讀取身分」確認。";
        if (!launched) {
            return new(CancelOutcome.RestoredUnverified, unverifiedMessage);
        }

        IClaudeAccountRepository.Snapshot catalog = await accountRepository.LoadProfilesAsync(token);
        ClaudeDesktopIdentityReader.Result? identity = await ReadIdentityAsync(installation, catalog.Profiles, token);
        if (identity is { Status: ClaudeAccountService.IdentityStatus.Verified, MatchedProfile: not null }
            && identity.MatchedProfile.ProfileId == session.OriginalProfileId) {
            return new(
                CancelOutcome.RestoredOriginal,
                $"已取消新增帳號，Claude Desktop 已切回 {GetDisplayName(identity.MatchedProfile)}。"
            );
        }

        if (identity is not null
            && (identity.Status == ClaudeAccountService.IdentityStatus.ReauthenticationRequired
                || identity.FailureDetail == ClaudeDesktopIdentityReader.RejectedDetail)) {
            return new(
                CancelOutcome.RestoredUnverified,
                "已還原原帳號，但原帳號保存的登入資料已失效。請用「新增帳號」重新登入這個帳號。"
            );
        }

        return new(CancelOutcome.RestoredUnverified, unverifiedMessage);
    }

    private async Task<bool> EnsureStoppedAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        IClaudeDesktopProcessController.ProcessStatus status = await ReadProcessStatusAsync(installation, token);
        return status switch {
            IClaudeDesktopProcessController.ProcessStatus.NotRunning => true,
            IClaudeDesktopProcessController.ProcessStatus.Running => await CloseAsync(installation, token),
            _ => false
        };
    }

    private async Task MarkRecoveryRequiredAsync(
        ClaudeAddAccountSession session,
        ClaudeAddAccountSession.Stage recoveryFromStage
    ) {
        try {
            await SaveStageAsync(
                session,
                ClaudeAddAccountSession.Stage.RecoveryRequired,
                "restore_failed",
                CancellationToken.None,
                recoveryFromStage
            );
        } catch (Exception) {
            // journal 無法更新時保留既有階段，使用者再按一次「取消」仍會重試還原。
        }
    }

    private Task ReturnToAwaitingSignInAsync(ClaudeAddAccountSession session, CancellationToken token) {
        return SaveStageAsync(session, ClaudeAddAccountSession.Stage.AwaitingSignIn, null, token);
    }

    /// <summary>
    /// 保存 Desktop 目前已通過驗證的帳號，不清除登入資料；Desktop 原本執行中時保存後重新開啟。
    /// </summary>
    /// <param name="alias">帳號別名；空白表示沿用既有別名或不設定。</param>
    /// <param name="cancellationToken">取消保存前作業的權杖。</param>
    /// <returns>保存結果、保存的 profile 與可供畫面顯示的訊息。</returns>
    public async Task<SaveCurrentResult> SaveCurrentAsync(string? alias, CancellationToken cancellationToken) {
        string? normalizedAlias = NormalizeAlias(alias);
        if (normalizedAlias is { Length: > MaximumAliasLength }) {
            return new(SaveCurrentOutcome.Blocked, null, "帳號別名最多 80 個字元。");
        }

        await using ClaudeOperationGate.Lease lease = await operationGate.EnterAsync(cancellationToken);
        SaveCurrentResult result = await SaveCurrentCoreAsync(normalizedAlias, lease.CancellationToken);
        if (result.Outcome is SaveCurrentOutcome.Saved or SaveCurrentOutcome.SavedLaunchFailed
            or SaveCurrentOutcome.Failed) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private async Task<SaveCurrentResult> SaveCurrentCoreAsync(string? alias, CancellationToken token) {
        IClaudeAccountRepository.Snapshot catalog = await accountRepository.LoadProfilesAsync(token);
        ClaudeSwitchTransaction? transaction = await accountRepository.LoadSwitchTransactionAsync(token);
        if (IsSwitchBlocking(transaction)) {
            return new(
                SaveCurrentOutcome.Blocked,
                null,
                "有尚未完成的帳號切換，完成復原或清理後才能保存帳號。"
            );
        }

        ClaudeAddAccountSession? session = await accountRepository.LoadAddAccountSessionAsync(token);
        if (session is { IsTerminal: false }) {
            return new(SaveCurrentOutcome.Blocked, null, "新增帳號進行中，完成或取消後才能保存目前帳號。");
        }

        DesktopLocation location = await LocateDesktopAsync(catalog.Profiles, token);
        if (location.Installation is null) {
            return new(SaveCurrentOutcome.Blocked, null, "請先開啟 Claude Desktop，再按「保存目前帳號」。");
        }

        if (location.Status == IClaudeDesktopProcessController.ProcessStatus.Unknown) {
            return new(SaveCurrentOutcome.Blocked, null, "目前無法確認 Claude Desktop 的狀態，請稍後重試。");
        }

        ClaudeDesktopIdentityReader.Result? identity = await ReadIdentityAsync(
            location.Installation,
            catalog.Profiles,
            token
        );
        if (identity is not { Status: ClaudeAccountService.IdentityStatus.Verified }) {
            return new(SaveCurrentOutcome.Blocked, null, "Claude Desktop 目前的帳號沒有通過驗證，沒有保存。");
        }

        bool desktopWasRunning = location.Status == IClaudeDesktopProcessController.ProcessStatus.Running;
        if (desktopWasRunning && !await CloseAsync(location.Installation, token)) {
            return new(SaveCurrentOutcome.Failed, null, "Claude Desktop 未能正常關閉，帳號沒有保存。");
        }

        IClaudeDesktopInstallationLocator.Installation? stopped = await ResolveStoppedAsync(
            location,
            catalog.Profiles,
            token
        );
        if (stopped is null) {
            await RelaunchIfNeededAsync(desktopWasRunning, location.Installation);
            return new(SaveCurrentOutcome.Failed, null, "請先開啟 Claude Desktop，再按「保存目前帳號」。");
        }

        ClaudeAccountService.CaptureResult saved = await accounts
            .CaptureResolvedCoreAsync(catalog, stopped, alias, token);
        if (saved.Outcome != ClaudeAccountService.CaptureOutcome.Saved || saved.Profile is null) {
            await RelaunchIfNeededAsync(desktopWasRunning, stopped);
            return new(SaveCurrentOutcome.Failed, null, saved.Message);
        }

        bool launched = !desktopWasRunning || await TryLaunchAsync(stopped);
        await PublishPageStateAsync(token);
        string displayName = GetDisplayName(saved.Profile);
        return launched
            ? new(SaveCurrentOutcome.Saved, saved.Profile, $"已保存 {displayName}。")
            : new(
                SaveCurrentOutcome.SavedLaunchFailed,
                saved.Profile,
                $"已保存 {displayName}，但 Claude Desktop 沒有自動開啟，請自行開啟。"
            );
    }

    private async Task PublishPageStateAsync(CancellationToken token) {
        // 流程已完成且結果已決定，頁面狀態載入失敗時由頁面重新讀取補上。
        try {
            accounts.PublishPageState(await accounts.LoadPageStateCoreAsync(token));
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // 保留既有快取。
        }
    }

    private static string GetDisplayName(ClaudeAccountProfile profile) {
        if (!string.IsNullOrWhiteSpace(profile.Alias)) {
            return profile.Alias.Trim();
        }

        return string.IsNullOrWhiteSpace(profile.MaskedEmail) ? "Claude 帳號" : profile.MaskedEmail;
    }

    private async Task<ClaudeAddAccountSession> SaveStageAsync(
        ClaudeAddAccountSession session,
        ClaudeAddAccountSession.Stage stage,
        string? failureCode,
        CancellationToken token,
        ClaudeAddAccountSession.Stage? recoveryFromStage = null
    ) {
        ClaudeAddAccountSession updated = session with {
            CurrentStage = stage,
            RecoveryFromStage = stage == ClaudeAddAccountSession.Stage.RecoveryRequired ? recoveryFromStage : null,
            FailureCode = failureCode,
            UpdatedAtUtc = ResolveUpdatedAtUtc(session, clock)
        };
        await accountRepository.SaveAddAccountSessionAsync(updated, token);
        return updated;
    }

    /// <summary>
    /// 取得寫入 journal 的更新時間；系統時鐘調回時不早於流程開始時間，以符合 repository 的驗證。
    /// </summary>
    /// <param name="session">要更新的流程 journal。</param>
    /// <param name="clock">目前 UTC 時間來源。</param>
    /// <returns>目前時間與流程開始時間中較晚者。</returns>
    internal static DateTimeOffset ResolveUpdatedAtUtc(ClaudeAddAccountSession session, IClock clock) {
        DateTimeOffset now = clock.UtcNow;
        return now < session.StartedAtUtc ? session.StartedAtUtc : now;
    }

    private async Task<bool> TryCommitAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        Guid transactionId
    ) {
        // 登入資料已還原或從未變動，提交只用來清除備份目錄；失敗不影響登入資料，由呼叫端記錄待清理。
        try {
            await profileStore.CommitTransactionAsync(installation, transactionId, CancellationToken.None);
            return true;
        } catch (Exception) {
            return false;
        }
    }

    private async Task<bool> TrySaveTerminalAsync(
        ClaudeAddAccountSession session,
        ClaudeAddAccountSession.Stage terminalStage,
        string? failureCode
    ) {
        // 登入資料已處理完成，終態寫入失敗時 journal 保留原階段，由使用者重新按下按鈕完成。
        try {
            await SaveStageAsync(session, terminalStage, failureCode, CancellationToken.None);
            return true;
        } catch (Exception) {
            return false;
        }
    }

    private async Task<IClaudeDesktopProcessController.ProcessStatus> ReadProcessStatusAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        try {
            return await processController.GetStatusAsync(installation, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return IClaudeDesktopProcessController.ProcessStatus.Unknown;
        }
    }

    private async Task<bool> CloseAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken token
    ) {
        try {
            return await processController.CloseGracefullyAsync(installation, CloseTimeout, token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return false;
        }
    }

    private async Task RelaunchIfNeededAsync(
        bool desktopWasRunning,
        IClaudeDesktopInstallationLocator.Installation installation
    ) {
        if (!desktopWasRunning) {
            return;
        }

        await TryLaunchAsync(installation);
    }

    private async Task<bool> TryLaunchAsync(IClaudeDesktopInstallationLocator.Installation installation) {
        // 登出或關機時不重新啟動 Claude Desktop，由呼叫端走啟動失敗的收尾。
        if (sessionEndingState.IsSessionEnding) {
            return false;
        }

        try {
            await processController.LaunchAsync(installation, CancellationToken.None);
            return true;
        } catch (Exception) {
            return false;
        }
    }

    private static bool IsSwitchBlocking(ClaudeSwitchTransaction? transaction) {
        return ClaudeAccountService.IsRecoveryRequired(transaction)
            || transaction?.CurrentStage == ClaudeSwitchTransaction.Stage.CommittedCleanupPending;
    }

    private static string? NormalizeAlias(string? alias) {
        string? normalized = alias?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    private static void ClearSnapshotBytes(ClaudeAccountProfile.DesktopSnapshot snapshot) {
        CryptographicOperations.ZeroMemory(snapshot.Cookies);
        if (snapshot.CookieJournal is not null) {
            CryptographicOperations.ZeroMemory(snapshot.CookieJournal);
        }

        if (snapshot.CookieWriteAheadLog is not null) {
            CryptographicOperations.ZeroMemory(snapshot.CookieWriteAheadLog);
        }

        if (snapshot.CookieSharedMemory is not null) {
            CryptographicOperations.ZeroMemory(snapshot.CookieSharedMemory);
        }
    }

    /// <summary>
    /// 定義開始新增帳號的結果。
    /// </summary>
    public enum StartOutcome {
        /// <summary>已清除登入資料並進入等待登入。</summary>
        Started,

        /// <summary>目前帳號尚未保存或登入已失效，需要使用者確認清除，尚未變動任何檔案。</summary>
        ConfirmationRequired,

        /// <summary>前置條件不符，沒有變動任何檔案。</summary>
        Blocked,

        /// <summary>流程失敗，已還原或需要復原。</summary>
        Failed
    }

    /// <summary>
    /// 回傳開始新增帳號的結果。
    /// </summary>
    /// <param name="Outcome">開始結果。</param>
    /// <param name="Message">可供畫面顯示的訊息；沒有額外說明時為空字串。</param>
    /// <param name="OriginalDisplayName">需要確認時目前帳號的遮蔽顯示名稱。</param>
    public sealed record StartResult(StartOutcome Outcome, string Message, string? OriginalDisplayName);

    /// <summary>
    /// 定義完成新增帳號的結果。
    /// </summary>
    public enum CompleteOutcome {
        /// <summary>已保存帳號並重新開啟 Desktop。</summary>
        Saved,

        /// <summary>已保存帳號，但 Desktop 沒有自動開啟。</summary>
        SavedLaunchFailed,

        /// <summary>尚未偵測到登入完成，流程維持等待登入。</summary>
        SignInIncomplete,

        /// <summary>帳號沒有保存，流程維持等待登入。</summary>
        NotSaved,

        /// <summary>目前沒有可完成的流程。</summary>
        Blocked,

        /// <summary>帳號已保存，但無法記錄流程結束，需要再按一次「完成並保存」。</summary>
        SavedNotRecorded
    }

    /// <summary>
    /// 回傳完成新增帳號的結果。
    /// </summary>
    /// <param name="Outcome">完成結果。</param>
    /// <param name="Profile">已保存的 profile。</param>
    /// <param name="Message">可供畫面顯示的訊息。</param>
    public sealed record CompleteResult(CompleteOutcome Outcome, ClaudeAccountProfile? Profile, string Message);

    /// <summary>
    /// 定義取消新增帳號的結果。
    /// </summary>
    public enum CancelOutcome {
        /// <summary>登入資料已還原，原帳號已確認，或登入資料沒有變動。</summary>
        RestoredOriginal,

        /// <summary>原帳號沒有可用快照，已還原清除前的登入狀態。</summary>
        RestoredPrevious,

        /// <summary>登入資料已還原，但無法確認 Desktop 的登入狀態。</summary>
        RestoredUnverified,

        /// <summary>Desktop 未能關閉，流程維持原階段。</summary>
        DesktopStillRunning,

        /// <summary>還原沒有完成，需要再次取消。</summary>
        RecoveryRequired,

        /// <summary>目前沒有可取消的流程。</summary>
        Blocked,

        /// <summary>登入資料已還原或沒有變動，但無法記錄流程結束，需要再按一次「取消」。</summary>
        RestoredNotRecorded
    }

    /// <summary>
    /// 回傳取消新增帳號的結果。
    /// </summary>
    /// <param name="Outcome">取消結果。</param>
    /// <param name="Message">可供畫面顯示的訊息。</param>
    public sealed record CancelResult(CancelOutcome Outcome, string Message);

    /// <summary>
    /// 定義保存目前帳號的結果。
    /// </summary>
    public enum SaveCurrentOutcome {
        /// <summary>已保存帳號。</summary>
        Saved,

        /// <summary>已保存帳號，但 Desktop 沒有自動開啟。</summary>
        SavedLaunchFailed,

        /// <summary>前置條件不符，沒有變動任何檔案。</summary>
        Blocked,

        /// <summary>保存失敗，沒有保存帳號。</summary>
        Failed
    }

    /// <summary>
    /// 回傳保存目前帳號的結果。
    /// </summary>
    /// <param name="Outcome">保存結果。</param>
    /// <param name="Profile">已保存的 profile。</param>
    /// <param name="Message">可供畫面顯示的訊息。</param>
    public sealed record SaveCurrentResult(SaveCurrentOutcome Outcome, ClaudeAccountProfile? Profile, string Message);

    private sealed record DesktopLocation(
        IClaudeDesktopInstallationLocator.Installation? Installation,
        ClaudeDesktopRootBinding.Observation? Observation,
        IClaudeDesktopProcessController.ProcessStatus Status
    );

    private sealed record CaptureOriginal(
        IClaudeDesktopInstallationLocator.Installation? Installation,
        ClaudeAccountProfile? Profile
    );
}
