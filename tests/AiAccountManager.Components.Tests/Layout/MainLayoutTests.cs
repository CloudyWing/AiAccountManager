using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Desktop.Components.Layout;
using CloudyWing.DesktopKit.MudBlazor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Layout;

[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class MainLayoutTests : ComponentTestBase {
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

    protected override void ConfigureContext(BunitContext context) {
        context.Services.AddDesktopKitMudBlazor();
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
