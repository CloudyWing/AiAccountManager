using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Components.Tests.Shared;
using CloudyWing.AiAccountManager.Tests.Updates;
using CloudyWing.AiAccountManager.Desktop.Components.Layout;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Layout;

[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class MainLayoutTests : ComponentTestBase {
    private FakeUpdateEngine engine = null!;

    private static readonly (string? Href, string Text)[] ExpectedLinks = [
        ("/", "儀表板"),
        ("/claude", "Claude"),
        ("/codex", "Codex"),
        ("/agy", "Antigravity"),
        ("/settings", "設定"),
        ("/about", "關於")
    ];

    [Test]
    public void Render_ListsEveryPageInOrder() {
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));

        Assert.That(
            cut.FindAll("a.mud-nav-link").Select(link => (link.GetAttribute("href"), link.TextContent.Trim())),
            Is.EqualTo(ExpectedLinks)
        );
    }

    [TestCase("/", "儀表板")]
    [TestCase("/claude", "Claude")]
    [TestCase("/codex", "Codex")]
    [TestCase("/agy", "Antigravity")]
    [TestCase("/settings", "設定")]
    [TestCase("/about", "關於")]
    public void Navigate_MarksOnlyCurrentPageActive(string path, string expectedText) {
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));

        Context.Services.GetRequiredService<NavigationManager>().NavigateTo(path);

        cut.WaitForAssertion(() => {
            IElement[] active = cut.FindAll("a.mud-nav-link.active").ToArray();
            Assert.That(active.Select(link => link.TextContent.Trim()), Is.EqualTo(new[] { expectedText }));
        });
    }

    [Test]
    public void Render_ShowsTitleAndThemeMenuWithoutBusyIndicator() {
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));

        Assert.Multiple(() => {
            Assert.That(cut.Find(".app-title").TextContent.Trim(), Is.EqualTo("AI 帳號管理工具"));
            Assert.That(cut.FindByLabel("主題：跟隨系統"), Is.Not.Null);
            Assert.That(cut.FindAll(".dk-busy-indicator"), Is.Empty);
        });
    }

    [Test]
    public void Version_ShowsAssemblyVersionAndNavigatesToAbout() {
        string expected = ApplicationVersion.FromAssembly(typeof(AiAccountManager.Desktop.App).Assembly);
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));
        NavigationManager navigation = Context.Services.GetRequiredService<NavigationManager>();
        IElement version = cut.Find(".dk-drawer-version");
        string text = version.TextContent;

        version.Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(expected, Is.Not.Empty);
            Assert.That(text, Does.Contain(expected));
            Assert.That(navigation.ToBaseRelativePath(navigation.Uri), Is.EqualTo("about"));
        }
    }

    [Test]
    public void Router_PageThrows_ReplacesOnlyContentAndRecoversOnNavigation() {
        IRenderedComponent<AppShell> cut = Context.Render<AppShell>(parameters => parameters
            .Add(shell => shell.AppAssembly, typeof(MainLayoutTests).Assembly)
            .Add(shell => shell.DefaultLayout, typeof(MainLayout)));

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".mud-alert"), Has.Count.EqualTo(1)));
        Assert.Multiple(() => {
            Assert.That(cut.Markup, Does.Not.Contain(ThrowingPage.Message));
            Assert.That(cut.Find(".app-title").TextContent.Trim(), Is.EqualTo("AI 帳號管理工具"));
            Assert.That(cut.FindAll("a.mud-nav-link"), Has.Count.EqualTo(ExpectedLinks.Length));
        });

        Context.Services.GetRequiredService<NavigationManager>().NavigateTo("/layout-test-other");

        cut.WaitForAssertion(() => {
            Assert.That(cut.FindAll(".mud-alert"), Is.Empty);
            Assert.That(cut.Markup, Does.Contain(OtherPage.Text));
        });
    }

    [Test]
    public async Task UpdateIndicator_AvailableThenReady_ShowsAndNavigatesToSettings() {
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));
        IUpdateService updates = Context.Services.GetRequiredService<IUpdateService>();
        NavigationManager navigation = Context.Services.GetRequiredService<NavigationManager>();
        int beforeCheck = cut.FindAll(".dk-update-indicator").Count;

        await updates.CheckAsync();
        await RenderWait.UntilAsync(() => cut.FindAll(".dk-update-indicator").Count == 1, "可下載時顯示提示");
        UpdateState ready = await updates.DownloadAsync();
        await RenderWait.UntilAsync(() => cut.FindAll(".dk-update-indicator").Count == 1, "可套用時顯示提示");
        cut.Find(".dk-update-indicator").Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(beforeCheck, Is.Zero);
            Assert.That(ready.Phase, Is.EqualTo(UpdatePhase.Ready));
            Assert.That(navigation.ToBaseRelativePath(navigation.Uri), Is.EqualTo("settings"));
        }
    }

    [Test]
    public async Task UpdateIndicator_UpToDate_IsHidden() {
        IRenderedComponent<MainLayout> cut = RenderLayout(Content("頁面內容"));
        engine.AvailableVersion = null;

        await Context.Services.GetRequiredService<IUpdateService>().CheckAsync();

        Assert.That(cut.FindAll(".dk-update-indicator"), Is.Empty);
    }

    protected override void ConfigureContext(BunitContext context) {
        context.Services.AddDesktopKitMudBlazor();
        engine = context.Services.AddTestUpdates();
    }

    private static RenderFragment Content(string text) => builder => builder.AddContent(0, text);

    private IRenderedComponent<MainLayout> RenderLayout(RenderFragment body) {
        Context.Render<MudPopoverProvider>();
        return Context.Render<MainLayout>(parameters => parameters.Add(layout => layout.Body, body));
    }

    // Router 只掃描公開型別，測試頁面必須是 public。
    [Route("/")]
    public sealed class ThrowingPage : ComponentBase {
        public const string Message = "synthetic-page-failure";

        protected override void OnInitialized() => throw new InvalidOperationException(Message);
    }

    [Route("/layout-test-other")]
    public sealed class OtherPage : ComponentBase {
        public const string Text = "另一頁內容";

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Text);
    }
}
