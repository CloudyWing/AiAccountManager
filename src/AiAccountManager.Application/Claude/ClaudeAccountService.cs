using System.Security.Cryptography;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Security;

namespace CloudyWing.AiAccountManager.Application.Claude;

/// <summary>
/// 載入已保存的 Claude profile、辨識目前 Desktop 身分並保存目前帳號。
/// </summary>
public sealed class ClaudeAccountService {
    private readonly IClaudeAccountRepository accountRepository;
    private readonly IClaudeDesktopInstallationLocator installationLocator;
    private readonly IClaudeDesktopProcessController processController;
    private readonly IClaudeDesktopProfileStore profileStore;
    private readonly ClaudeDesktopIdentityReader identityReader;
    private readonly ClaudeOperationGate operationGate;
    private readonly IClock clock;
    private readonly object stateLock = new();
    private PageState currentPageState;
    private ClaudeDesktopRootBinding.Observation? pendingObservation;

    /// <summary>
    /// 建立 Claude profile 與 Desktop 身分服務。
    /// </summary>
    /// <param name="accountRepository">Claude profile 與快照存放區。</param>
    /// <param name="installationLocator">Claude Desktop 安裝定位器。</param>
    /// <param name="processController">Claude Desktop 程序狀態來源。</param>
    /// <param name="profileStore">提供 lockless Desktop 身分讀取、穩定 auth／Cookie 快照與安全還原的 adapter。</param>
    /// <param name="oauthClient">Claude OAuth profile API client。</param>
    /// <param name="identityFingerprinter">遮蔽 API 回應中的 email。</param>
    /// <param name="operationGate">Claude 作業閘門。</param>
    /// <param name="clock">目前 UTC 時間來源。</param>
    public ClaudeAccountService(
        IClaudeAccountRepository accountRepository,
        IClaudeDesktopInstallationLocator installationLocator,
        IClaudeDesktopProcessController processController,
        IClaudeDesktopProfileStore profileStore,
        IClaudeOAuthClient oauthClient,
        IIdentityFingerprinter identityFingerprinter,
        ClaudeOperationGate operationGate,
        IClock clock
    ) {
        this.accountRepository = accountRepository;
        this.installationLocator = installationLocator;
        this.processController = processController;
        this.profileStore = profileStore;
        this.identityReader = new(profileStore, oauthClient, identityFingerprinter, accountRepository);
        this.operationGate = operationGate;
        this.clock = clock;
        currentPageState = new(
            Array.Empty<ClaudeAccountProfile>(),
            new(IdentityStatus.Unknown, null, null, null, null, null, "尚未讀取 Claude Desktop 身分。"),
            IClaudeDesktopProcessController.ProcessStatus.Unknown,
            null,
            clock.UtcNow
        );
    }

    /// <summary>
    /// 於 profile、目前身分或程序狀態更新時發生。
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 取得最近一次載入的頁面狀態。
    /// </summary>
    /// <value>不含 token、Cookie 或未遮蔽 email 的 Claude 頁面資料。</value>
    public PageState CurrentPageState {
        get {
            lock (stateLock) {
                return currentPageState;
            }
        }
    }

    /// <summary>
    /// 載入 profiles、目前 Desktop 身分、程序狀態及待復原交易。
    /// </summary>
    /// <param name="cancellationToken">取消讀取作業的權杖。</param>
    /// <returns>最新 Claude 頁面狀態。</returns>
    public async Task<PageState> GetPageStateAsync(CancellationToken cancellationToken) {
        await using ClaudeOperationGate.Lease lease = await operationGate
            .EnterAsync(cancellationToken);

        await RetryPendingClearCleanupAsync(lease.CancellationToken);
        PageState pageState = await LoadPageStateCoreAsync(lease.CancellationToken);
        PublishReadPageState(pageState);
        return pageState;
    }

    /// <summary>
    /// 逐筆重試提交殘留的清除交易以刪除備份目錄。
    /// </summary>
    /// <param name="pending">要重試的待清理交易。</param>
    /// <param name="cancellationToken">取消重試的權杖。</param>
    /// <returns>仍然提交失敗的交易，保持傳入順序；全部成功時為空清單。</returns>
    internal async Task<IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup>> RetryClearCleanupsAsync(
        IEnumerable<ClaudeAddAccountSession.PendingClearCleanup> pending,
        CancellationToken cancellationToken
    ) {
        List<ClaudeAddAccountSession.PendingClearCleanup> remaining = [];
        foreach (ClaudeAddAccountSession.PendingClearCleanup cleanup in pending) {
            try {
                await profileStore.CommitTransactionAsync(
                    cleanup.CreateInstallation(),
                    cleanup.TransactionId,
                    cancellationToken
                );
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            } catch (Exception) {
                // 留待下一次載入頁面或開始新增帳號前再試。
                remaining.Add(cleanup);
            }
        }

        return remaining;
    }

    /// <summary>
    /// 重試清除已結束的新增帳號流程殘留的交易備份目錄，並把仍失敗的交易保留在終態日誌。
    /// </summary>
    /// <param name="session">已進入終態且有待清理交易的流程日誌。</param>
    /// <param name="cancellationToken">取消重試的權杖。</param>
    /// <returns>日誌已沒有任何待清理交易時為 <see langword="true" />；仍有失敗或日誌更新失敗時為 <see langword="false" />。</returns>
    internal async Task<bool> TryRetryClearCleanupAsync(
        ClaudeAddAccountSession session,
        CancellationToken cancellationToken
    ) {
        try {
            IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup> before = session.CollectPendingCleanups();
            if (before.Count == 0) {
                return true;
            }

            IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup> remaining = await RetryClearCleanupsAsync(
                before,
                cancellationToken
            );
            if (remaining.Count == before.Count) {
                return false;
            }

            bool ownPending = remaining.Any(cleanup => cleanup.TransactionId == session.ClearTransactionId);
            List<ClaudeAddAccountSession.PendingClearCleanup> carried = remaining
                .Where(cleanup => cleanup.TransactionId != session.ClearTransactionId)
                .ToList();
            ClaudeAddAccountSession updated = session with {
                // 只有本筆待清理交易已清完時才清除待清理代碼，其他失敗代碼保留作為診斷資訊。
                FailureCode = !ownPending && session.FailureCode == ClaudeAddAccountSession.ClearCleanupPendingFailureCode
                    ? null
                    : session.FailureCode,
                PendingCleanups = carried.Count == 0 ? null : carried,
                UpdatedAtUtc = ClaudeAddAccountService.ResolveUpdatedAtUtc(session, clock)
            };
            await accountRepository.SaveAddAccountSessionAsync(updated, cancellationToken);
            return remaining.Count == 0;
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // 留待下一次載入頁面或開始新增帳號前再試。
            return false;
        }
    }

    private async Task RetryPendingClearCleanupAsync(CancellationToken cancellationToken) {
        // 最佳努力：載入頁面時順便重試一次，失敗不阻擋頁面狀態讀取。
        try {
            ClaudeAddAccountSession? session = await accountRepository
                .LoadAddAccountSessionAsync(cancellationToken);
            if (session is { IsTerminal: true } && session.CollectPendingCleanups().Count > 0) {
                await TryRetryClearCleanupAsync(session, cancellationToken);
            }
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // 日誌讀取失敗時，後續載入頁面狀態會再回報。
        }
    }

    /// <summary>
    /// 驗證目前 Claude Desktop 身分並保存其 auth／Cookie snapshot。
    /// </summary>
    /// <param name="alias">可選的 profile 別名。</param>
    /// <param name="cancellationToken">取消寫入前作業的權杖。</param>
    /// <returns>保存狀態、profile 及安全的結果訊息。</returns>
    public async Task<CaptureResult> CaptureCurrentProfileAsync(
        string? alias,
        CancellationToken cancellationToken
    ) {
        await using ClaudeOperationGate.Lease lease = await operationGate
            .EnterAsync(cancellationToken);

        CancellationToken operationCancellationToken = lease.CancellationToken;
        IClaudeAccountRepository.Snapshot catalog = await accountRepository
            .LoadProfilesAsync(operationCancellationToken);
        ClaudeSwitchTransaction? transaction = await accountRepository
            .LoadSwitchTransactionAsync(operationCancellationToken);
        if (IsRecoveryRequired(transaction)) {
            return await CaptureFailedAsync(
                CaptureOutcome.RecoveryRequired,
                "有尚未完成的 Claude Desktop 帳號切換，完成復原前無法保存帳號。",
                operationCancellationToken
            );
        }

        ClaudeAddAccountSession? addAccountSession = await accountRepository
            .LoadAddAccountSessionAsync(operationCancellationToken);
        if (addAccountSession is { IsTerminal: false }) {
            return await CaptureFailedAsync(
                CaptureOutcome.AddAccountInProgress,
                "新增帳號進行中，完成或取消後才能保存目前帳號。",
                operationCancellationToken
            );
        }

        // 頁面載入時可能已記錄觀察結果，仍須確認 Desktop 目前是否執行中，才能提示先正常結束。
        IClaudeDesktopInstallationLocator.ObservationResult running = await installationLocator
            .ObserveRunningAsync(operationCancellationToken);
        if (running.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
            && running.Observation is not null && running.Installation is not null
            && running.Installation.Observation == running.Observation) {
            pendingObservation = running.Observation;
            IClaudeDesktopProcessController.ProcessStatus runningStatus = await ReadProcessStatusAsync(
                running.Installation,
                operationCancellationToken
            );
            if (runningStatus != IClaudeDesktopProcessController.ProcessStatus.NotRunning) {
                return await CaptureFailedAsync(
                    runningStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                        ? CaptureOutcome.DesktopRunning
                        : CaptureOutcome.ProcessStatusUnknown,
                    "已辨識 Claude Desktop，請先正常結束後再保存帳號。",
                    operationCancellationToken
                );
            }
        }

        IClaudeDesktopInstallationLocator.LocateResult locateResult = await ResolveStoppedSourceAsync(
            catalog.Profiles,
            operationCancellationToken
        );
        if (locateResult.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found
            || locateResult.Installation is null) {
            IdentityStatus identityStatus = locateResult.Status switch {
                IClaudeDesktopInstallationLocator.LocateStatus.Unsupported => IdentityStatus.UnsupportedInstallation,
                IClaudeDesktopInstallationLocator.LocateStatus.Ambiguous => IdentityStatus.AmbiguousInstallation,
                _ => IdentityStatus.Unknown
            };
            return await CaptureFailedAsync(
                CaptureOutcome.IdentityUnavailable,
                "請先開啟 Claude Desktop 供辨識，再正常結束後保存帳號。",
                operationCancellationToken,
                identityStatus
            );
        }

        return await CaptureResolvedCoreAsync(
            catalog,
            locateResult.Installation,
            alias,
            operationCancellationToken
        );
    }

    /// <summary>
    /// 在已持有 Claude 作業租約且 Desktop 安裝已定位時，驗證目前身分並保存 auth／Cookie snapshot。
    /// </summary>
    /// <param name="catalog">呼叫端在同一租約內載入的 profile catalog。</param>
    /// <param name="installation">已定位且停止後重驗的 Desktop 安裝。</param>
    /// <param name="alias">可選的 profile 別名。</param>
    /// <param name="operationCancellationToken">租約提供的作業取消權杖。</param>
    /// <returns>保存狀態、profile 及安全的結果訊息。</returns>
    internal async Task<CaptureResult> CaptureResolvedCoreAsync(
        IClaudeAccountRepository.Snapshot catalog,
        IClaudeDesktopInstallationLocator.Installation installation,
        string? alias,
        CancellationToken operationCancellationToken
    ) {
        IClaudeDesktopProcessController.ProcessStatus beforeReadStatus = await ReadProcessStatusAsync(
            installation,
            operationCancellationToken
        );
        if (beforeReadStatus != IClaudeDesktopProcessController.ProcessStatus.NotRunning) {
            CaptureOutcome outcome = beforeReadStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                ? CaptureOutcome.DesktopRunning
                : CaptureOutcome.ProcessStatusUnknown;
            string message = beforeReadStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                ? "Claude Desktop 仍在執行，帳號沒有保存，請重試。"
                : "目前無法確認 Claude Desktop 已停止，未保存帳號。";
            return await CaptureFailedAsync(
                outcome,
                message,
                operationCancellationToken
            );
        }

        ClaudeDesktopIdentityReader.Result? identityResult = null;
        bool identityReadFailed = false;
        try {
            identityResult = await identityReader
                .ReadAsync(installation, catalog.Profiles, operationCancellationToken);
        } catch (OperationCanceledException) when (operationCancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            identityReadFailed = true;
        }

        IClaudeDesktopProcessController.ProcessStatus afterReadStatus = await ReadProcessStatusAsync(
            installation,
            operationCancellationToken
        );
        if (afterReadStatus != IClaudeDesktopProcessController.ProcessStatus.NotRunning) {
            CaptureOutcome outcome = afterReadStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                ? CaptureOutcome.DesktopRunning
                : CaptureOutcome.ProcessStatusUnknown;
            string message = afterReadStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                ? "Claude Desktop 在保存期間重新啟動，未保存帳號。請正常結束後重試。"
                : "無法確認 Claude Desktop 已停止，未保存帳號。";
            return await CaptureFailedAsync(
                outcome,
                message,
                operationCancellationToken
            );
        }

        if (identityReadFailed || identityResult is null) {
            return await CaptureFailedAsync(
                CaptureOutcome.IdentityUnavailable,
                "無法讀取或驗證 Claude Desktop 身分，未保存帳號。",
                operationCancellationToken
            );
        }

        if (identityResult.Status != IdentityStatus.Verified
            || identityResult.AccountUuid is null
            || identityResult.OrganizationUuid is null) {
            return await CaptureFailedAsync(
                CaptureOutcome.IdentityUnavailable,
                identityResult.Message ?? "Claude Desktop 身分尚未通過驗證，未保存帳號。",
                operationCancellationToken,
                identityResult.Status
            );
        }

        IClaudeAccountRepository.SaveResult saveResult;
        ClaudeAccountProfile profile;
        try {
            await using IClaudeDesktopProfileStore.StableSnapshotLease snapshotLease = await profileStore
                .CaptureStableSnapshotAsync(installation, operationCancellationToken);
            ClaudeAccountProfile.DesktopSnapshot desktopSnapshot = snapshotLease.Snapshot;
            if (desktopSnapshot.CookieSidecarSnapshotVersion != 1
                || !IsBoundToInstallation(desktopSnapshot, installation)
                || !string.Equals(
                    desktopSnapshot.LastKnownAccountUuid,
                    identityResult.LastKnownAccountUuid,
                    StringComparison.OrdinalIgnoreCase
                )
                || !ClaudeDesktopIdentityReader.HasSameTokenCandidates(
                    identityResult.TokenCandidates,
                    snapshotLease.TokenCandidates
                )) {
                return await CaptureFailedAsync(
                    CaptureOutcome.IdentityUnavailable,
                    "Claude Desktop 登入資料在保存期間發生變動，未保存帳號，請重試。",
                    operationCancellationToken,
                    IdentityStatus.Unknown
                );
            }

            if (!await snapshotLease.ValidateAsync(operationCancellationToken)) {
                return await CaptureFailedAsync(
                    CaptureOutcome.BindingMismatch,
                    "Claude Desktop 登入資料在保存期間發生變動，未保存帳號，請重試。",
                    operationCancellationToken,
                    IdentityStatus.ReauthenticationRequired
                );
            }

            ClaudeDesktopRootBinding? binding = installation.Binding;
            if (binding is null && installation.Observation is ClaudeDesktopRootBinding.Observation observation) {
                binding = new(observation, desktopSnapshot.LocalStateEncryptedKeySha256);
            }

            if (binding is null || !SnapshotMatchesSource(desktopSnapshot, binding)) {
                return await CaptureFailedAsync(
                    CaptureOutcome.BindingMismatch,
                    "Claude Desktop 的資料已變動，未保存帳號，請重試。",
                    operationCancellationToken,
                    IdentityStatus.Unknown
                );
            }

            ClaudeAccountProfile? existingProfile = null;
            Guid? savedBindingId = null;
            foreach (ClaudeAccountProfile candidate in catalog.Profiles.Where(profile =>
                profile.ProvenanceSchemaVersion == 1
                && profile.BindingId is not null
            )) {
                ClaudeAccountProfile.DesktopSnapshot? existingSnapshot = await accountRepository
                    .LoadDesktopSnapshotAsync(candidate.ProfileId, operationCancellationToken);
                if (existingSnapshot is null) {
                    continue;
                }

                try {
                    if (existingSnapshot.ProvenanceSchemaVersion != 1
                        || existingSnapshot.RootBinding is not ClaudeDesktopRootBinding existingBinding
                        || candidate.BindingId != existingBinding.Source.BindingId
                        || !SnapshotMatchesSource(existingSnapshot, existingBinding)) {
                        continue;
                    }

                    if (ClaudeDesktopIdentityReader.HasSameSource(binding.Source, existingBinding.Source)
                        && !string.Equals(
                            binding.LocalStateEncryptedKeySha256,
                            existingBinding.LocalStateEncryptedKeySha256,
                            StringComparison.OrdinalIgnoreCase
                        )) {
                        return await CaptureFailedAsync(
                            CaptureOutcome.BindingMismatch,
                            "此 Claude Desktop 與先前保存的來源不同，未保存帳號。",
                            operationCancellationToken,
                            IdentityStatus.Unknown
                        );
                    }

                    if (!SameSource(binding, existingBinding)) {
                        continue;
                    }

                    IClaudeDesktopInstallationLocator.LocateResult existingResolution = await installationLocator
                        .ResolveBoundAsync(existingBinding, operationCancellationToken);
                    if (existingResolution.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found
                        || existingResolution.Installation?.Binding is null) {
                        continue;
                    }

                    if (savedBindingId is Guid previousBindingId && previousBindingId != existingBinding.Source.BindingId) {
                        return await CaptureFailedAsync(
                            CaptureOutcome.BindingMismatch,
                            "已有多個已保存帳號與目前帳號重複，未保存，請先移除重複的帳號。",
                            operationCancellationToken,
                            IdentityStatus.Unknown
                        );
                    }

                    savedBindingId = existingBinding.Source.BindingId;
                    binding = existingBinding;
                    if (!SameIdentity(candidate, identityResult.AccountUuid, identityResult.OrganizationUuid)) {
                        continue;
                    }

                    if (existingProfile is not null) {
                        return await CaptureFailedAsync(
                            CaptureOutcome.BindingMismatch,
                            "已有多個已保存帳號與目前帳號重複，未保存，請先移除重複的帳號。",
                            operationCancellationToken,
                            IdentityStatus.Unknown
                        );
                    }

                    existingProfile = candidate;
                } finally {
                    ClearSnapshotBytes(existingSnapshot);
                }
            }

            desktopSnapshot = desktopSnapshot with { ProvenanceSchemaVersion = 1, RootBinding = binding };

            profile = new(
                existingProfile?.ProfileId ?? Guid.NewGuid(),
                NormalizeAlias(alias) ?? existingProfile?.Alias,
                identityResult.MaskedEmail ?? existingProfile?.MaskedEmail ?? string.Empty,
                identityResult.AccountUuid,
                identityResult.OrganizationUuid,
                installation.InstallationId,
                installation.DataRootFingerprint,
                desktopSnapshot.WindowsUserSid,
                desktopSnapshot.LocalStateEncryptedKeySha256,
                existingProfile is null ? 1 : checked(existingProfile.ProfileRevision + 1),
                existingProfile?.CreatedAtUtc ?? clock.UtcNow,
                clock.UtcNow,
                ClaudeAccountProfile.VerificationStatus.Verified,
                binding.Source.BindingId,
                1
            );

            IClaudeDesktopProcessController.ProcessStatus beforeSaveStatus = await ReadProcessStatusAsync(
                installation,
                operationCancellationToken
            );
            if (beforeSaveStatus != IClaudeDesktopProcessController.ProcessStatus.NotRunning) {
                CaptureOutcome outcome = beforeSaveStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                    ? CaptureOutcome.DesktopRunning
                    : CaptureOutcome.ProcessStatusUnknown;
                string message = beforeSaveStatus == IClaudeDesktopProcessController.ProcessStatus.Running
                    ? "Claude Desktop 在保存前重新啟動，未保存帳號。請正常結束後重試。"
                    : "保存前無法確認 Claude Desktop 已停止，未保存帳號。";
                return await CaptureFailedAsync(
                    outcome,
                    message,
                    operationCancellationToken
                );
            }

            if (!await snapshotLease.ValidateAsync(operationCancellationToken)) {
                return await CaptureFailedAsync(
                    CaptureOutcome.BindingMismatch,
                    "Claude Desktop 登入資料在保存期間發生變動，未保存帳號，請重試。",
                    operationCancellationToken,
                    IdentityStatus.ReauthenticationRequired
                );
            }

            saveResult = await accountRepository
                .SaveProfileAsync(profile, desktopSnapshot, catalog.Sha256, operationCancellationToken);
        } catch (OperationCanceledException) when (operationCancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return await CaptureFailedAsync(
                CaptureOutcome.Failed,
                "無法安全保存 Claude Desktop 登入資料。",
                operationCancellationToken
            );
        }

        if (!saveResult.Saved || saveResult.Snapshot is null) {
            return await CaptureFailedAsync(
                saveResult.Conflict ? CaptureOutcome.Conflict : CaptureOutcome.Failed,
                saveResult.Conflict
                    ? "Claude 帳號清單已在其他作業中更新。請重新載入後再保存。"
                    : "無法安全保存 Claude 帳號。",
                operationCancellationToken
            );
        }

        ClaudeAccountProfile savedProfile = saveResult.Snapshot.Profiles.FirstOrDefault(
            candidate => candidate.ProfileId == profile.ProfileId
        ) ?? profile;
        pendingObservation = null;
        PageState state = CurrentPageState with {
            Profiles = saveResult.Snapshot.Profiles,
            CurrentIdentity = new(
                IdentityStatus.Verified,
                savedProfile.AccountUuid,
                savedProfile.OrganizationUuid,
                savedProfile.MaskedEmail,
                clock.UtcNow,
                savedProfile,
                "目前 Claude Desktop 身分已確認。"
            ),
            LoadedAtUtc = clock.UtcNow
        };
        SetPageState(state);
        return new(CaptureOutcome.Saved, savedProfile, "Claude Desktop 帳號已保存。");
    }

    /// <summary>
    /// 更新已保存 Claude profile 的別名，不改寫 Desktop snapshot 或 profile 版次。
    /// </summary>
    /// <param name="profileId">要更新的 profile 識別碼。</param>
    /// <param name="alias">新的別名；空白表示清除別名。</param>
    /// <param name="cancellationToken">取消寫入前作業的權杖。</param>
    /// <returns>保存結果與可供畫面顯示的訊息。</returns>
    public Task<MetadataResult> UpdateAliasAsync(
        Guid profileId,
        string? alias,
        CancellationToken cancellationToken
    ) {
        string? normalizedAlias = NormalizeAlias(alias);
        if (normalizedAlias is { Length: > 80 }) {
            return Task.FromResult(new MetadataResult(false, "帳號別名最多 80 個字元。"));
        }

        return SaveMetadataAsync(
            profileId,
            (profiles, index) => {
                profiles[index] = profiles[index] with { Alias = normalizedAlias };
                return true;
            },
            "已保存 Claude 帳號別名。",
            cancellationToken
        );
    }

    /// <summary>
    /// 將已保存 Claude profile 在清單中上移或下移一個位置。
    /// </summary>
    /// <param name="profileId">要移動的 profile 識別碼。</param>
    /// <param name="direction">移動方向。</param>
    /// <param name="cancellationToken">取消寫入前作業的權杖。</param>
    /// <returns>保存結果與可供畫面顯示的訊息。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="direction" /> 不是支援的移動方向。</exception>
    public Task<MetadataResult> MoveAsync(
        Guid profileId,
        MoveDirection direction,
        CancellationToken cancellationToken
    ) {
        if (!Enum.IsDefined(direction)) {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        return SaveMetadataAsync(
            profileId,
            (profiles, index) => {
                int targetIndex = direction == MoveDirection.Up ? index - 1 : index + 1;
                if (targetIndex < 0 || targetIndex >= profiles.Count) {
                    return false;
                }

                (profiles[index], profiles[targetIndex]) = (profiles[targetIndex], profiles[index]);
                return true;
            },
            null,
            cancellationToken
        );
    }

    /// <summary>
    /// 移除已保存 Claude profile 及其受保護 snapshot，不影響 Claude Desktop 目前的登入狀態。
    /// </summary>
    /// <param name="profileId">要移除的 profile 識別碼。</param>
    /// <param name="cancellationToken">取消寫入前作業的權杖。</param>
    /// <returns>保存結果與可供畫面顯示的訊息。</returns>
    public Task<MetadataResult> RemoveAsync(Guid profileId, CancellationToken cancellationToken) {
        return SaveMetadataAsync(
            profileId,
            (profiles, index) => {
                profiles.RemoveAt(index);
                return true;
            },
            "已移除 Claude 帳號。Claude Desktop 目前的登入狀態不受影響。",
            cancellationToken
        );
    }

    internal static bool IsRecoveryRequired(ClaudeSwitchTransaction? transaction) {
        return transaction is not null
            && transaction.CurrentStage is not ClaudeSwitchTransaction.Stage.Committed
                and not ClaudeSwitchTransaction.Stage.CommittedCleanupPending
                and not ClaudeSwitchTransaction.Stage.RolledBack;
    }

    internal async Task<PageState> LoadPageStateCoreAsync(CancellationToken cancellationToken) {
        IClaudeAccountRepository.Snapshot catalog = await accountRepository
            .LoadProfilesAsync(cancellationToken);
        ClaudeSwitchTransaction? transaction = await accountRepository
            .LoadSwitchTransactionAsync(cancellationToken);
        if (transaction?.CurrentStage is ClaudeSwitchTransaction.Stage.Committed
            or ClaudeSwitchTransaction.Stage.RolledBack) {
            transaction = null;
        }

        ClaudeAddAccountSession? addAccountSession = await accountRepository
            .LoadAddAccountSessionAsync(cancellationToken);
        if (addAccountSession is { IsTerminal: true }) {
            addAccountSession = null;
        }

        IClaudeDesktopInstallationLocator.ObservationResult observationResult = await installationLocator
            .ObserveRunningAsync(cancellationToken);
        IClaudeDesktopInstallationLocator.LocateResult locateResult;
        if (observationResult.Status == IClaudeDesktopInstallationLocator.LocateStatus.Found
            && observationResult.Observation is not null
            && observationResult.Installation is not null
            && observationResult.Installation.Observation == observationResult.Observation) {
            pendingObservation = observationResult.Observation;
            locateResult = new(observationResult.Status, observationResult.Installation, null);
        } else {
            locateResult = await ResolveStoppedSourceAsync(catalog.Profiles, cancellationToken);
            if (locateResult.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found
                && observationResult.Status == IClaudeDesktopInstallationLocator.LocateStatus.Ambiguous) {
                locateResult = new(observationResult.Status, null, observationResult.FailureCode);
            }
        }
        IClaudeDesktopProcessController.ProcessStatus processStatus = locateResult.Installation is null
            ? IClaudeDesktopProcessController.ProcessStatus.Unknown
            : await ReadProcessStatusAsync(locateResult.Installation, cancellationToken);

        CurrentIdentity currentIdentity;
        if (IsRecoveryRequired(transaction)) {
            ClaudeSwitchTransaction recoveryTransaction = transaction!;
            ClaudeAccountProfile? sourceProfile = catalog.Profiles.FirstOrDefault(
                profile => profile.ProfileId == recoveryTransaction.SourceProfileId
            );
            currentIdentity = new(
                IdentityStatus.RecoveryRequired,
                sourceProfile?.AccountUuid,
                sourceProfile?.OrganizationUuid,
                sourceProfile?.MaskedEmail,
                null,
                sourceProfile,
                "有尚未完成的 Claude Desktop 帳號切換。完成復原前無法保存帳號或開始切換。"
            );
        } else if (locateResult.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found
            || locateResult.Installation is null) {
            IdentityStatus status = locateResult.Status switch {
                IClaudeDesktopInstallationLocator.LocateStatus.Unsupported => IdentityStatus.UnsupportedInstallation,
                IClaudeDesktopInstallationLocator.LocateStatus.Ambiguous => IdentityStatus.AmbiguousInstallation,
                _ => IdentityStatus.Unknown
            };
            currentIdentity = new(status, null, null, null, null, null, "請先開啟 Claude Desktop 供辨識。");
        } else {
            try {
                ClaudeDesktopIdentityReader.Result identity = await identityReader
                    .ReadAsync(locateResult.Installation, catalog.Profiles, cancellationToken);
                currentIdentity = new(
                    identity.Status,
                    identity.AccountUuid,
                    identity.OrganizationUuid,
                    identity.MaskedEmail,
                    identity.Status == IdentityStatus.Verified ? clock.UtcNow : null,
                    identity.MatchedProfile,
                    identity.Message
                );
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                throw;
            } catch (Exception) {
                currentIdentity = new(
                    IdentityStatus.Unknown,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "無法驗證 Claude Desktop 身分，請確認已登入後重新讀取。"
                );
            }
        }

        return new(catalog.Profiles, currentIdentity, processStatus, transaction, clock.UtcNow, addAccountSession);
    }

    private Task<IClaudeDesktopInstallationLocator.LocateResult> ResolveStoppedSourceAsync(
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken cancellationToken
    ) {
        return ResolveStoppedSourceAsync(pendingObservation, profiles, cancellationToken);
    }

    /// <summary>
    /// 在 Desktop 停止後重驗安裝來源：有執行中觀察時重驗該觀察，否則以已保存的來源綁定定位。
    /// </summary>
    /// <param name="observation">停止前取得的執行中觀察；沒有時為 <see langword="null" />。</param>
    /// <param name="profiles">已保存的 profile，用於取得來源綁定。</param>
    /// <param name="cancellationToken">取消重驗作業的權杖。</param>
    /// <returns>重驗後的安裝描述或明確的失敗狀態。</returns>
    internal async Task<IClaudeDesktopInstallationLocator.LocateResult> ResolveStoppedSourceAsync(
        ClaudeDesktopRootBinding.Observation? observation,
        IReadOnlyList<ClaudeAccountProfile> profiles,
        CancellationToken cancellationToken
    ) {
        if (observation is not null) {
            return await installationLocator
                .ResolveObservationAfterStopAsync(observation, cancellationToken);
        }

        IClaudeDesktopInstallationLocator.LocateResult? resolved = null;
        foreach (ClaudeAccountProfile profile in profiles.Where(candidate =>
            candidate.ProvenanceSchemaVersion == 1 && candidate.BindingId is not null
        )) {
            ClaudeAccountProfile.DesktopSnapshot? snapshot = await accountRepository
                .LoadDesktopSnapshotAsync(profile.ProfileId, cancellationToken);
            if (snapshot is null) {
                continue;
            }

            try {
                if (snapshot.ProvenanceSchemaVersion != 1 || snapshot.RootBinding is null
                    || profile.BindingId != snapshot.RootBinding.Source.BindingId) {
                    continue;
                }

                IClaudeDesktopInstallationLocator.LocateResult candidate = await installationLocator
                    .ResolveBoundAsync(snapshot.RootBinding, cancellationToken);
                if (candidate.Status != IClaudeDesktopInstallationLocator.LocateStatus.Found
                    || candidate.Installation?.Binding is not ClaudeDesktopRootBinding candidateBinding) {
                    continue;
                }

                if (resolved?.Installation?.Binding is ClaudeDesktopRootBinding previousBinding
                    && !SameSource(previousBinding, candidateBinding)) {
                    return new(IClaudeDesktopInstallationLocator.LocateStatus.Ambiguous, null, "multiple-bound-sources");
                }

                resolved ??= candidate;
            } finally {
                ClearSnapshotBytes(snapshot);
            }
        }

        return resolved ?? new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, "observation-required");
    }

    private async Task<CaptureResult> CaptureFailedAsync(
        CaptureOutcome outcome,
        string message,
        CancellationToken cancellationToken,
        IdentityStatus? identityStatus = null
    ) {
        PageState state;
        try {
            state = await LoadPageStateCoreAsync(cancellationToken);
            if (identityStatus is IdentityStatus status) {
                state = state with { CurrentIdentity = state.CurrentIdentity with { Status = status, Message = message } };
            } else {
                state = state with { CurrentIdentity = state.CurrentIdentity with { Message = message } };
            }
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            state = CurrentPageState with {
                CurrentIdentity = CurrentPageState.CurrentIdentity with { Message = message },
                LoadedAtUtc = clock.UtcNow
            };
        }

        SetPageState(state);
        return new(outcome, null, message);
    }

    private async Task<IClaudeDesktopProcessController.ProcessStatus> ReadProcessStatusAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken cancellationToken
    ) {
        try {
            return await processController.GetStatusAsync(installation, cancellationToken);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return IClaudeDesktopProcessController.ProcessStatus.Unknown;
        }
    }

    private void SetPageState(PageState pageState) {
        lock (stateLock) {
            currentPageState = pageState;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 取代目前快取的頁面狀態並通知頁面，供新增帳號流程在完成或取消後更新。
    /// </summary>
    /// <param name="pageState">流程服務在已持有租約時載入的最新頁面狀態。</param>
    internal void PublishPageState(PageState pageState) {
        SetPageState(pageState);
    }

    private void PublishReadPageState(PageState pageState) {
        bool changed;
        lock (stateLock) {
            changed = !HasSameObservableState(currentPageState, pageState);
            currentPageState = pageState;
        }

        // 讀取路徑只在可觀察狀態改變時通知。無條件通知會觸發下一次讀取，形成自我餵食迴圈。
        if (changed) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool HasSameObservableState(PageState left, PageState right) {
        // 讀取時間與驗證時間每次讀取都會更新，不代表狀態改變。
        return left.ProcessStatus == right.ProcessStatus
            && left.PendingTransaction == right.PendingTransaction
            && HasSameAddAccountSession(left.AddAccountSession, right.AddAccountSession)
            && left.Profiles.SequenceEqual(right.Profiles)
            && (left.CurrentIdentity with { VerifiedAtUtc = null }) == (right.CurrentIdentity with { VerifiedAtUtc = null });
    }

    private static bool HasSameAddAccountSession(ClaudeAddAccountSession? left, ClaudeAddAccountSession? right) {
        // 每次讀取都會重新還原 journal，來源綁定內的集合不具值相等，因此只比對會改變畫面的欄位。
        if (left is null || right is null) {
            return left is null && right is null;
        }

        return left.SessionId == right.SessionId
            && left.CurrentStage == right.CurrentStage
            && left.RecoveryFromStage == right.RecoveryFromStage
            && left.UpdatedAtUtc == right.UpdatedAtUtc
            && string.Equals(left.FailureCode, right.FailureCode, StringComparison.Ordinal);
    }

    private static bool SameIdentity(ClaudeAccountProfile profile, string accountUuid, string organizationUuid) {
        return string.Equals(profile.AccountUuid, accountUuid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(profile.OrganizationUuid, organizationUuid, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBoundToInstallation(
        ClaudeAccountProfile.DesktopSnapshot snapshot,
        IClaudeDesktopInstallationLocator.Installation installation
    ) {
        return !string.IsNullOrWhiteSpace(snapshot.WindowsUserSid)
            && string.Equals(snapshot.InstallationId, installation.InstallationId, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(snapshot.DataRootFingerprint)
            && string.Equals(snapshot.DataRootFingerprint, installation.DataRootFingerprint, StringComparison.Ordinal)
            && IsSha256(snapshot.LocalStateEncryptedKeySha256);
    }

    private static bool SnapshotMatchesSource(
        ClaudeAccountProfile.DesktopSnapshot snapshot,
        ClaudeDesktopRootBinding binding
    ) {
        ClaudeDesktopRootBinding.Observation source = binding.Source;
        return source.SchemaVersion == 1 && source.BindingId != Guid.Empty
            && string.Equals(snapshot.WindowsUserSid, source.WindowsUserSid, StringComparison.Ordinal)
            && string.Equals(snapshot.InstallationId, source.InstallationId, StringComparison.Ordinal)
            && string.Equals(
                snapshot.CookieRelativePath.Replace('/', '\\'),
                source.CookieRelativePath.Replace('/', '\\'),
                StringComparison.OrdinalIgnoreCase
            )
            && string.Equals(
                snapshot.LocalStateEncryptedKeySha256,
                binding.LocalStateEncryptedKeySha256,
                StringComparison.OrdinalIgnoreCase
            );
    }

    private static bool SameSource(ClaudeDesktopRootBinding left, ClaudeDesktopRootBinding right) {
        return ClaudeDesktopIdentityReader.HasSameSource(left.Source, right.Source)
            && string.Equals(left.LocalStateEncryptedKeySha256, right.LocalStateEncryptedKeySha256, StringComparison.OrdinalIgnoreCase);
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

    private static bool IsSha256(string? value) {
        if (value is null || value.Length != 64) {
            return false;
        }

        foreach (char character in value) {
            if (!char.IsAsciiHexDigit(character) || char.IsAsciiLetterUpper(character)) {
                return false;
            }
        }

        return true;
    }

    private async Task<MetadataResult> SaveMetadataAsync(
        Guid profileId,
        Func<List<ClaudeAccountProfile>, int, bool> apply,
        string? successMessage,
        CancellationToken cancellationToken
    ) {
        await using ClaudeOperationGate.Lease lease = await operationGate
            .EnterAsync(cancellationToken);

        CancellationToken operationCancellationToken = lease.CancellationToken;
        ClaudeSwitchTransaction? transaction = await accountRepository
            .LoadSwitchTransactionAsync(operationCancellationToken);
        if (transaction is not null
            && transaction.CurrentStage is not ClaudeSwitchTransaction.Stage.Committed
                and not ClaudeSwitchTransaction.Stage.RolledBack) {
            return new(false, "有尚未完成的 Claude Desktop 帳號切換，完成復原或清理前無法變更帳號清單。");
        }

        ClaudeAddAccountSession? addAccountSession = await accountRepository
            .LoadAddAccountSessionAsync(operationCancellationToken);
        if (addAccountSession is { IsTerminal: false }) {
            return new(false, "新增帳號進行中，完成或取消後才能變更帳號清單。");
        }

        IClaudeAccountRepository.Snapshot catalog = await accountRepository
            .LoadProfilesAsync(operationCancellationToken);
        List<ClaudeAccountProfile> profiles = [.. catalog.Profiles];
        int index = profiles.FindIndex(profile => profile.ProfileId == profileId);
        if (index < 0) {
            return new(false, "找不到指定的 Claude 帳號；清單沒有變更，請重新載入。");
        }

        if (!apply(profiles, index)) {
            return new(true, null);
        }

        IClaudeAccountRepository.SaveResult save = await accountRepository
            .SaveCatalogMetadataAsync(profiles, catalog.Sha256, operationCancellationToken);
        if (!save.Saved || save.Snapshot is null) {
            return new(
                false,
                save.Conflict
                    ? "Claude 帳號清單已在其他位置更新；未保存這次變更，請重新載入後重試。"
                    : "無法保存 Claude 帳號清單；清單沒有變更，請重試。"
            );
        }

        IReadOnlyList<ClaudeAccountProfile> savedProfiles = save.Snapshot.Profiles;
        PageState state;
        lock (stateLock) {
            Guid? matchedProfileId = currentPageState.CurrentIdentity.MatchedProfile?.ProfileId;
            ClaudeAccountProfile? matchedProfile = matchedProfileId is Guid matchedId
                ? savedProfiles.FirstOrDefault(profile => profile.ProfileId == matchedId)
                : null;
            state = currentPageState with {
                Profiles = savedProfiles,
                CurrentIdentity = currentPageState.CurrentIdentity with { MatchedProfile = matchedProfile }
            };
        }

        SetPageState(state);
        return new(true, successMessage);
    }

    private static string? NormalizeAlias(string? alias) {
        string? normalized = alias?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    /// <summary>
    /// 定義目前 Claude 身分辨識狀態。
    /// </summary>
    public enum IdentityStatus {
        /// <summary>本機 Desktop UUID 與 profile API 回應相符。</summary>
        Verified,

        /// <summary>目前無法取得或驗證身分。</summary>
        Unknown,

        /// <summary>Desktop token 已失效或 profile snapshot 需要重新擷取。</summary>
        ReauthenticationRequired,

        /// <summary>本機 Desktop UUID 與 OAuth profile 回應不一致。</summary>
        Mismatch,

        /// <summary>目前安裝版本或型態不受支援。</summary>
        UnsupportedInstallation,

        /// <summary>找到多個安裝候選，無法安全選定。</summary>
        AmbiguousInstallation,

        /// <summary>有未終止切換 journal，需要先完成復原。</summary>
        RecoveryRequired
    }

    /// <summary>
    /// 提供目前 Desktop 身分及其驗證依據。
    /// </summary>
    /// <param name="Status">目前身分狀態。</param>
    /// <param name="AccountUuid">已由 profile API 驗證的帳號 UUID。</param>
    /// <param name="OrganizationUuid">已由 profile API 驗證的組織 UUID。</param>
    /// <param name="MaskedEmail">遮蔽後的 email。</param>
    /// <param name="VerifiedAtUtc">最近一次成功驗證時間。</param>
    /// <param name="MatchedProfile">與目前帳號／組織相符的已保存 profile。</param>
    /// <param name="Message">安全且可供畫面顯示的狀態說明。</param>
    public sealed record CurrentIdentity(
        IdentityStatus Status,
        string? AccountUuid,
        string? OrganizationUuid,
        string? MaskedEmail,
        DateTimeOffset? VerifiedAtUtc,
        ClaudeAccountProfile? MatchedProfile,
        string? Message
    );

    /// <summary>
    /// 提供 Claude 頁面需要的 profile、identity、程序與復原狀態。
    /// </summary>
    /// <param name="Profiles">已保存的 Claude profiles。</param>
    /// <param name="CurrentIdentity">目前 Desktop 身分辨識結果。</param>
    /// <param name="ProcessStatus">獨立讀取的 Claude Desktop 程序狀態。</param>
    /// <param name="PendingTransaction">需要復原的未終止交易。</param>
    /// <param name="LoadedAtUtc">頁面狀態載入時間。</param>
    /// <param name="AddAccountSession">進行中的新增帳號流程；沒有流程或流程已終止時為 <see langword="null" />。</param>
    public sealed record PageState(
        IReadOnlyList<ClaudeAccountProfile> Profiles,
        CurrentIdentity CurrentIdentity,
        IClaudeDesktopProcessController.ProcessStatus ProcessStatus,
        ClaudeSwitchTransaction? PendingTransaction,
        DateTimeOffset LoadedAtUtc,
        ClaudeAddAccountSession? AddAccountSession = null
    ) {
        /// <summary>
        /// 判斷是否有進行中的新增帳號流程，期間不可切換帳號或變更帳號清單。
        /// </summary>
        public bool AddAccountInProgress => AddAccountSession is not null;

        /// <summary>
        /// 判斷是否有待復原交易並應停用新增、覆寫 profile 與切換操作。
        /// </summary>
        public bool RecoveryRequired => (PendingTransaction is not null
                && PendingTransaction.CurrentStage != ClaudeSwitchTransaction.Stage.CommittedCleanupPending)
            || CurrentIdentity.Status == IdentityStatus.RecoveryRequired;

        /// <summary>
        /// 判斷切換已提交且只待清理該交易的 history 暫存。
        /// </summary>
        public bool CleanupPending => PendingTransaction?.CurrentStage
            == ClaudeSwitchTransaction.Stage.CommittedCleanupPending;
    }

    /// <summary>
    /// 定義保存目前 Claude profile 的結果狀態。
    /// </summary>
    public enum CaptureOutcome {
        /// <summary>已保存或更新目前 profile。</summary>
        Saved,

        /// <summary>Claude Desktop 正在執行或於保存期間重新啟動。</summary>
        DesktopRunning,

        /// <summary>目前無法確認 Claude Desktop 程序已停止。</summary>
        ProcessStatusUnknown,

        /// <summary>目前 Desktop 身分無法確認。</summary>
        IdentityUnavailable,

        /// <summary>已有待復原交易。</summary>
        RecoveryRequired,

        /// <summary>現有 profile 綁定與目前 Desktop 安裝不同。</summary>
        BindingMismatch,

        /// <summary>Profile catalog 已被其他作業更新。</summary>
        Conflict,

        /// <summary>保存作業失敗。</summary>
        Failed,

        /// <summary>有進行中的新增帳號流程。</summary>
        AddAccountInProgress
    }

    /// <summary>
    /// 回傳保存目前 profile 的狀態與 profile 資料。
    /// </summary>
    /// <param name="Outcome">保存結果。</param>
    /// <param name="Profile">成功保存的 profile。</param>
    /// <param name="Message">安全且可供畫面顯示的結果訊息。</param>
    public sealed record CaptureResult(CaptureOutcome Outcome, ClaudeAccountProfile? Profile, string Message);

    /// <summary>
    /// 定義帳號在清單中的移動方向。
    /// </summary>
    public enum MoveDirection {
        /// <summary>往清單前方移動。</summary>
        Up,

        /// <summary>往清單後方移動。</summary>
        Down
    }

    /// <summary>
    /// 回傳帳號清單變更的結果。
    /// </summary>
    /// <param name="Saved">變更已保存或不需變更時為 <see langword="true" />。</param>
    /// <param name="Message">可供畫面顯示的結果訊息；無需提示時為 <see langword="null" />。</param>
    public sealed record MetadataResult(bool Saved, string? Message);
}
