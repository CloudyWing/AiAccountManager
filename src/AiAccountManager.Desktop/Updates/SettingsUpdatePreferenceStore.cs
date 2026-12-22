using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Desktop.Updates;

/// <summary>
/// 把更新偏好保存在 <c>settings.json</c>。下載方式固定為由使用者按下才下載。
/// </summary>
public sealed class SettingsUpdatePreferenceStore : IUpdatePreferenceStore {
    private readonly SettingsService settings;
    private int pendingSaves;

    /// <summary>
    /// 建立讀寫指定設定服務的偏好儲存。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    public SettingsUpdatePreferenceStore(SettingsService settings) {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
    }

    /// <summary>
    /// 取得是否有尚未完成的自動檢查偏好保存。
    /// </summary>
    public bool HasPendingSave => Volatile.Read(ref pendingSaves) > 0;

    /// <inheritdoc/>
    public bool LoadAutoCheckEnabled() => settings.Settings?.AutoCheckUpdates ?? true;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">設定無法保存。</exception>
    public async Task SaveAutoCheckEnabledAsync(bool enabled, CancellationToken cancellationToken) {
        Interlocked.Increment(ref pendingSaves);
        bool saved;
        try {
            saved = await settings.UpdateAsync(
                current => current with { AutoCheckUpdates = enabled },
                cancellationToken
            ).ConfigureAwait(false);
        } finally {
            Interlocked.Decrement(ref pendingSaves);
        }

        if (!saved) {
            throw new InvalidOperationException("無法保存自動檢查更新的設定。");
        }
    }

    /// <inheritdoc/>
    public UpdateDownloadMode? LoadDownloadMode() => UpdateDownloadMode.Manual;

    /// <inheritdoc/>
    public Task SaveDownloadModeAsync(UpdateDownloadMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
}
