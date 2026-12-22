using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.DesktopKit.MudBlazor;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 以應用程式設定檔的主題欄位保存主題偏好。
/// </summary>
public sealed class SettingsThemePreferenceStore : IThemePreferenceStore {
    private readonly SettingsService settings;

    /// <summary>
    /// 建立主題偏好儲存區。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    public SettingsThemePreferenceStore(SettingsService settings) {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
    }

    /// <inheritdoc/>
    public ThemeMode Load() {
        return ToThemeMode(settings.Settings?.ThemeMode ?? AppThemeMode.System);
    }

    /// <summary>
    /// 將設定檔的主題值轉為套件的主題模式。
    /// </summary>
    /// <param name="mode">設定檔的主題值。</param>
    /// <returns>對應的主題模式。</returns>
    public static ThemeMode ToThemeMode(AppThemeMode mode) {
        return mode switch {
            AppThemeMode.Light => ThemeMode.Light,
            AppThemeMode.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">設定無法保存。</exception>
    public async Task SaveAsync(ThemeMode mode, CancellationToken cancellationToken) {
        AppThemeMode appMode = mode switch {
            ThemeMode.Light => AppThemeMode.Light,
            ThemeMode.Dark => AppThemeMode.Dark,
            _ => AppThemeMode.System
        };
        bool saved = await settings.UpdateAsync(current => current with { ThemeMode = appMode }, cancellationToken);
        if (!saved) {
            throw new InvalidOperationException("無法保存主題設定。");
        }
    }
}
