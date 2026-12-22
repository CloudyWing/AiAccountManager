using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 啟動一次桌面程式，驗證找不到 agy CLI 時的 Antigravity 頁面與儀表板卡片。
/// </summary>
/// <remarks>
/// 測試啟動的 App 使用導向後的資料目錄，此時 Antigravity 固定視為未安裝，不會執行本機的 agy，
/// 因此只驗證未安裝的畫面：狀態、原因、空狀態，以及沒有任何額度數字、額度條與重設時間。
/// 有額度時的顯示規則由元件測試以合成資料驗證。
/// </remarks>
[TestFixture]
[Category(UiTestCategory.Name)]
[NonParallelizable]
public sealed class AgyPageTests {
    private const string AgyLinkName = "Antigravity";
    private const string AgyPageTitle = "Antigravity 額度";
    private const string DashboardName = "儀表板";
    private const string DashboardAgyButtonName = "前往 Antigravity 頁面";
    private const string DashboardLoadingTextPrefix = "正在分別讀取";
    private const string DashboardRefreshingStatus = "額度更新中";
    private const string DashboardUnknownStatus = "額度未知";
    private const string RefreshButtonName = "刷新額度";
    private const string UnknownStatus = "未知";
    private const string NotInstalledReason = "找不到 agy CLI，請先安裝並登入後再刷新。";
    private const string EmptyStateText = "尚未取得額度。";
    private const string FullQuotaText = "額度充足";

    // 頁面的重設文字以「重設：」開頭，儀表板以「重設時間：」開頭。
    private const string ResetTextMarker = "重設";

    private static readonly string[] PageStatusLabels = ["資料有效", "更新中", "資料已過期", "資料不完整", "查詢失敗", UnknownStatus];

    // 任何以數字加百分號呈現的額度文字。
    private static readonly Regex PercentTextPattern = new(@"[0-9]+\s*%", RegexOptions.CultureInvariant);

    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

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
    public void AgyPage_AgyNotInstalled_ShowsUnknownStatusReasonAndEmptyState() {
        OpenPage(AgyLinkName, AgyPageTitle);

        PageContent page = WaitForNotInstalledPage();

        using (Assert.EnterMultipleScope()) {
            Assert.That(
                page.Names.Where(PageStatusLabels.Contains).Distinct(),
                Is.EqualTo(new[] { UnknownStatus }),
                "狀態標籤應只有「未知」。"
            );
            Assert.That(page.Names, Does.Contain(NotInstalledReason));
            Assert.That(page.Names, Does.Contain(EmptyStateText));
            AssertNoQuota(page.Names, page.ProgressBarCount);
        }
    }

    [Test]
    public void AgyPage_AgyNotInstalled_KeepsRefreshButtonEnabled() {
        OpenPage(AgyLinkName, AgyPageTitle);
        WaitForNotInstalledPage();

        AutomationElement refreshButton = Session.WaitForElement(RefreshButtonName, ControlType.Button);

        Assert.That(refreshButton.IsEnabled, Is.True);
    }

    [Test]
    public void Dashboard_AgyNotInstalled_ShowsUnknownCardWithReasonAndButtonOpensAgyPage() {
        OpenPage(DashboardName, DashboardName);

        AgyCard card = WaitForNotInstalledCard();

        using (Assert.EnterMultipleScope()) {
            Assert.That(card.Status, Is.EqualTo(DashboardUnknownStatus));
            Assert.That(card.Texts, Does.Contain(NotInstalledReason));
            AssertNoQuota(card.Texts, card.ProgressBarCount);
        }

        DesktopAppSession.Activate(WaitForLinkOrButton(DashboardAgyButtonName));
        Session.WaitForPageTitle(AgyPageTitle);
        Assert.That(WaitForNotInstalledPage().Names, Does.Contain(NotInstalledReason));
    }

    private static void AssertNoQuota(IReadOnlyList<string> names, int progressBarCount) {
        Assert.That(names.Where(name => PercentTextPattern.IsMatch(name)), Is.Empty, "不應有任何百分比文字。");
        Assert.That(progressBarCount, Is.Zero, "不應有任何額度條。");
        Assert.That(names, Does.Not.Contain(FullQuotaText));
        Assert.That(names.Where(name => name.Contains(ResetTextMarker, StringComparison.Ordinal)), Is.Empty, "不應有任何重設時間。");
    }

    private static string ReadName(AutomationElement element) {
        try {
            return element.Properties.Name.ValueOrDefault?.Trim() ?? "";
        } catch (COMException) {
            // 元素在列舉期間被 Blazor 重新繪製而失效，視為沒有文字。
            return "";
        }
    }

    private static bool IsControlType(AutomationElement element, ControlType controlType) {
        try {
            return element.ControlType == controlType;
        } catch (COMException) {
            return false;
        }
    }

    private static T WaitFor<T>(Func<T?> read, Func<T, bool> condition, Func<T, string> describe, string description)
        where T : class {
        T? last = null;
        T? matched = Retry.WhileNull(
            () => {
                last = read();
                return last is not null && condition(last) ? last : null;
            },
            RenderTimeout,
            PollInterval,
            ignoreException: true
        ).Result;
        return matched ?? throw new AssertionException(
            $"等待 {RenderTimeout.TotalSeconds:0} 秒後仍未{description}。最後畫面：{(last is null ? "找不到內容。" : describe(last))}"
        );
    }

    private void OpenPage(string linkName, string pageTitle) {
        DesktopAppSession.Activate(Session.WaitForElement(linkName, ControlType.Hyperlink));
        Session.WaitForPageTitle(pageTitle);
    }

    private AutomationElement WaitForLinkOrButton(string name) {
        // 帶 Href 的 MudButton 會渲染成連結，沒有 Href 時為按鈕，兩者都接受。
        // 按鈕文字經 CSS 轉大寫後才成為 UIA Name，因此不分大小寫比對。
        AutomationElement? element = Retry.WhileNull(
            () => Session.MainWindow
                .FindAllDescendants(cf => cf.ByControlType(ControlType.Hyperlink).Or(cf.ByControlType(ControlType.Button)))
                .FirstOrDefault(candidate => string.Equals(ReadName(candidate), name, StringComparison.OrdinalIgnoreCase)),
            RenderTimeout,
            PollInterval,
            ignoreException: true
        ).Result;
        return element ?? throw new AssertionException($"等待 {RenderTimeout.TotalSeconds:0} 秒後仍找不到連結或按鈕「{name}」。");
    }

    // 進頁時先短暫顯示「未知」與「尚未查詢額度。」，原因文字出現才算查詢完成。
    private PageContent WaitForNotInstalledPage() {
        return WaitFor(
            ReadPageContent,
            page => page.Names.Contains(NotInstalledReason) && page.Names.Contains(UnknownStatus),
            page => string.Join(" | ", page.Names),
            "顯示未安裝的 Antigravity 頁面"
        );
    }

    private AgyCard WaitForNotInstalledCard() {
        return WaitFor(
            ReadAgyCard,
            card => !card.IsLoading && card.Status != DashboardRefreshingStatus && card.Texts.Contains(NotInstalledReason),
            card => string.Join(" | ", card.Texts),
            "顯示未安裝的 Antigravity 卡片"
        );
    }

    private PageContent? ReadPageContent() {
        AutomationElement? document = Session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document));
        if (document is null) {
            return null;
        }

        AutomationElement[] elements = document.FindAllDescendants();
        // 導覽連結與按鈕連結的文字不屬於頁面內容。
        List<string> names = elements
            .Where(element => !IsControlType(element, ControlType.Hyperlink))
            .Select(ReadName)
            .Where(name => name.Length > 0)
            .ToList();
        return new PageContent(names, elements.Count(element => IsControlType(element, ControlType.ProgressBar)));
    }

    private AgyCard? ReadAgyCard() {
        AutomationElement? document = Session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document));
        if (document is null) {
            return null;
        }

        // Dashboard 的卡片容器沒有 UIA 節點，卡片內容與其他卡片同為兄弟節點。
        // 以卡片標題文字「Antigravity」為起點，到前往 Antigravity 頁面的連結為止視為此卡片。
        AutomationElement[] elements = document.FindAllDescendants();
        int start = Array.FindIndex(elements, element => IsControlType(element, ControlType.Text) && ReadName(element) == AgyLinkName);
        if (start < 0) {
            return null;
        }

        int end = Array.FindIndex(
            elements,
            start,
            element => IsControlType(element, ControlType.Hyperlink)
                && string.Equals(ReadName(element), DashboardAgyButtonName, StringComparison.OrdinalIgnoreCase)
        );
        if (end < 0) {
            return null;
        }

        bool isLoading = elements.Any(element => IsControlType(element, ControlType.Text)
            && ReadName(element).StartsWith(DashboardLoadingTextPrefix, StringComparison.Ordinal));
        AutomationElement[] cardElements = elements[(start + 1)..end];
        List<string> texts = cardElements
            .Where(element => IsControlType(element, ControlType.Text))
            .Select(ReadName)
            .Where(name => name.Length > 0)
            .ToList();
        return new AgyCard(
            texts.FirstOrDefault(),
            texts,
            cardElements.Count(element => IsControlType(element, ControlType.ProgressBar)),
            isLoading
        );
    }

    private sealed record PageContent(IReadOnlyList<string> Names, int ProgressBarCount);

    private sealed record AgyCard(string? Status, IReadOnlyList<string> Texts, int ProgressBarCount, bool IsLoading);
}
