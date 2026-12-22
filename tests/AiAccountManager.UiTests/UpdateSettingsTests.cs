using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 驗證設定頁的更新區、自訂更新來源的輸入檢查與關於頁的資料夾按鈕。
/// </summary>
[TestFixture]
[Category(UiTestCategory.Name)]
[NonParallelizable]
public sealed class UpdateSettingsTests {
    private const string FeedPanelName = "自訂更新來源";
    private const string SaveFeedName = "保存更新來源";

    private PackageSession? session;

    private PackageSession Session => session ?? throw new InvalidOperationException("Desktop 程式尚未啟動。");

    [OneTimeSetUp]
    public void LaunchApplication() {
        session = DesktopAppSession.Launch();
        session.WaitForAnyPageTitle();
    }

    [OneTimeTearDown]
    public void CloseApplication() {
        session?.Dispose();
        session = null;
    }

    [Test]
    public void SettingsPage_ShowsUpdateSectionWithCollapsedSourceAndNoDownloadMode() {
        OpenPage("設定", "設定");
        Session.WaitForElement("檢查更新", ControlType.Button);

        List<string> names = DocumentNames();

        using (Assert.EnterMultipleScope()) {
            Assert.That(names, Does.Contain("軟體更新"));
            Assert.That(names.Any(name => name.StartsWith("目前版本 v", StringComparison.Ordinal)), Is.True);
            Assert.That(names, Does.Contain(FeedPanelName));
            Assert.That(names, Does.Not.Contain("更新模式"));
            Assert.That(names, Does.Not.Contain("自動背景下載"));
            Assert.That(names, Does.Not.Contain(SaveFeedName), "自訂來源預設應收合。");
        }
    }

    [Test]
    public void SettingsPage_InvalidSource_ShowsErrorAndKeepsSettingsFile() {
        OpenPage("設定", "設定");
        string settingsPath = Path.Combine(Session.DataDirectory, "settings.json");
        string? before = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;

        // 帶 aria-expanded 的按鈕在 UIA 只公開 ExpandCollapse，沒有 Invoke。
        Session.WaitForElement(FeedPanelName, ControlType.Button).Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement save = Session.WaitForElement(SaveFeedName, ControlType.Button);
        AutomationElement input = Document().FindFirstDescendant(
                cf => cf.ByControlType(ControlType.Edit).And(cf.ByName("更新來源網址（選填）"))
            )
            ?? throw new AssertionException("找不到更新來源欄位。");

        input.Patterns.Value.Pattern.SetValue("http://example.com");
        DesktopAppSession.Activate(save);

        bool shown = Retry.WhileFalse(
            () => DocumentNames().Exists(name => name.Contains("HTTPS 網址", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(250),
            ignoreException: true
        ).Result;
        using (Assert.EnterMultipleScope()) {
            Assert.That(shown, Is.True, "應顯示網址格式錯誤。");
            Assert.That(File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null, Is.EqualTo(before));
        }
    }

    [Test]
    public void AboutPage_ShowsSingleOpenDataFolderButton() {
        OpenPage("關於", "關於");
        Session.WaitForElement("開啟資料資料夾", ControlType.Button);

        AutomationElement[] buttons = Document().FindAllDescendants(
            cf => cf.ByControlType(ControlType.Button).And(cf.ByName("開啟資料資料夾"))
        );

        Assert.That(buttons, Has.Length.EqualTo(1));
    }

    // 先回儀表板再開啟目標頁，讓頁面重新建立，不沿用前一個測試展開的狀態。
    private void OpenPage(string linkName, string title) {
        DesktopAppSession.Activate(Session.WaitForElement("儀表板", ControlType.Hyperlink));
        Session.WaitForPageTitle("儀表板");
        DesktopAppSession.Activate(Session.WaitForElement(linkName, ControlType.Hyperlink));
        Session.WaitForPageTitle(title);
    }

    private AutomationElement Document()
        => Session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document))
            ?? throw new AssertionException("找不到文件元素。");

    private List<string> DocumentNames()
        => [.. Document().FindAllDescendants().Select(element => element.Properties.Name.ValueOrDefault ?? "")];
}
