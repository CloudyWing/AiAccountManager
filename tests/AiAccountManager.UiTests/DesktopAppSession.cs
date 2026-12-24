using System.Reflection;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;
using PackageLaunchOptions = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppLaunchOptions;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 建立套件的桌面程式工作階段，並提供本專案的頁面標題與元素操作。
/// </summary>
/// <remarks>
/// 套件以 <c>DESKTOPKIT_USER_DATA_DIRECTORY</c> 把帳號、設定、記錄與 WebView2 資料導向暫存目錄，
/// 程式偵測到導向後也改用測試專用的單一執行個體與開機啟動名稱，不影響使用者正在使用的程式。
/// </remarks>
public static class DesktopAppSession {
    /// <summary>
    /// 主視窗標題，與 <c>AppIdentity.DisplayName</c> 一致。
    /// </summary>
    public const string WindowTitle = "AI 帳號管理工具";

    /// <summary>
    /// 可覆寫 Desktop 執行檔位置的環境變數名稱。
    /// </summary>
    public const string ExecutablePathVariable = "AIACCOUNTMANAGER_DESKTOP_EXE";

    private const string DataDirectoryVariable = "DESKTOPKIT_USER_DATA_DIRECTORY";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// 啟動桌面程式並等待啟動完成標記與主視窗。
    /// </summary>
    /// <param name="dataDirectory">指定沿用的資料目錄；未指定時使用本次工作階段的暫存目錄。</param>
    /// <returns>已就緒的工作階段。</returns>
    public static PackageSession Launch(string? dataDirectory = null) {
        PackageLaunchOptions options = CreateLaunchOptions();
        if (dataDirectory is not null) {
            AssertIsolated(dataDirectory);
            options.EnvironmentVariables[DataDirectoryVariable] = dataDirectory;
        }

        PackageSession session = PackageSession.Launch(options);
        try {
            AssertIsolated(session.DataDirectory);
        } catch {
            session.Dispose();
            throw;
        }

        return session;
    }

    /// <summary>
    /// 建立指向 Desktop 執行檔的啟動選項，資料目錄由套件導向暫存目錄。找不到執行檔時略過測試。
    /// </summary>
    /// <returns>可再調整參數與環境變數的啟動選項。</returns>
    public static PackageLaunchOptions CreateLaunchOptions() {
        string executablePath = ResolveExecutablePath();
        if (!File.Exists(executablePath)) {
            Assert.Ignore($"找不到 Desktop 執行檔：{executablePath}。請先建置方案，或以環境變數 {ExecutablePathVariable} 指定路徑。");
        }

        return new() {
            ExecutablePath = executablePath,
            TemporaryRootName = "AiAccountManager.UiTests"
        };
    }

    /// <summary>
    /// 等待 WebView2 文件標題（Blazor <c>PageTitle</c>）變成指定文字。
    /// </summary>
    /// <param name="session">工作階段。</param>
    /// <param name="title">預期的頁面標題。</param>
    public static void WaitForPageTitle(this PackageSession session, string title) {
        string? lastTitle = null;
        bool matched = Retry.WhileFalse(
            () => {
                lastTitle = session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document))?.Name;
                return string.Equals(lastTitle, title, StringComparison.Ordinal);
            },
            TimeSpan.FromSeconds(20),
            PollInterval,
            ignoreException: true
        ).Result;
        if (!matched) {
            throw new AssertionException($"頁面標題預期為「{title}」，實際為「{lastTitle ?? "(找不到文件元素)"}」。");
        }
    }

    /// <summary>
    /// 等待 WebView2 文件出現非空白的頁面標題。
    /// </summary>
    /// <param name="session">工作階段。</param>
    /// <returns>目前的頁面標題。</returns>
    public static string WaitForAnyPageTitle(this PackageSession session) {
        string? title = Retry.WhileNull(
            () => {
                string? name = session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document))?.Name;
                // index.html 的預設標題與視窗同名；Blazor 套用 PageTitle 後才算頁面就緒。
                return string.IsNullOrWhiteSpace(name) || name == WindowTitle ? null : name;
            },
            TimeSpan.FromSeconds(20),
            PollInterval,
            ignoreException: true
        ).Result;
        return title ?? throw new AssertionException("等待 20 秒後 WebView2 仍未顯示頁面標題。");
    }

    /// <summary>
    /// 以 Invoke pattern 觸發元素的預設動作。元素不支援時讓測試失敗，不以滑鼠點擊代替，避免點到使用者桌面上的其他視窗。
    /// </summary>
    /// <param name="element">要觸發的元素。</param>
    public static void Activate(AutomationElement element) {
        if (!element.Patterns.Invoke.TryGetPattern(out var invoke)) {
            throw new AssertionException($"元素「{element.Properties.Name.ValueOrDefault}」不支援 Invoke pattern。");
        }

        invoke.Invoke();
    }

    private static void AssertIsolated(string dataDirectory) {
        string productRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiAccountManager");
        Assert.That(Path.IsPathFullyQualified(dataDirectory), Is.True, "資料目錄必須是完整路徑。");
        Assert.That(
            Path.GetFullPath(dataDirectory).StartsWith(productRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFullPath(dataDirectory), productRoot, StringComparison.OrdinalIgnoreCase),
            Is.False,
            "測試不得使用真實資料目錄。");
    }

    private static string ResolveExecutablePath() {
        string? overridePath = Environment.GetEnvironmentVariable(ExecutablePathVariable);
        if (!string.IsNullOrWhiteSpace(overridePath)) {
            return Path.GetFullPath(overridePath);
        }

        string? builtPath = typeof(DesktopAppSession).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "DesktopExecutablePath")?.Value;
        return builtPath ?? throw new InvalidOperationException("測試組件缺少 DesktopExecutablePath 中繼資料。");
    }
}
