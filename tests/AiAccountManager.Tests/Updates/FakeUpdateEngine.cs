using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 取代 Velopack 引擎，記錄呼叫次數與檢查使用的來源。
/// </summary>
internal sealed class FakeUpdateEngine : IUpdateEngine {
    private int checkCount;
    private int downloadCount;
    private int applyCount;

    public bool IsInstalled { get; set; } = true;

    public string CurrentVersion => "1.0.0";

    public bool HasPendingUpdate => false;

    public string? AvailableVersion { get; set; } = "1.0.1";

    public string ReleaseNotes { get; set; } = "修正項目";

    public UpdateSourceSelection? LastSource { get; private set; }

    public int CheckCount => Volatile.Read(ref checkCount);

    public int DownloadCount => Volatile.Read(ref downloadCount);

    public int ApplyCount => Volatile.Read(ref applyCount);

    public int ApplyOnExitCount { get; private set; }

    public bool FailApply { get; set; }

    public TaskCompletionSource? CheckGate { get; set; }

    public TaskCompletionSource? DownloadGate { get; set; }

    public async Task<UpdateOffer?> CheckAsync(UpdateSourceSelection source, CancellationToken cancellationToken) {
        LastSource = source;
        Interlocked.Increment(ref checkCount);
        if (CheckGate is not null) {
            await CheckGate.Task.WaitAsync(cancellationToken);
        }

        return AvailableVersion is null ? null : new UpdateOffer { Version = AvailableVersion, ReleaseNotes = ReleaseNotes };
    }

    public async Task DownloadAsync(UpdateOffer offer, IProgress<int> progress, CancellationToken cancellationToken) {
        Interlocked.Increment(ref downloadCount);
        if (DownloadGate is not null) {
            await DownloadGate.Task.WaitAsync(cancellationToken);
        }
    }

    public void ApplyAndRestart(UpdateOffer offer) {
        Interlocked.Increment(ref applyCount);
        if (FailApply) {
            throw new InvalidOperationException("synthetic apply failure");
        }
    }

    public void ApplyOnExit(UpdateOffer? offer) => ApplyOnExitCount++;
}
