using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 第一次要求檢查時，讓另一個流程的檢查搶先取得作業鎖並開始，重現定時檢查與補查同時發生。
/// </summary>
internal sealed class RacingUpdateService : IUpdateService {
    private readonly IUpdateService inner;
    private readonly TaskCompletionSource raceRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource raceFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int checkCount;

    public RacingUpdateService(IUpdateService inner) {
        this.inner = inner;
        // 在建構時就啟動，與要求檢查的一方屬於不同的執行內容。
        _ = Task.Run(async () => {
            await raceRequested.Task;
            await inner.CheckAsync();
        });
    }

    public event EventHandler? StateChanged {
        add => inner.StateChanged += value;
        remove => inner.StateChanged -= value;
    }

    public event EventHandler<UpdateReadyEventArgs>? UpdateReady {
        add => inner.UpdateReady += value;
        remove => inner.UpdateReady -= value;
    }

    public event EventHandler? ApplyAvailabilityChanged {
        add => inner.ApplyAvailabilityChanged += value;
        remove => inner.ApplyAvailabilityChanged -= value;
    }

    public UpdateState State => inner.State;

    public bool IsAutoCheckEnabled => inner.IsAutoCheckEnabled;

    public UpdateDownloadMode DownloadMode => inner.DownloadMode;

    /// <summary>
    /// 取得第一次要求檢查返回時完成的作業。
    /// </summary>
    public Task RaceFinished => raceFinished.Task;

    public async Task<UpdateState> CheckAsync(CancellationToken cancellationToken = default) {
        if (Interlocked.Increment(ref checkCount) != 1) {
            return await inner.CheckAsync(cancellationToken);
        }

        raceRequested.SetResult();
        await UpdateHarness.WaitUntilAsync(() => inner.State.Phase == UpdatePhase.Checking, "另一個檢查開始");
        UpdateState state = await inner.CheckAsync(cancellationToken);
        raceFinished.SetResult();
        return state;
    }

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
