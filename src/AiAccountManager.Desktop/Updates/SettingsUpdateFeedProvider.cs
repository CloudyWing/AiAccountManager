using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Desktop.Updates;

/// <summary>
/// 以 <c>settings.json</c> 的更新來源提供更新網址。
/// </summary>
/// <remarks>
/// 只讀取 <see cref="SettingsService"/> 記憶體中的設定，不解析服務也不讀檔，服務容器釋放後仍可呼叫。
/// </remarks>
public sealed class SettingsUpdateFeedProvider : IUpdateFeedProvider {
    private readonly SettingsService settings;
    private int failedWithoutSettings;

    /// <summary>
    /// 建立讀取指定設定服務的提供者。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    public SettingsUpdateFeedProvider(SettingsService settings) {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
    }

    /// <summary>
    /// 取得並清除是否曾因設定尚未載入而無法提供網址。
    /// </summary>
    /// <returns>曾發生時為 <see langword="true" />。</returns>
    public bool ConsumeUnloadedFailure() => Interlocked.Exchange(ref failedWithoutSettings, 0) == 1;

    /// <summary>
    /// 取得目前的更新網址；沒有自訂來源時為預設的發佈來源。
    /// </summary>
    /// <returns>更新網址。</returns>
    /// <exception cref="InvalidOperationException">設定尚未載入。</exception>
    /// <exception cref="InvalidDataException">自訂來源不是不含帳密的絕對 HTTPS 網址。</exception>
    public string? GetCustomFeedUrl() {
        // 設定未載入時不可改用預設來源，否則會在使用者不知情下換掉自訂來源。
        if (settings.Settings is not { } current) {
            Interlocked.Exchange(ref failedWithoutSettings, 1);
            throw new InvalidOperationException("設定尚未載入。");
        }

        return UpdateFeedResolver.Resolve(current.UpdateFeedUrl).AbsoluteUri;
    }
}
