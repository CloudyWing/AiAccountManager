using CloudyWing.AiAccountManager.Application.Settings;
using Microsoft.Extensions.Hosting;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 在任何背景服務啟動前載入設定。
/// </summary>
/// <remarks>
/// Generic Host 會先完成全部的 <see cref="IHostedLifecycleService.StartingAsync"/>，再呼叫任何
/// <see cref="IHostedService.StartAsync"/>，因此背景服務開始時設定已在快取。載入失敗不擲出例外，App 照常開啟。
/// </remarks>
public sealed class SettingsInitializationService : IHostedLifecycleService {
    private readonly SettingsService settings;

    /// <summary>
    /// 建立設定預先載入服務。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    public SettingsInitializationService(SettingsService settings) {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
    }

    /// <inheritdoc/>
    public Task StartingAsync(CancellationToken cancellationToken) => settings.InitializeAsync(cancellationToken);

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
