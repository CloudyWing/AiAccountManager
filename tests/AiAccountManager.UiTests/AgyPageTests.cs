using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 啟動一次桌面程式，驗證 Antigravity 頁面與儀表板的 Antigravity 卡片。
/// </summary>
/// <remarks>
/// 頁面內容取決於測試機本機的 agy CLI，測試無法控制其安裝與登入狀態，
/// 因此待查詢完成後依頁面實際呈現的狀態分支斷言：顯示額度時驗證組別結構、
/// 每個視窗的剩餘百分比與其提示文字（額度充足或重設時間）的配對；
/// 狀態為「資料有效」時，另以本機 <c>agy usage --json</c> 的輸出逐組逐視窗比對提示文字
/// （百分比在兩次呼叫之間會浮動，不比對）；
/// 第一次比對不一致時，先刷新額度並重新查詢 agy 再比對一次（額度可能在兩次查詢之間變動），第二次仍不一致才失敗；
/// 顯示「未知」時驗證原因文字，且畫面沒有任何百分比文字與額度條。
/// 組別名稱與組數取自頁面實際結構，不假設固定的 agy 回應內容。
/// 查詢完成的等待上限為 agy 單次查詢逾時（20 秒）加上進頁刷新與畫面更新的餘裕。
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
    private const string DashboardFreshStatus = "資料有效";
    private const string DashboardUnknownStatus = "額度未知";
    private const string DashboardResetTextPrefix = "重設時間：";
    private const string RefreshButtonName = "刷新額度";
    private const string RefreshingStatus = "更新中";
    private const string FreshStatus = "資料有效";
    private const string StaleStatus = "資料已過期";
    private const string IncompleteStatus = "資料不完整";
    private const string FailedStatus = "查詢失敗";
    private const string UnknownStatus = "未知";
    private const string EmptyStateText = "尚未取得額度。";
    private const string FullQuotaText = "額度充足";
    private const string ResetTextPrefix = "重設：";
    private const string UnknownResetText = "未知";
    private const string FiveHourLabel = "5 小時";
    private const string WeeklyLabel = "每週";
    private const string ResetTimePattern = "^[0-9]{4}/[0-9]{2}/[0-9]{2} [0-9]{2}:[0-9]{2}$";
    private const string DashboardResetTimePattern = @"^[0-9]{4}\D[0-9]{2}\D[0-9]{2} [0-9]{2}:[0-9]{2}$";
    private const int MinGroupCount = 1;
    private const int MaxGroupCount = 8;

    // 頁面額度視窗的容器名稱為「5 小時，87% 剩餘，充足」。
    private static readonly Regex PageWindowNamePattern = new(
        @"^(?<label>.+)，(?<percent>[0-9]+(?:[.,][0-9]+)?)% 剩餘，.+$",
        RegexOptions.CultureInvariant
    );

    // 儀表板額度視窗的容器名稱為「5 小時，範圍：Gemini Models」，其進度環名稱結尾為「87% 剩餘」。
    private static readonly Regex DashboardWindowNamePattern = new("^(?<label>5 小時|每週)，範圍：.+$", RegexOptions.CultureInvariant);
    private static readonly Regex DashboardPercentPattern = new("(?<percent>[0-9]+(?:[.,][0-9]+)?)% 剩餘$", RegexOptions.CultureInvariant);

    // 任何以數字加百分號呈現的額度文字。
    private static readonly Regex PercentTextPattern = new(@"[0-9]+\s*%", RegexOptions.CultureInvariant);

    private static readonly string[] StatusLabels = [FreshStatus, RefreshingStatus, StaleStatus, IncompleteStatus, FailedStatus, UnknownStatus];

    // 頁面的 StatusText 在查詢完成後只會是這些終態；「更新中」不是終態。
    private static readonly string[] SettledStatuses = [FreshStatus, StaleStatus, IncompleteStatus, FailedStatus, UnknownStatus];

    // 與 AgyQuotaService 的失敗、逾時、格式無法辨識與找不到 agy 訊息一致；有保留快照時訊息會再接上「顯示的是上次成功的結果。」。
    private static readonly string[] UnknownReasons = [
        "找不到 agy CLI，請先安裝並登入後再刷新。",
        "目前無法查詢額度，請確認 agy 已登入後再刷新。",
        "額度查詢逾時，請稍後再試。",
        "額度資料格式無法辨識，請稍後再試。"
    ];

    private static readonly TimeSpan QueryCompletionTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RefreshStartTimeout = TimeSpan.FromSeconds(5);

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
    public void AgyPage_AfterQuery_ShowsRefreshButtonAndStatusLabel() {
        OpenPage(AgyLinkName, AgyPageTitle);

        PageState state = WaitForState(IsQuerySettled, QueryCompletionTimeout, "完成額度查詢");
        AutomationElement refreshButton = Session.WaitForElement(RefreshButtonName, ControlType.Button);

        using (Assert.EnterMultipleScope()) {
            Assert.That(refreshButton.IsEnabled, Is.True, "查詢完成後刷新按鈕應可使用。");
            Assert.That(state.Status, Is.AnyOf(SettledStatuses), "查詢完成後狀態標籤應為終態之一，而非「更新中」。");
        }
    }

    [Test]
    public void AgyPage_AfterQuery_ShowsQuotaOrUnknownReasonByActualState() {
        OpenPage(AgyLinkName, AgyPageTitle);

        PageState state = WaitForState(IsQuerySettled, QueryCompletionTimeout, "完成額度查詢");
        TestContext.Out.WriteLine($"Antigravity 頁面狀態：{state.Status}");

        if (state.Status == UnknownStatus) {
            AssertUnknownState(state);
        } else {
            AssertQuotaState(state);
            TestContext.Out.WriteLine(
                $"Antigravity 頁面額度：{state.Windows.Select(window => window.SectionName).Distinct().Count()} 組、{state.Windows.Count} 個視窗。"
            );

            if (state.Status == FreshStatus) {
                AssertPageMatchesAgy(state);
            } else {
                // 資料已過期、不完整或查詢失敗時頁面顯示的是先前保存的結果，不一定與 agy 目前的輸出相同。
                TestContext.Out.WriteLine($"狀態為「{state.Status}」，頁面顯示先前保存的額度，略過與 agy 目前輸出的重設時間比對。");
            }
        }
    }

    [Test]
    public void Dashboard_ShowsAgyCardContentAndButtonOpensAgyPage() {
        OpenPage(DashboardName, DashboardName);

        DashboardAgyCard card = WaitForDashboardAgyCard();
        TestContext.Out.WriteLine($"Antigravity 儀表板卡片狀態：{card.Status}，視窗數 {card.Windows.Count}");
        AssertDashboardAgyCard(card);

        // agy 無法取得時不讓導覽驗證跟著中斷，比對結果延到導覽驗證之後才標示為無結論。
        string? referenceFailure = null;
        if (card.Windows.Count > 0 && card.Status == DashboardFreshStatus) {
            referenceFailure = AssertDashboardMatchesAgy(card);
        } else {
            TestContext.Out.WriteLine($"卡片狀態為「{card.Status}」或沒有額度視窗，略過與 agy 目前輸出的重設時間比對。");
        }

        AutomationElement button = WaitForLinkOrButton(DashboardAgyButtonName);

        DesktopAppSession.Activate(button);

        Session.WaitForPageTitle(AgyPageTitle);

        if (referenceFailure is not null) {
            Assert.Inconclusive($"無法取得 agy 目前輸出，未比對儀表板重設時間：{referenceFailure}");
        }
    }

    private static void AssertQuotaState(PageState state) {
        IReadOnlyList<IGrouping<string, QuotaWindow>> sections = state.Windows
            .GroupBy(window => window.SectionKey)
            .ToList();

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.Names, Does.Not.Contain(EmptyStateText), "有額度時不應顯示空狀態。");
            Assert.That(
                sections.Count,
                Is.InRange(MinGroupCount, MaxGroupCount),
                $"額度組別數應為 {MinGroupCount} 到 {MaxGroupCount} 組。{Describe(state)}"
            );
            Assert.That(
                state.Windows,
                Has.Count.EqualTo(sections.Count * 2),
                "視窗總數應等於組數乘以 2（每組各有 5 小時與每週視窗）。"
            );

            foreach (IGrouping<string, QuotaWindow> section in sections) {
                string sectionName = section.First().SectionName;
                Assert.That(sectionName, Is.Not.Empty, "額度組別應有名稱。");
                Assert.That(
                    section.Select(window => window.Label).Order().ToArray(),
                    Is.EqualTo(new[] { FiveHourLabel, WeeklyLabel }.Order().ToArray()),
                    $"額度組別「{sectionName}」應恰有 5 小時與每週各一個視窗。"
                );
            }

            foreach (QuotaWindow window in state.Windows) {
                AssertPageWindow(window);
            }
        }
    }

    // 頁面顯示的是先前保存的結果，與測試當下另行查詢的 agy 輸出之間，額度可能已變動。
    // 第一次不一致時刷新額度並重新查詢 agy 再比對一次，只重試一次；第二次仍不一致即失敗，不放行。
    private void AssertPageMatchesAgy(PageState state) {
        if (!TryComparePageWithAgy(state, out List<string> firstMismatches, out string failure)) {
            Assert.Inconclusive($"無法取得 agy 目前輸出，未比對頁面重設時間：{failure}");
        }

        if (firstMismatches.Count == 0) {
            return;
        }

        TestContext.Out.WriteLine("頁面與 agy 輸出第一次比對不一致，刷新額度後重新比對一次。");
        PageState refreshed = RefreshAgyPageAndWait();
        if (!TryComparePageWithAgy(refreshed, out List<string> secondMismatches, out failure)) {
            Assert.Inconclusive($"無法取得 agy 目前輸出，未比對頁面重設時間：{failure}");
        }

        Assert.That(
            secondMismatches,
            Is.Empty,
            DescribeRetryFailure("頁面", firstMismatches, $"刷新後（頁面狀態「{refreshed.Status ?? "(無)"}」）", secondMismatches)
        );
    }

    private string? AssertDashboardMatchesAgy(DashboardAgyCard card) {
        if (!TryCompareDashboardWithAgy(card, out List<string> firstMismatches, out string failure)) {
            return failure;
        }

        if (firstMismatches.Count == 0) {
            return null;
        }

        // 儀表板沒有刷新入口，經 Antigravity 頁面刷新後回到儀表板重新讀取卡片。
        TestContext.Out.WriteLine("儀表板與 agy 輸出第一次比對不一致，經 Antigravity 頁面刷新額度後重新比對一次。");
        OpenPage(AgyLinkName, AgyPageTitle);
        RefreshAgyPageAndWait();
        OpenPage(DashboardName, DashboardName);
        DashboardAgyCard refreshed = WaitForDashboardAgyCard();
        if (!TryCompareDashboardWithAgy(refreshed, out List<string> secondMismatches, out failure)) {
            return failure;
        }

        Assert.That(
            secondMismatches,
            Is.Empty,
            DescribeRetryFailure("儀表板", firstMismatches, $"刷新後（卡片狀態「{refreshed.Status ?? "(無)"}」）", secondMismatches)
        );
        return null;
    }

    private static bool TryComparePageWithAgy(PageState state, out List<string> mismatches, out string failure) {
        mismatches = [];
        if (!AgyUsageReference.TryRead(out IReadOnlyList<AgyUsageReference.Group> reference, out failure)) {
            return false;
        }

        mismatches = CompareWithReference(
            state.Windows.Select(window => (window.SectionName, window.Label, Actual: DescribeIndicators(window.Indicators))),
            reference,
            ResetTextPrefix,
            CultureInfo.InvariantCulture,
            "頁面"
        );
        return true;
    }

    private static bool TryCompareDashboardWithAgy(DashboardAgyCard card, out List<string> mismatches, out string failure) {
        mismatches = [];
        if (!AgyUsageReference.TryRead(out IReadOnlyList<AgyUsageReference.Group> reference, out failure)) {
            return false;
        }

        mismatches = CompareWithReference(
            card.Windows.Select(window => (window.Scope, window.Label, Actual: DescribeIndicators(window.Indicators))),
            reference,
            DashboardResetTextPrefix,
            CultureInfo.CurrentCulture,
            "儀表板"
        );
        return true;
    }

    private static string DescribeRetryFailure(string source, List<string> first, string secondLabel, List<string> second) {
        return $"{source}的提示文字在刷新並重新查詢 agy 後仍與其輸出不一致。"
            + Environment.NewLine + "第一次：" + Environment.NewLine + string.Join(Environment.NewLine, first)
            + Environment.NewLine + $"{secondLabel}：" + Environment.NewLine + string.Join(Environment.NewLine, second);
    }

    // 逐組逐視窗比對提示文字：滿額為「額度充足」，有重設時間為本機時間，沒有重設時間為「未知」。
    // 額度在兩次查詢之間變動時兩邊會不一致，失敗訊息同時列出兩邊的值供判讀；呼叫端會刷新後重試一次。
    private static List<string> CompareWithReference(
        IEnumerable<(string GroupName, string Label, string Actual)> actualWindows,
        IReadOnlyList<AgyUsageReference.Group> reference,
        string resetPrefix,
        CultureInfo culture,
        string source
    ) {
        List<string> mismatches = [];
        List<(string GroupName, string Label, string Actual)> actual = actualWindows.ToList();
        foreach ((string groupName, string label, string actualText) in actual) {
            AgyUsageReference.Window? expectedWindow = FindReferenceWindow(reference, groupName, label);
            if (expectedWindow is null) {
                mismatches.Add($"{source}「{groupName}」的「{label}」在 agy 輸出中找不到對應視窗；{source}值：{actualText}");
                continue;
            }

            string expected = ExpectedIndicator(expectedWindow, resetPrefix, culture);
            bool match = string.Equals(actualText, expected, StringComparison.Ordinal);
            TestContext.Out.WriteLine($"比對 {source}「{groupName}」{label}：{source}={actualText}；agy={expected}；{(match ? "一致" : "不一致")}");
            if (!match) {
                mismatches.Add($"{source}「{groupName}」的「{label}」：{source}值={actualText}；agy 值={expected}");
            }
        }

        int expectedCount = reference.Count * 2;
        if (actual.Count != expectedCount) {
            mismatches.Add($"{source}顯示 {actual.Count} 個視窗，agy 輸出有 {reference.Count} 組、{expectedCount} 個視窗。");
        }

        return mismatches;
    }

    private static AgyUsageReference.Window? FindReferenceWindow(IReadOnlyList<AgyUsageReference.Group> reference, string groupName, string label) {
        AgyUsageReference.Group? group = reference.FirstOrDefault(candidate => candidate.Name == groupName);
        return label switch {
            FiveHourLabel => group?.FiveHour,
            WeeklyLabel => group?.Weekly,
            _ => null
        };
    }

    private static string ExpectedIndicator(AgyUsageReference.Window window, string resetPrefix, CultureInfo culture) {
        if (window.IsFull) {
            return FullQuotaText;
        }

        return resetPrefix + (window.ResetsAtUtc is DateTimeOffset resetsAt
            ? resetsAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm", culture)
            : UnknownResetText);
    }

    private static string DescribeIndicators(IReadOnlyList<string> indicators) {
        return indicators.Count == 1 ? indicators[0] : $"(提示數 {indicators.Count}：{string.Join(" | ", indicators)})";
    }

    private static void AssertPageWindow(QuotaWindow window) {
        string description = $"「{window.SectionName}」的「{window.Label}」（剩餘 {window.Percent.ToString(CultureInfo.InvariantCulture)}%）";

        Assert.That(window.HasProgressBar, Is.True, $"{description}應有額度條。");
        Assert.That(window.Percent, Is.InRange(0d, 100d), $"{description}的剩餘百分比應介於 0 到 100。");
        Assert.That(window.Indicators, Has.Count.EqualTo(1), $"{description}應恰有一個「額度充足」或「重設：…」提示，實際為：{string.Join(" | ", window.Indicators)}");
        if (window.Indicators.Count != 1) {
            return;
        }

        string indicator = window.Indicators[0];
        if (window.Percent >= 100d) {
            Assert.That(indicator, Is.EqualTo(FullQuotaText), $"{description}滿額時應只顯示「{FullQuotaText}」。");
            return;
        }

        Assert.That(indicator, Does.StartWith(ResetTextPrefix), $"{description}未滿額時應以「{ResetTextPrefix}」開頭，實際為「{indicator}」。");
        string resetTime = indicator[Math.Min(ResetTextPrefix.Length, indicator.Length)..].Trim();
        if (resetTime == UnknownResetText) {
            return;
        }

        Assert.That(resetTime, Does.Match(ResetTimePattern), $"{description}的重設文字「{indicator}」應為 yyyy/MM/dd HH:mm 格式的實際時間，或為「{UnknownResetText}」。");
        Assert.That(resetTime, Does.Not.StartWith("1970"), $"{description}的重設文字「{indicator}」不應把 1970-01-01 當成真實時間顯示。");
    }

    private static void AssertUnknownState(PageState state) {
        TestContext.Out.WriteLine($"Antigravity 頁面未知分支原因文字：{string.Join(" | ", state.Names.Where(ContainsUnknownReason))}");
        using (Assert.EnterMultipleScope()) {
            Assert.That(state.Names, Does.Contain(EmptyStateText), "狀態為「未知」時應顯示空狀態。");
            Assert.That(state.Names.Any(ContainsUnknownReason), Is.True, "狀態為「未知」時應顯示原因文字。");
            Assert.That(state.PercentTexts, Is.Empty, "狀態為「未知」時文件內不應有任何數字加百分號的文字。");
            Assert.That(state.ProgressBarCount, Is.Zero, "狀態為「未知」時文件內不應有任何額度條（ProgressBar）。");
            Assert.That(state.Windows, Is.Empty, "狀態為「未知」時不應顯示任何額度視窗。");
            Assert.That(
                state.Names.Where(IsWindowIndicator),
                Is.Empty,
                "狀態為「未知」時不應顯示「額度充足」或重設時間。"
            );
        }
    }

    private static void AssertDashboardAgyCard(DashboardAgyCard card) {
        using (Assert.EnterMultipleScope()) {
            if (card.Windows.Count > 0) {
                Assert.That(card.Status, Is.Not.EqualTo(DashboardUnknownStatus), $"卡片顯示額度視窗時狀態不應為「{DashboardUnknownStatus}」。");
                Assert.That(
                    card.Windows.Count(window => window.Percent is not null),
                    Is.GreaterThanOrEqualTo(1),
                    "資料有效時卡片內至少有一個視窗應顯示剩餘百分比。"
                );

                foreach (DashboardWindow window in card.Windows) {
                    AssertDashboardWindow(window);
                }
            } else {
                TestContext.Out.WriteLine($"Antigravity 儀表板卡片未知分支文字：{string.Join(" | ", card.Texts)}");
                Assert.That(card.Status, Is.Not.EqualTo(DashboardFreshStatus), $"狀態為「{DashboardFreshStatus}」時卡片內應列出額度視窗，不能只剩標題與按鈕。");
                Assert.That(
                    card.Texts.Any(text => text.Contains(UnknownStatus, StringComparison.Ordinal)),
                    Is.True,
                    $"卡片沒有額度視窗時應顯示「{UnknownStatus}」字樣。卡片文字：{string.Join(" | ", card.Texts)}"
                );
                Assert.That(
                    card.HasUnknownReason,
                    Is.True,
                    $"卡片顯示未知時應含頁面使用的原因文字之一。卡片文字：{string.Join(" | ", card.Texts)}"
                );
                Assert.That(card.Texts.Where(text => PercentTextPattern.IsMatch(text)), Is.Empty, "卡片顯示未知時不應有任何百分比文字。");
            }
        }
    }

    private static void AssertDashboardWindow(DashboardWindow window) {
        string description = $"儀表板「{window.Scope}」的「{window.Label}」";

        Assert.That(window.Percent, Is.Not.Null, $"{description}應顯示剩餘百分比。");
        if (window.Percent is not double percent) {
            return;
        }

        Assert.That(window.Indicators, Has.Count.EqualTo(1), $"{description}應恰有一個「額度充足」或「重設時間：…」提示，實際為：{string.Join(" | ", window.Indicators)}");
        if (window.Indicators.Count != 1) {
            return;
        }

        string indicator = window.Indicators[0];
        if (percent >= 100d) {
            Assert.That(indicator, Is.EqualTo(FullQuotaText), $"{description}滿額時應只顯示「{FullQuotaText}」。");
            return;
        }

        Assert.That(indicator, Does.StartWith(DashboardResetTextPrefix), $"{description}未滿額時應以「{DashboardResetTextPrefix}」開頭，實際為「{indicator}」。");
        string resetTime = indicator[Math.Min(DashboardResetTextPrefix.Length, indicator.Length)..].Trim();
        if (resetTime == UnknownResetText) {
            return;
        }

        Assert.That(resetTime, Does.Match(DashboardResetTimePattern), $"{description}的重設文字「{indicator}」應為實際時間或「{UnknownResetText}」。");
        Assert.That(resetTime, Does.Not.StartWith("1970"), $"{description}的重設文字「{indicator}」不應把 1970-01-01 當成真實時間顯示。");
    }

    private static bool IsQuerySettled(PageState state) {
        // 進頁時先短暫顯示「未知」與「尚未查詢額度。」，查詢完成後才是終態。
        // 有額度可顯示的終態（資料有效、已過期、不完整）直接視為完成；
        // 「未知」與「查詢失敗」的原因由訊息表達，原因文字出現才算查詢完成。
        return state.Status switch {
            FreshStatus or StaleStatus or IncompleteStatus => true,
            UnknownStatus or FailedStatus => state.Names.Any(ContainsUnknownReason),
            _ => false
        };
    }

    private static bool ContainsUnknownReason(string text) {
        return UnknownReasons.Any(reason => text.Contains(reason, StringComparison.Ordinal));
    }

    private static bool IsWindowIndicator(string name) {
        return name == FullQuotaText || name.StartsWith(ResetTextPrefix, StringComparison.Ordinal);
    }

    private static string ReadName(AutomationElement? element) {
        try {
            return element?.Properties.Name.ValueOrDefault?.Trim() ?? "";
        } catch (COMException) {
            // 元素在列舉期間被 Blazor 重新繪製而失效，視為沒有文字。
            return "";
        }
    }

    private static bool IsControlType(AutomationElement? element, ControlType controlType) {
        try {
            return element is not null && element.ControlType == controlType;
        } catch (COMException) {
            return false;
        }
    }

    private static double ParsePercent(string text) {
        return double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static List<string> ReadTextNames(AutomationElement container) {
        // 同一段文字可能同時以段落與其內部文字節點暴露，只取最外層的文字節點，避免重複計算。
        return container
            .FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Where(element => !IsControlType(element.Parent, ControlType.Text))
            .Select(ReadName)
            .Where(name => name.Length > 0)
            .ToList();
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
            QueryCompletionTimeout,
            PollInterval,
            ignoreException: true
        ).Result;
        return element ?? throw new AssertionException($"等待 {QueryCompletionTimeout.TotalSeconds:0} 秒後仍找不到連結或按鈕「{name}」。");
    }

    private PageState WaitForState(Func<PageState, bool> condition, TimeSpan timeout, string description) {
        PageState? last = null;
        PageState? matched = Retry.WhileNull(
            () => {
                last = ReadPageState();
                return last is not null && condition(last) ? last : null;
            },
            timeout,
            PollInterval,
            ignoreException: true
        ).Result;
        return matched ?? throw new AssertionException(
            $"等待 {timeout.TotalSeconds:0} 秒後仍未{description}。最後狀態：{Describe(last)}"
        );
    }

    // 在 Antigravity 頁面觸發手動刷新，等查詢重新完成後回傳終態。
    // 先等狀態進入「更新中」，避免把刷新前的舊結果當成刷新後的結果；刷新快到沒看到「更新中」時直接等終態。
    private PageState RefreshAgyPageAndWait() {
        WaitForState(IsQuerySettled, QueryCompletionTimeout, "完成額度查詢");
        AutomationElement button = Session.WaitForElement(RefreshButtonName, ControlType.Button);
        Retry.WhileFalse(() => button.IsEnabled, RefreshStartTimeout, PollInterval, ignoreException: true);
        DesktopAppSession.Activate(button);
        Retry.WhileFalse(() => ReadPageState()?.Status == RefreshingStatus, RefreshStartTimeout, PollInterval, ignoreException: true);
        return WaitForState(IsQuerySettled, QueryCompletionTimeout, "完成額度重新查詢");
    }

    private DashboardAgyCard WaitForDashboardAgyCard() {
        DashboardAgyCard? last = null;
        DashboardAgyCard? matched = Retry.WhileNull(
            () => {
                last = ReadDashboardAgyCard();
                return last is { IsSettled: true } ? last : null;
            },
            QueryCompletionTimeout,
            PollInterval,
            ignoreException: true
        ).Result;
        return matched ?? throw new AssertionException(
            $"等待 {QueryCompletionTimeout.TotalSeconds:0} 秒後儀表板的 Antigravity 卡片仍未完成載入。最後狀態：{(last is null ? "找不到卡片。" : $"狀態「{last.Status}」，卡片文字：{string.Join(" | ", last.Texts)}")}"
        );
    }

    private PageState? ReadPageState() {
        AutomationElement? document = Session.MainWindow.FindFirstDescendant(cf => cf.ByControlType(ControlType.Document));
        if (document is null) {
            return null;
        }

        List<string> names = [];
        List<string> percentTexts = [];
        int progressBarCount = 0;
        List<QuotaWindow> windows = [];
        foreach (AutomationElement element in document.FindAllDescendants()) {
            ControlType controlType = element.ControlType;
            string name = ReadName(element);

            if (name.Length > 0 && PercentTextPattern.IsMatch(name)) {
                percentTexts.Add(name);
            }

            if (controlType == ControlType.ProgressBar) {
                progressBarCount++;
            }

            // 導覽連結與按鈕連結的文字不屬於頁面內容，排除後才不會與頁面標題文字混淆。
            if (controlType == ControlType.Hyperlink) {
                continue;
            }

            if (name.Length == 0) {
                continue;
            }

            names.Add(name);

            if (controlType == ControlType.Group && ReadPageWindow(element, name) is QuotaWindow window) {
                windows.Add(window);
            }
        }

        string? status = names.FirstOrDefault(name => StatusLabels.Contains(name));
        return new PageState(status, names, percentTexts, progressBarCount, windows);
    }

    private static QuotaWindow? ReadPageWindow(AutomationElement group, string name) {
        Match match = PageWindowNamePattern.Match(name);
        if (!match.Success) {
            return null;
        }

        // 額度視窗的容器以所屬組別區塊為父節點，組別區塊的名稱即組別名稱。
        AutomationElement? section = group.Parent;
        string sectionKey = string.Join(".", section?.Properties.RuntimeId.ValueOrDefault ?? []);
        List<string> indicators = [];
        List<string> texts = ReadTextNames(group);
        for (int index = 0; index < texts.Count; index++) {
            string text = texts[index];
            if (text == FullQuotaText) {
                indicators.Add(text);
            } else if (text.StartsWith(ResetTextPrefix, StringComparison.Ordinal)) {
                // 重設時間在 UIA 樹中拆成「重設：」與時間兩個相鄰文字節點，依順序把時間接回。
                indicators.Add(text.Length == ResetTextPrefix.Length && index + 1 < texts.Count
                    ? text + texts[index + 1]
                    : text);
            }
        }

        return new QuotaWindow(
            ReadName(section),
            sectionKey,
            match.Groups["label"].Value,
            ParsePercent(match.Groups["percent"].Value),
            group.FindFirstDescendant(cf => cf.ByControlType(ControlType.ProgressBar)) is not null,
            indicators
        );
    }

    private DashboardAgyCard? ReadDashboardAgyCard() {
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

        List<string> texts = [];
        List<DashboardWindow> windows = [];
        for (int index = start; index < end; index++) {
            AutomationElement element = elements[index];
            string name = ReadName(element);
            if (IsControlType(element, ControlType.Text) && name.Length > 0 && index > start) {
                texts.Add(name);
            } else if (IsControlType(element, ControlType.Group) && DashboardWindowNamePattern.Match(name) is { Success: true } match) {
                windows.Add(ReadDashboardWindow(element, match.Groups["label"].Value, name));
            }
        }

        return new DashboardAgyCard(texts.FirstOrDefault(), texts, windows, isLoading);
    }

    private static DashboardWindow ReadDashboardWindow(AutomationElement group, string label, string groupName) {
        string scope = groupName[(label.Length + "，範圍：".Length)..];
        AutomationElement? progress = group.FindFirstDescendant(cf => cf.ByControlType(ControlType.ProgressBar));
        Match percentMatch = DashboardPercentPattern.Match(ReadName(progress));
        double? percent = percentMatch.Success ? ParsePercent(percentMatch.Groups["percent"].Value) : null;
        List<string> indicators = ReadTextNames(group)
            .Where(text => text == FullQuotaText || text.StartsWith(DashboardResetTextPrefix, StringComparison.Ordinal))
            .ToList();
        return new DashboardWindow(label, scope, percent, indicators);
    }

    private static string Describe(PageState? state) {
        return state is null
            ? "找不到文件元素。"
            : $"狀態「{state.Status ?? "(無)"}」，頁面文字：{string.Join(" | ", state.Names.Take(40))}";
    }

    private sealed record PageState(
        string? Status,
        IReadOnlyList<string> Names,
        IReadOnlyList<string> PercentTexts,
        int ProgressBarCount,
        IReadOnlyList<QuotaWindow> Windows
    );

    private sealed record QuotaWindow(
        string SectionName,
        string SectionKey,
        string Label,
        double Percent,
        bool HasProgressBar,
        IReadOnlyList<string> Indicators
    );

    private sealed record DashboardWindow(string Label, string Scope, double? Percent, IReadOnlyList<string> Indicators);

    private sealed record DashboardAgyCard(
        string? Status,
        IReadOnlyList<string> Texts,
        IReadOnlyList<DashboardWindow> Windows,
        bool IsLoading
    ) {
        // 其他卡片仍在載入時卡片本身可能已有內容，但整體載入完成且不在「額度更新中」才視為可斷言的穩定畫面。
        // 沒有額度視窗而顯示「額度未知」時，原因文字出現才算完成，避免讀到進頁尚未查詢的過渡畫面。
        public bool IsSettled => !IsLoading
            && Status != DashboardRefreshingStatus
            && (Windows.Count > 0 || Status != DashboardUnknownStatus || HasUnknownReason);

        public bool HasUnknownReason => Texts.Any(ContainsUnknownReason);
    }
}
