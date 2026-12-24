using CloudyWing.AiAccountManager.Application.Settings;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 可讓載入失敗、讓載入或保存停在讀寫前，並計算保存次數的設定儲存庫。
/// </summary>
internal sealed class ControlledSettingsRepository : ISettingsRepository {
    private readonly ISettingsRepository inner;

    public ControlledSettingsRepository(ISettingsRepository inner) {
        this.inner = inner;
    }

    public bool FailLoad { get; set; }

    public TaskCompletionSource? LoadGate { get; set; }

    public int SaveCount { get; private set; }

    public TaskCompletionSource SaveStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource? SaveGate { get; set; }

    public void ResetSaveStarted() => SaveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken) {
        if (FailLoad) {
            throw new IOException("Simulated settings load failure.");
        }

        if (LoadGate is not null) {
            await LoadGate.Task.WaitAsync(cancellationToken);
        }

        return await inner.LoadAsync(cancellationToken);
    }

    public async Task<ISettingsRepository.SaveResult> SaveAsync(
        AppSettings settings,
        string expectedSha256,
        CancellationToken cancellationToken
    ) {
        SaveCount++;
        SaveStarted.TrySetResult();
        if (SaveGate is not null) {
            await SaveGate.Task.WaitAsync(cancellationToken);
        }

        return await inner.SaveAsync(settings, expectedSha256, cancellationToken);
    }
}
