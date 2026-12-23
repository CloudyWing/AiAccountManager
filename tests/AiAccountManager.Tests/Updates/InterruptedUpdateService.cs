using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 輪到顯示通知時回報正在檢查，並在呼叫端處理完之前結束該次檢查，重現兩者交錯的時序。
/// </summary>
internal sealed class InterruptedUpdateService : IUpdateService {
    private readonly IUpdateService inner;
    private int remainingReads = -1;

    public InterruptedUpdateService(IUpdateService inner) {
        this.inner = inner;
    }

    public event EventHandler? StateChanged;

    public event EventHandler<UpdateReadyEventArgs>? UpdateReady {
        add => inner.UpdateReady += value;
        remove => inner.UpdateReady -= value;
    }

    public event EventHandler? ApplyAvailabilityChanged {
        add => inner.ApplyAvailabilityChanged += value;
        remove => inner.ApplyAvailabilityChanged -= value;
    }

    public UpdateState State {
        get {
            if (remainingReads < 0 || remainingReads-- > 0) {
                return inner.State;
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
            return inner.State with { Phase = UpdatePhase.Checking };
        }
    }

    public bool IsAutoCheckEnabled => inner.IsAutoCheckEnabled;

    public UpdateDownloadMode DownloadMode => inner.DownloadMode;

    /// <summary>
    /// 發出「有新版本」的狀態變更，並在輪到顯示通知的那次讀取交錯另一次檢查。
    /// </summary>
    public void CheckDuringNextShow() {
        // 事件處理先讀取兩次決定是否通知，第三次才是輪到顯示時的確認。
        remainingReads = 2;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<UpdateState> CheckAsync(CancellationToken cancellationToken = default)
        => inner.CheckAsync(cancellationToken);

    public Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        => inner.SetAutoCheckEnabledAsync(enabled, cancellationToken);

    public Task SetDownloadModeAsync(UpdateDownloadMode mode, CancellationToken cancellationToken = default)
        => inner.SetDownloadModeAsync(mode, cancellationToken);

    public void Start() => inner.Start();

    public Task<UpdateState> DownloadAsync(CancellationToken cancellationToken = default)
        => inner.DownloadAsync(cancellationToken);

    public bool CancelDownload() => inner.CancelDownload();

    public bool DismissAvailableUpdate() => inner.DismissAvailableUpdate();

    public UpdateApplyAvailability GetApplyAvailability() => inner.GetApplyAvailability();

    public Task<UpdateApplyResult> ApplyAndRestartAsync(CancellationToken cancellationToken = default)
        => inner.ApplyAndRestartAsync(cancellationToken);

    public Task<UpdateApplyResult> ApplyOnExitAsync(CancellationToken cancellationToken = default)
        => inner.ApplyOnExitAsync(cancellationToken);
}
