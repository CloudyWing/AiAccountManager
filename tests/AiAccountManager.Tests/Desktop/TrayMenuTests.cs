using System.Reflection;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.DesktopKit.Wpf;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 驗證系統匣選單的項目、導覽目的地與重新整理項目的停用狀態。
/// </summary>
[TestFixture]
public sealed class TrayMenuTests {
    private QuotaRefreshFixture fixture = null!;
    private FakeMainWindowPresenter presenter = null!;
    private TrayIconOptions options = null!;

    [SetUp]
    public void SetUp() {
        fixture = new QuotaRefreshFixture();
        presenter = new FakeMainWindowPresenter();
        options = new TrayIconOptions { ToolTip = "test" };
        new TrayMenu(presenter, fixture.Service).Configure(options);
    }

    [TearDown]
    public void TearDown() {
        fixture.Dispose();
    }

    [Test]
    public void Configure_AddsEntriesInOrderWithoutAccountSwitching() {
        string[] entries = [.. options.MenuItems.Select(entry => entry is TrayMenuItem item ? item.Text : "-")];

        using (Assert.EnterMultipleScope()) {
            Assert.That(entries, Is.EqualTo(new[] {
                "-", "Claude 帳號", "Codex 帳號", "Antigravity", "設定", "-", "重新整理額度", "-"
            }));
            // 帳號切換不提供，連子選單也沒有。
            Assert.That(options.MenuItems.OfType<TrayMenuItem>().SelectMany(item => item.Items), Is.Empty);
        }
    }

    [TestCase("Claude 帳號", "/claude")]
    [TestCase("Codex 帳號", "/codex")]
    [TestCase("Antigravity", "/agy")]
    [TestCase("設定", "/settings")]
    public void PageItem_Clicked_OpensRoute(string text, string route) {
        Click(text);

        Assert.That(presenter.OpenedRoutes, Is.EqualTo(new[] { route }));
    }

    [Test]
    public async Task RefreshItem_Clicked_IsDisabledUntilFinishedAndKeepsWindowHiddenAsync() {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.AgyClient.Handler = async token => {
            await release.Task.WaitAsync(token);
            return new AgyUsageResult(AgyUsageOutcome.Success, "");
        };
        TrayMenuItem refresh = Find("重新整理額度");
        options.MenuOpening!();
        (string, bool) before = (refresh.Text, refresh.IsEnabled);

        Click("重新整理額度");
        options.MenuOpening();
        (string, bool) during = (refresh.Text, refresh.IsEnabled);
        release.SetResult();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);
        options.MenuOpening();
        (string, bool) after = (refresh.Text, refresh.IsEnabled);

        using (Assert.EnterMultipleScope()) {
            Assert.That(before, Is.EqualTo(("重新整理額度", true)));
            Assert.That(during, Is.EqualTo(("正在重新整理額度…", false)));
            Assert.That(after, Is.EqualTo(("重新整理額度", true)));
            Assert.That(presenter.OpenedRoutes, Is.Empty);
        }
    }

    private void Click(string text) {
        // 套件只在原生選單選取項目時觸發，沒有公開的觸發方法。
        typeof(TrayMenuItem).GetMethod("RaiseClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Find(text), null);
    }

    private TrayMenuItem Find(string text) => options.MenuItems.OfType<TrayMenuItem>().Single(item => item.Text == text);
}
