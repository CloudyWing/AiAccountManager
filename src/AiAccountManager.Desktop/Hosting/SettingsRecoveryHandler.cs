using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 設定讀取失敗後重新載入成功時，讓主題、自動檢查偏好與更新檢查回到設定檔的狀態。
/// </summary>
/// <remarks>
/// 主題服務與更新服務只在建立時讀取一次偏好，建立時設定未載入就會停在預設值。
/// 重新載入的入口有多個，因此一律由設定服務的狀態變更判斷。
/// </remarks>
public sealed partial class SettingsRecoveryHandler : IDisposable {
    private readonly SettingsService settings;
    private readonly IUpdateService updates;
    private readonly ThemeService theme;
    private readonly SettingsUpdatePreferenceStore updatePreferences;
    private readonly SettingsThemePreferenceStore themePreferences;
    private readonly SettingsUpdateFeedProvider feedProvider;
    private readonly ILogger logger;
    private int isLoaded;

    /// <summary>
    /// 建立處理物件並開始監看。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    /// <param name="updates">更新服務。</param>
    /// <param name="theme">主題服務。</param>
    /// <param name="updatePreferences">更新偏好儲存。</param>
    /// <param name="themePreferences">主題偏好儲存。</param>
    /// <param name="feedProvider">更新來源提供者。</param>
    /// <param name="logger">記錄器。</param>
    public SettingsRecoveryHandler(
        SettingsService settings,
        IUpdateService updates,
        ThemeService theme,
        SettingsUpdatePreferenceStore updatePreferences,
        SettingsThemePreferenceStore themePreferences,
        SettingsUpdateFeedProvider feedProvider,
        ILogger<SettingsRecoveryHandler>? logger = null
    ) {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(updatePreferences);
        ArgumentNullException.ThrowIfNull(themePreferences);
        ArgumentNullException.ThrowIfNull(feedProvider);
        this.settings = settings;
        this.updates = updates;
        this.theme = theme;
        this.updatePreferences = updatePreferences;
        this.themePreferences = themePreferences;
        this.feedProvider = feedProvider;
        this.logger = logger ?? NullLogger<SettingsRecoveryHandler>.Instance;
        isLoaded = settings.Settings is null ? 0 : 1;
        settings.StateChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 取得最近一次同步的工作；尚未同步時為已完成的工作。
    /// </summary>
    public Task Synchronization { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    public void Dispose() {
        settings.StateChanged -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) {
        // 只在未載入轉為已載入時同步；同步本身的保存會再次引發事件，此時狀態沒有轉換。
        AppSettings? current = settings.Settings;
        bool wasLoaded = Interlocked.Exchange(ref isLoaded, current is null ? 0 : 1) == 1;
        if (current is null || wasLoaded) {
            return;
        }

        Synchronization = SynchronizeAsync(current);
    }

    private async Task SynchronizeAsync(AppSettings loaded) {
        try {
            // 有保存中的偏好代表使用者剛改過，設定檔的舊值不可蓋掉它。
            Task themeSynchronized = themePreferences.HasPendingSave
                ? Task.CompletedTask
                : theme.SetModeAsync(SettingsThemePreferenceStore.ToThemeMode(loaded.ThemeMode));
            Task autoCheckSynchronized = updatePreferences.HasPendingSave
                ? Task.CompletedTask
                : updates.SetAutoCheckEnabledAsync(loaded.AutoCheckUpdates);
            await Task.WhenAll(themeSynchronized, autoCheckSynchronized);

            if (feedProvider.ConsumeUnloadedFailure() && updates.IsAutoCheckEnabled) {
                await updates.CheckAsync();
            }
        } catch (Exception exception) {
            LogSynchronizationFailed(exception);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "重新載入設定後同步偏好失敗。")]
    private partial void LogSynchronizationFailed(Exception exception);
}
