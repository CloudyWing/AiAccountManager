using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 定義額度刷新的觸發來源。
/// </summary>
public enum AgyRefreshTrigger {
    /// <summary>排程或進入頁面時的刷新，遵守失敗退避。</summary>
    Scheduled,

    /// <summary>使用者手動刷新，不受失敗退避限制。</summary>
    Manual
}

/// <summary>
/// 執行 <c>agy usage --json</c> 查詢目前登入的 Antigravity 帳號額度，並保存結果。
/// </summary>
public sealed class AgyQuotaService {
    private const int MaximumFailureCount = 30;
    private const string StaleSuffix = "顯示的是上次成功的結果。";
    private const string FailedMessage = "目前無法查詢額度，請確認 agy 已登入後再刷新。";
    private const string TimedOutMessage = "額度查詢逾時，請稍後再試。";
    private const string IncompleteMessage = "額度資料格式無法辨識，請稍後再試。";
    private const string NotInstalledMessage = "找不到 agy CLI，請先安裝並登入後再刷新。";
    private const string NotQueriedMessage = "尚未查詢額度。";
    private const string UnreadableStoredMessage = "先前保存的額度資料無法讀取，請重新整理。";
    private const string ConflictMessage = "額度資料已在其他作業中更新，顯示最新保存的資料。";
    private const string ConflictWithoutDataMessage = "額度資料已在其他作業中更新，目前沒有可顯示的額度，請重新整理。";
    private const string SaveFailedMessage = "無法保存額度查詢結果，顯示的是上次成功的結果。";
    private const string SaveFailedWithoutDataMessage = "無法保存額度查詢結果，目前沒有可顯示的額度。";

    private readonly IAgyUsageClient usageClient;
    private readonly IAgyQuotaRepository quotaRepository;
    private readonly IBusyCoordinator operationCoordinator;
    private readonly IClock clock;
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private readonly Lock stateLock = new();
    private AgyQuotaSnapshot.View? currentView;
    private long writeVersion;
    private long readSequence;
    private long publishedReadSequence;
    private UnsavedMark? unsavedMark;

    /// <summary>
    /// 建立 agy 額度查詢服務。
    /// </summary>
    /// <param name="usageClient">執行 agy 額度查詢的 client。</param>
    /// <param name="quotaRepository">保存額度快照的 repository。</param>
    /// <param name="operationCoordinator">協調額度作業與更新套用的互斥。</param>
    /// <param name="clock">目前 UTC 時間來源。</param>
    public AgyQuotaService(
        IAgyUsageClient usageClient,
        IAgyQuotaRepository quotaRepository,
        IBusyCoordinator operationCoordinator,
        IClock clock
    ) {
        this.usageClient = usageClient;
        this.quotaRepository = quotaRepository;
        this.operationCoordinator = operationCoordinator;
        this.clock = clock;
    }

    /// <summary>
    /// 於額度 view 更新時發生。
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 取得記憶體中的最新額度 view。
    /// </summary>
    /// <returns>本次執行期間載入或查詢過的 view；尚未載入時為 <see langword="null" />。</returns>
    public AgyQuotaSnapshot.View? GetCurrentView() {
        lock (stateLock) {
            return currentView;
        }
    }

    /// <summary>
    /// 載入最近一次保存的額度 view，不執行 agy。保存檔自上次保存失敗或衝突後沒有變動時，改回傳記憶體中的失敗 view。
    /// </summary>
    /// <param name="cancellationToken">取消載入作業的權杖。</param>
    /// <returns>
    /// 最近一次保存的額度資料；保存失敗或衝突後保存檔未變動時，為記憶體中只含已保存快照與失敗訊息的 view。
    /// </returns>
    public async Task<AgyQuotaSnapshot.View> GetViewAsync(CancellationToken cancellationToken) {
        long observedVersion;
        long readTicket;
        lock (stateLock) {
            if (currentView is { Status: AgyQuotaSnapshot.RefreshStatus.Refreshing } current) {
                return current;
            }

            observedVersion = writeVersion;
            readTicket = ++readSequence;
        }

        IAgyQuotaRepository.Snapshot? snapshot = await quotaRepository.LoadAsync(cancellationToken);
        AgyQuotaSnapshot.View view = CreateStoredView(snapshot);

        bool changed;
        lock (stateLock) {
            // 讀取期間若有寫入作業更新 view，該結果比本次載入的快照新，不得被覆蓋。
            if (writeVersion != observedVersion && currentView is not null) {
                return currentView;
            }

            // 較新的讀取已經發佈時，本次較舊的讀取結果不得蓋回。判定依據是已發佈的最大序號，
            // 不是已配發的最大序號，較新的讀取尚未完成時，較舊的讀取仍可發佈。
            if (readTicket < publishedReadSequence && currentView is not null) {
                return currentView;
            }

            publishedReadSequence = readTicket;

            // 保存失敗或衝突後發佈的 view 只含已保存的快照與失敗訊息，保存檔沒有再變動時仍然有效，
            // 重讀到相同雜湊不得用保存檔的內容覆蓋它。雜湊不同表示檔案已被改寫，以保存檔為準。
            if (unsavedMark is not null && currentView is not null) {
                // 發佈失敗 view 時重讀雜湊失敗，沒有可比對的基準。這次成功讀到的雜湊成為基準，
                // 失敗 view 繼續顯示，之後保存檔再變動才讓它消失。
                if (!unsavedMark.HasBaseline) {
                    unsavedMark = new UnsavedMark(snapshot?.Sha256);
                    return currentView;
                }

                if (string.Equals(unsavedMark.Sha256, snapshot?.Sha256, StringComparison.Ordinal)) {
                    return currentView;
                }

                unsavedMark = null;
            }

            changed = currentView is null || !HasSameContent(currentView, view);
            currentView = view;
        }

        if (changed) {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        return view;
    }

    /// <summary>
    /// 執行一次額度查詢並保存結果。排程與手動刷新由同一道閘門序列化。
    /// </summary>
    /// <param name="trigger">刷新的觸發來源，排程來源遵守失敗退避。</param>
    /// <param name="cancellationToken">取消等待與查詢的權杖。</param>
    /// <returns>最新的額度 view；失敗時保留最近一次成功的快照。</returns>
    /// <exception cref="OperationCanceledException">等待或查詢被取消，額度 view 還原為刷新開始前的狀態。</exception>
    public async Task<AgyQuotaSnapshot.View> RefreshAsync(
        AgyRefreshTrigger trigger,
        CancellationToken cancellationToken
    ) {
        await refreshGate.WaitAsync(cancellationToken);
        try {
            await using IOperationLease lease = await operationCoordinator
                .BeginOperationAsync(new BusyOperationOptions(), cancellationToken);
            return await RefreshCoreAsync(trigger, lease.CancellationToken);
        } finally {
            refreshGate.Release();
        }
    }

    private async Task<AgyQuotaSnapshot.View> RefreshCoreAsync(
        AgyRefreshTrigger trigger,
        CancellationToken operationToken
    ) {
        IAgyQuotaRepository.Snapshot? stored;
        try {
            stored = await quotaRepository.LoadAsync(operationToken);
        } catch (OperationCanceledException) when (operationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            stored = null;
        }

        AgyQuotaSnapshot.View? previousView = stored?.View;
        AgyQuotaSnapshot? previousSnapshot = previousView?.Snapshot;
        int previousFailures = previousView?.FailureCount ?? 0;
        // 查詢被取消時還原為這個 view 與其保存失敗記錄，使取消不改變畫面與後續讀取看到的資料。
        // 兩者在同一個鎖內取得，避免還原出彼此不對應的組合。
        AgyQuotaSnapshot.View restoreView;
        UnsavedMark? restoreMark;
        lock (stateLock) {
            restoreView = currentView ?? CreateStoredView(stored);
            restoreMark = unsavedMark;
        }

        if (trigger == AgyRefreshTrigger.Scheduled
            && previousView is {
                Status: AgyQuotaSnapshot.RefreshStatus.Error
                    or AgyQuotaSnapshot.RefreshStatus.Stale
                    or AgyQuotaSnapshot.RefreshStatus.Incomplete
            }
            && previousView.RetryAtUtc > clock.UtcNow
        ) {
            lock (stateLock) {
                // 保存失敗或衝突的提示持續到保存檔變動為止。保存檔沒有變動（或基準未定）時，
                // 退避只決定不重新查詢，不取代目前的失敗 view，也不清除它的記錄。
                if (currentView is not null
                    && unsavedMark is { } mark
                    && (!mark.HasBaseline || string.Equals(mark.Sha256, stored?.Sha256, StringComparison.Ordinal))
                ) {
                    return currentView;
                }

                currentView = previousView;
                unsavedMark = null;
                writeVersion++;
            }

            return previousView;
        }

        SetView(new AgyQuotaSnapshot.View(
            previousSnapshot,
            AgyQuotaSnapshot.RefreshStatus.Refreshing,
            clock.UtcNow,
            null,
            previousFailures
        ));

        AgyQuotaSnapshot.View result;
        try {
            AgyUsageResult usage = await usageClient.QueryAsync(operationToken);
            result = CreateResult(usage, previousSnapshot, previousFailures);
        } catch (OperationCanceledException) when (operationToken.IsCancellationRequested) {
            // 取消不是 agy 的失敗，不累計失敗次數、不設退避也不保存，畫面還原為刷新開始前的 view。
            // 取消繼續傳給呼叫端，使呼叫端不會把還原的 view 當成本次刷新的結果。
            SetView(restoreView, restoreMark);
            throw;
        } catch (Exception) {
            result = CreateQueryFailure(previousSnapshot, previousFailures, FailedMessage);
        }

        return await SaveResultAsync(
            result,
            previousSnapshot,
            restoreView,
            restoreMark,
            stored?.Sha256,
            operationToken
        );
    }

    private static AgyQuotaSnapshot.View CreateStoredView(IAgyQuotaRepository.Snapshot? stored) {
        if (stored is null) {
            return new(null, AgyQuotaSnapshot.RefreshStatus.Unknown, null, NotQueriedMessage);
        }

        return stored.View
            ?? new(null, AgyQuotaSnapshot.RefreshStatus.Unknown, null, UnreadableStoredMessage);
    }

    private AgyQuotaSnapshot.View CreateResult(
        AgyUsageResult usage,
        AgyQuotaSnapshot? previousSnapshot,
        int previousFailures
    ) {
        switch (usage.Outcome) {
            case AgyUsageOutcome.Success:
                return CreateParsedView(usage.Output, previousSnapshot, previousFailures);
            case AgyUsageOutcome.NotInstalled:
                return CreateFailure(
                    previousSnapshot,
                    AgyQuotaSnapshot.RefreshStatus.NotInstalled,
                    NotInstalledMessage,
                    0,
                    null
                );
            case AgyUsageOutcome.TimedOut:
                return CreateQueryFailure(previousSnapshot, previousFailures, TimedOutMessage);
            default:
                return CreateQueryFailure(previousSnapshot, previousFailures, FailedMessage);
        }
    }

    private AgyQuotaSnapshot.View CreateParsedView(
        string? output,
        AgyQuotaSnapshot? previousSnapshot,
        int previousFailures
    ) {
        AgyUsageParser.ParseResult parsed;
        try {
            if (string.IsNullOrWhiteSpace(output)) {
                return CreateIncomplete(previousSnapshot, previousFailures);
            }

            using JsonDocument document = JsonDocument.Parse(output);
            parsed = AgyUsageParser.Parse(document.RootElement, clock.UtcNow);
        } catch (JsonException) {
            return CreateIncomplete(previousSnapshot, previousFailures);
        }

        return parsed.Outcome switch {
            AgyUsageParser.ParseOutcome.Complete when parsed.Snapshot is not null => new AgyQuotaSnapshot.View(
                parsed.Snapshot,
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                clock.UtcNow,
                null
            ),
            AgyUsageParser.ParseOutcome.CliReportedFailure => CreateQueryFailure(
                previousSnapshot,
                previousFailures,
                FailedMessage
            ),
            _ => CreateIncomplete(previousSnapshot, previousFailures)
        };
    }

    private AgyQuotaSnapshot.View CreateIncomplete(AgyQuotaSnapshot? previousSnapshot, int previousFailures) {
        int failures = Math.Min(previousFailures + 1, MaximumFailureCount);
        return CreateFailure(
            previousSnapshot,
            AgyQuotaSnapshot.RefreshStatus.Incomplete,
            IncompleteMessage,
            failures,
            NextRetryAt(failures)
        );
    }

    private AgyQuotaSnapshot.View CreateQueryFailure(
        AgyQuotaSnapshot? previousSnapshot,
        int previousFailures,
        string message
    ) {
        int failures = Math.Min(previousFailures + 1, MaximumFailureCount);
        return CreateFailure(
            previousSnapshot,
            previousSnapshot is null ? AgyQuotaSnapshot.RefreshStatus.Error : AgyQuotaSnapshot.RefreshStatus.Stale,
            message,
            failures,
            NextRetryAt(failures)
        );
    }

    private AgyQuotaSnapshot.View CreateFailure(
        AgyQuotaSnapshot? previousSnapshot,
        AgyQuotaSnapshot.RefreshStatus noSnapshotStatus,
        string message,
        int failureCount,
        DateTimeOffset? retryAtUtc
    ) {
        // Incomplete 保留自己的狀態，其餘狀態在有舊快照時降為 Stale。
        AgyQuotaSnapshot.RefreshStatus status = previousSnapshot is null
            || noSnapshotStatus == AgyQuotaSnapshot.RefreshStatus.Incomplete
            ? noSnapshotStatus
            : AgyQuotaSnapshot.RefreshStatus.Stale;
        return new AgyQuotaSnapshot.View(
            previousSnapshot,
            status,
            clock.UtcNow,
            previousSnapshot is null ? message : message + StaleSuffix,
            failureCount,
            retryAtUtc
        );
    }

    private DateTimeOffset NextRetryAt(int failureCount) {
        int exponent = Math.Clamp(failureCount - 1, 0, 5);
        double baseMinutes = Math.Min(30, Math.Pow(2, exponent));
        double jitter = 0.8 + Random.Shared.NextDouble() * 0.4;
        return clock.UtcNow + TimeSpan.FromMinutes(baseMinutes * jitter);
    }

    private async Task<AgyQuotaSnapshot.View> SaveResultAsync(
        AgyQuotaSnapshot.View view,
        AgyQuotaSnapshot? previousSnapshot,
        AgyQuotaSnapshot.View restoreView,
        UnsavedMark? restoreMark,
        string? expectedSha256,
        CancellationToken cancellationToken
    ) {
        // 沒有保存成功時記錄發佈當下的保存檔雜湊，GetViewAsync 以它判斷保存檔是否已被改寫。
        UnsavedMark? mark = null;
        bool needsCurrentMark = false;
        try {
            IAgyQuotaRepository.SaveResult save = await quotaRepository
                .SaveAsync(view, expectedSha256, cancellationToken);
            if (save.Saved && save.Snapshot?.View is not null) {
                view = save.Snapshot.View;
            } else if (save.Conflict) {
                IAgyQuotaRepository.Snapshot? latest = await quotaRepository.LoadAsync(cancellationToken);
                view = CreateUnsavedView(
                    view,
                    latest?.View?.Snapshot,
                    ConflictMessage,
                    ConflictWithoutDataMessage
                );
                mark = new UnsavedMark(latest?.Sha256);
            } else {
                view = CreateUnsavedView(view, previousSnapshot, SaveFailedMessage, SaveFailedWithoutDataMessage);
                needsCurrentMark = true;
            }
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // 查詢結果尚未保存就被取消，與查詢階段的取消相同，還原為刷新開始前的 view 並繼續傳出取消。
            SetView(restoreView, restoreMark);
            throw;
        } catch (Exception) {
            view = CreateUnsavedView(view, previousSnapshot, SaveFailedMessage, SaveFailedWithoutDataMessage);
            needsCurrentMark = true;
        }

        if (needsCurrentMark) {
            // 保存失敗時檔案可能已在刷新開始後被改寫，記錄必須是發佈當下的雜湊，不能沿用刷新開始時的雜湊。
            try {
                mark = await ReadCurrentMarkAsync(cancellationToken);
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                SetView(restoreView, restoreMark);
                throw;
            }
        }

        SetView(view, mark);
        return view;
    }

    // 重讀失敗時沒有發佈當下的雜湊，也不能沿用刷新開始時的雜湊（檔案可能在刷新期間被改寫），
    // 因此回傳尚無基準的記錄，由下一次成功的讀取建立基準。顯示的內容仍只用已保存的快照。
    private async Task<UnsavedMark> ReadCurrentMarkAsync(CancellationToken cancellationToken) {
        try {
            IAgyQuotaRepository.Snapshot? current = await quotaRepository.LoadAsync(cancellationToken);
            return new UnsavedMark(current?.Sha256);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            return UnsavedMark.WithoutBaseline;
        }
    }

    // 本次查詢結果沒有保存，畫面不得顯示它；只顯示已保存的快照，沒有時為無快照的 Error。
    private static AgyQuotaSnapshot.View CreateUnsavedView(
        AgyQuotaSnapshot.View unsaved,
        AgyQuotaSnapshot? savedSnapshot,
        string messageWithData,
        string messageWithoutData
    ) {
        return unsaved with {
            Snapshot = savedSnapshot,
            Status = savedSnapshot is null ? AgyQuotaSnapshot.RefreshStatus.Error : AgyQuotaSnapshot.RefreshStatus.Stale,
            Message = savedSnapshot is null ? messageWithoutData : messageWithData
        };
    }

    private void SetView(AgyQuotaSnapshot.View view, UnsavedMark? mark = null) {
        lock (stateLock) {
            currentView = view;
            unsavedMark = mark;
            writeVersion++;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool HasSameContent(AgyQuotaSnapshot.View left, AgyQuotaSnapshot.View right) {
        if (left.Status != right.Status
            || left.LastAttemptAtUtc != right.LastAttemptAtUtc
            || left.Message != right.Message
            || left.FailureCount != right.FailureCount
            || left.RetryAtUtc != right.RetryAtUtc
        ) {
            return false;
        }

        if (left.Snapshot is null || right.Snapshot is null) {
            return left.Snapshot is null && right.Snapshot is null;
        }

        return left.Snapshot.RetrievedAtUtc == right.Snapshot.RetrievedAtUtc
            && left.Snapshot.Groups.SequenceEqual(right.Snapshot.Groups);
    }

    // 保存失敗或衝突後發佈 view 時的保存檔雜湊；保存檔不存在時為 null。
    // HasBaseline 為 false 表示發佈時讀不到雜湊，尚未有可比對的基準。
    private sealed record UnsavedMark(string? Sha256, bool HasBaseline = true) {
        public static UnsavedMark WithoutBaseline { get; } = new(null, false);
    }
}
