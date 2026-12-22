using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 以套件的外部啟動器在系統預設瀏覽器開啟登入網址。
/// </summary>
/// <remarks>
/// 套件允許 http 與 https；登入網址只接受不含帳號密碼的 HTTPS，因此在呼叫套件前另行檢查。
/// </remarks>
public sealed class DesktopExternalBrowserLauncher : IExternalBrowserLauncher {
    private readonly IExternalLauncher launcher;

    /// <summary>
    /// 建立登入用瀏覽器介面。
    /// </summary>
    /// <param name="launcher">套件的外部啟動器。</param>
    public DesktopExternalBrowserLauncher(IExternalLauncher launcher) {
        ArgumentNullException.ThrowIfNull(launcher);
        this.launcher = launcher;
    }

    /// <inheritdoc/>
    public async Task OpenAsync(Uri uri, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(uri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)) {
            throw new ArgumentException("Only a validated absolute HTTPS OAuth URL can be opened.", nameof(uri));
        }

        ExternalLaunchStatus status = await launcher.OpenUrlAsync(uri.AbsoluteUri, cancellationToken);
        if (status != ExternalLaunchStatus.Started) {
            throw new InvalidOperationException("The system browser could not be started.");
        }
    }
}
