using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.AiAccountManager.Components.Tests.Shared;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.AiAccountManager.Desktop.Components.Settings;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Tests.Updates;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates;
using CloudyWing.DesktopKit.Updates.MudBlazor;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Pages;

/// <summary>
/// 以 App 實際的服務註冊呈現設定頁的更新區；引擎、時間、套件身分與啟動項目改用測試替身。
/// </summary>
[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class SettingsPageUpdateTests : ComponentTestBase {
    private const string FeedA = "https://updates.example.test/a";
    private const string FeedB = "https://updates.example.test/b";
    private const string ApplyText = "套用並重新啟動";
    private const string FeedToggleText = "自訂更新來源";
    private const string FeedFieldLabel = "更新來源網址（選填）";
    private const string SaveFeedText = "保存更新來源";

    private readonly List<string> roots = [];
    private FakeUpdateEngine engine = null!;
    private ManualTimeProvider time = null!;
    private string root = "";
    private string? reusedRoot;

    [OneTimeTearDown]
    public void DeleteRoots() {
        foreach (string directory in roots.Where(Directory.Exists)) {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestCase(null, "目前使用預設來源", UpdateFeedResolver.DefaultFeedUrl, false)]
    [TestCase(FeedA, "目前來源（自訂）", FeedA, true)]
    public async Task Render_SavedFeed_ShowsEffectiveSource(string? feed, string label, string url, bool urlShown) {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(feed);

        IRenderedComponent<UpdateFeedSettings> source = cut.FindComponent<UpdateFeedSettings>();
        string collapsed = source.Markup;
        cut.FindButton(FeedToggleText).Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(collapsed, Does.Not.Contain(label));
            Assert.That(source.Markup, Does.Contain(label));
            Assert.That(source.Markup.Contains(url, StringComparison.Ordinal), Is.EqualTo(urlShown));
        }
    }

    [Test]
    public async Task FeedToggle_Initially_IsCollapsedWithoutContent() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);

        IRenderedComponent<UpdateFeedSettings> source = cut.FindComponent<UpdateFeedSettings>();
        IElement toggle = cut.FindButton(FeedToggleText);

        using (Assert.EnterMultipleScope()) {
            Assert.That(toggle.GetAttribute("aria-expanded"), Is.EqualTo("false"));
            Assert.That(source.FindAll($"#{toggle.GetAttribute("aria-controls")}"), Has.Count.EqualTo(1));
            Assert.That(source.FindAll("input"), Is.Empty);
            Assert.That(source.Markup, Does.Not.Contain(SaveFeedText));
        }
    }

    [Test]
    public async Task FeedToggle_ClickedTwice_ExpandsThenCollapses() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);
        IRenderedComponent<UpdateFeedSettings> source = cut.FindComponent<UpdateFeedSettings>();

        string collapsedIcon = cut.FindButton(FeedToggleText).QuerySelector("svg")!.InnerHtml;
        cut.FindButton(FeedToggleText).Click();
        string expandedIcon = cut.FindButton(FeedToggleText).QuerySelector("svg")!.InnerHtml;
        string? expandedState = cut.FindButton(FeedToggleText).GetAttribute("aria-expanded");
        int inputsWhenExpanded = source.FindAll("input").Count;
        cut.FindButton(FeedToggleText).Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(expandedState, Is.EqualTo("true"));
            Assert.That(inputsWhenExpanded, Is.EqualTo(1));
            Assert.That(expandedIcon, Is.Not.EqualTo(collapsedIcon));
            Assert.That(cut.FindButton(FeedToggleText).QuerySelector("svg")!.InnerHtml, Is.EqualTo(collapsedIcon));
            Assert.That(cut.FindButton(FeedToggleText).GetAttribute("aria-expanded"), Is.EqualTo("false"));
            Assert.That(source.FindAll("input"), Is.Empty);
            Assert.That(source.Markup, Does.Not.Contain(SaveFeedText));
        }
    }

    [Test]
    public async Task FeedToggle_Reopened_KeepsUnsavedInput() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(FeedA);
        cut.FindButton(FeedToggleText).Click();

        cut.FindByLabel(FeedFieldLabel).Input(FeedB);
        cut.FindButton(FeedToggleText).Click();
        cut.FindButton(FeedToggleText).Click();

        Assert.That(cut.FindByLabel(FeedFieldLabel).GetAttribute("value"), Is.EqualTo(FeedB));
    }

    [Test]
    public async Task CustomSource_InvalidUrl_ShowsErrorAndKeepsSettingsFile() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);
        string settingsPath = Path.Combine(root, "settings.json");
        string before = await File.ReadAllTextAsync(settingsPath);

        cut.FindButton(FeedToggleText).Click();
        cut.FindByLabel(FeedFieldLabel).Input("http://example.com");
        cut.FindButton(SaveFeedText).Click();

        await RenderWait.UntilAsync(
            () => cut.FindComponent<UpdateFeedSettings>().Markup.Contains("HTTPS 網址", StringComparison.Ordinal),
            "顯示網址格式錯誤"
        );
        Assert.That(await File.ReadAllTextAsync(settingsPath), Is.EqualTo(before));
    }

    [Test]
    public async Task Render_UpdateSection_HasNoDownloadModeOption() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);

        string markup = cut.FindComponent<UpdateSettingsPanel>().Markup;

        using (Assert.EnterMultipleScope()) {
            Assert.That(markup, Does.Contain("自動檢查更新"));
            Assert.That(markup, Does.Not.Contain("更新模式"));
            Assert.That(markup, Does.Not.Contain("自動背景下載"));
        }
    }

    [Test]
    public async Task Available_ReleaseNotes_AreShownAsTextWithoutDownloading() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);
        engine.ReleaseNotes = "修正項目 <script>alert(1)</script>";

        await Updates.CheckAsync();

        await RenderWait.UntilAsync(() => cut.Markup.Contains("dk-release-notes", StringComparison.Ordinal), "版本說明出現");
        IRenderedComponent<UpdateSettingsPanel> panel = cut.FindComponent<UpdateSettingsPanel>();
        using (Assert.EnterMultipleScope()) {
            Assert.That(panel.Find(".dk-release-notes").TextContent, Does.Contain("<script>alert(1)</script>"));
            Assert.That(panel.FindAll("script"), Is.Empty);
            Assert.That(engine.DownloadCount, Is.Zero);
        }
    }

    [Test]
    public async Task AutoCheck_TurnedOff_PersistsAcrossRecreation() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);

        cut.FindComponent<UpdateSettingsPanel>().Find("input.mud-switch-input").Change(false);

        SettingsService settings = Context.Services.GetRequiredService<SettingsService>();
        await RenderWait.UntilAsync(() => !settings.Settings!.AutoCheckUpdates, "自動檢查已關閉");

        reusedRoot = root;
        await TearDownContextAsync();
        SetUpContext();
        await Context.Services.GetRequiredService<SettingsService>().InitializeAsync(CancellationToken.None);
        Context.Render<MudPopoverProvider>();
        IRenderedComponent<SettingsPage> recreated = Context.Render<SettingsPage>();

        IElement toggle = recreated.FindComponent<UpdateSettingsPanel>().Find("input.mud-switch-input");
        using (Assert.EnterMultipleScope()) {
            Assert.That(toggle.HasAttribute("checked"), Is.False);
            Assert.That(Updates.IsAutoCheckEnabled, Is.False);
        }
    }

    [Test]
    public async Task Reload_AfterLoadFailure_SynchronizesAutoCheck() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null, autoCheck: false, failFirstLoad: true);
        bool before = Updates.IsAutoCheckEnabled;

        cut.FindButton("重新讀取").Click();

        await RenderWait.UntilAsync(() => !Updates.IsAutoCheckEnabled, "自動檢查偏好同步");
        Assert.That(before, Is.True);
    }

    [Test]
    public async Task Ready_SourceChanged_RecheckRemovesOldApplyButton() {
        IRenderedComponent<SettingsPage> cut = await RenderReadyPageAsync();
        engine.AvailableVersion = null;

        await Context.Services.GetRequiredService<SettingsService>().UpdateAsync(
            current => current with { UpdateFeedUrl = FeedB },
            CancellationToken.None
        );
        await Updates.CheckAsync();

        await RenderWait.UntilAsync(() => !cut.Markup.Contains(ApplyText, StringComparison.Ordinal), "舊的套用按鈕消失");
        Assert.That(engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(FeedB));
    }

    [Test]
    public async Task Ready_BusyApply_AppliesOnceAfterOperationCompletes() {
        IRenderedComponent<SettingsPage> cut = await RenderReadyPageAsync();
        IBusyCoordinator coordinator = Context.Services.GetRequiredService<IBusyCoordinator>();
        IOperationLease operation = await coordinator.BeginOperationAsync();
        bool disabledWhileBusy = cut.FindButton(ApplyText).IsDisabled();

        cut.FindButton(ApplyText).Click();
        await RenderWait.UntilAsync(() => Updates.State.Phase == UpdatePhase.Applying, "進入套用中");
        int countWhileBusy = engine.ApplyCount;
        await operation.DisposeAsync();

        await RenderWait.UntilAsync(() => engine.ApplyCount == 1, "作業結束後套用");
        using (Assert.EnterMultipleScope()) {
            Assert.That(disabledWhileBusy, Is.False);
            Assert.That(countWhileBusy, Is.Zero);
        }
    }

    [Test]
    public async Task Ready_BusyApplyTimesOut_ShowsMessage() {
        IRenderedComponent<SettingsPage> cut = await RenderReadyPageAsync();
        IBusyCoordinator coordinator = Context.Services.GetRequiredService<IBusyCoordinator>();
        await using IOperationLease operation = await coordinator.BeginOperationAsync();

        cut.FindButton(ApplyText).Click();
        await RenderWait.UntilAsync(() => time.HasPendingTimer(TimeSpan.FromSeconds(30)), "開始等待作業結束");
        time.Advance(TimeSpan.FromSeconds(30));

        await RenderWait.UntilAsync(
            () => cut.Markup.Contains("目前仍有進行中的作業，請稍後再試。", StringComparison.Ordinal),
            "顯示逾時訊息"
        );
        Assert.That(engine.ApplyCount, Is.Zero);
    }

    [Test]
    public async Task Ready_BusyStopAndResumeAccepting_TogglesApplyButtonImmediately() {
        IRenderedComponent<SettingsPage> cut = await RenderReadyPageAsync();
        BusyCoordinator coordinator = (BusyCoordinator)Context.Services.GetRequiredService<IBusyCoordinator>();
        await using IOperationLease operation = await coordinator.BeginOperationAsync();

        coordinator.StopAccepting();
        await RenderWait.UntilAsync(() => cut.FindButton(ApplyText).IsDisabled(), "停止接受作業後停用");
        coordinator.ResumeAccepting();

        await RenderWait.UntilAsync(() => !cut.FindButton(ApplyText).IsDisabled(), "恢復接受作業後可按");
    }

    [Test]
    public async Task CustomSource_VeryLongUrl_IsSavedUnchanged() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);
        string longUrl = "https://updates.example.test/" + new string('a', 2000);

        cut.FindButton(FeedToggleText).Click();
        cut.FindByLabel(FeedFieldLabel).Input(longUrl);
        cut.FindButton(SaveFeedText).Click();

        SettingsService settings = Context.Services.GetRequiredService<SettingsService>();
        await RenderWait.UntilAsync(() => settings.Settings!.UpdateFeedUrl == longUrl, "長網址已保存");
        Assert.That(cut.FindComponent<UpdateFeedSettings>().Markup, Does.Contain(longUrl));
    }

    [Test]
    public async Task Check_ClickedRepeatedlyWhileChecking_ChecksOnce() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(null);
        engine.CheckGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        cut.FindButton("檢查更新").Click();
        await RenderWait.UntilAsync(() => Updates.State.Phase == UpdatePhase.Checking, "進入檢查中");
        foreach (IElement button in cut.FindComponent<UpdateSettingsPanel>().FindAll("button")) {
            if (!button.IsDisabled()) {
                await button.ClickAsync(new MouseEventArgs());
            }
        }

        engine.CheckGate.SetResult();
        await RenderWait.UntilAsync(() => Updates.State.Phase == UpdatePhase.Available, "檢查完成");
        Assert.That(engine.CheckCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Ready_PageReopened_StillOffersApply() {
        await RenderReadyPageAsync();

        IRenderedComponent<SettingsPage> reopened = Context.Render<SettingsPage>();

        await RenderWait.UntilAsync(() => reopened.Markup.Contains(ApplyText, StringComparison.Ordinal), "套用按鈕保留");
        Assert.That(engine.DownloadCount, Is.EqualTo(1));
    }

    protected override void ConfigureContext(BunitContext context) {
        root = reusedRoot
            ?? Path.Combine(Path.GetTempPath(), "AiAccountManager.UpdatePageTests", Guid.NewGuid().ToString("N"));
        reusedRoot = null;
        roots.Add(root);
        engine = new FakeUpdateEngine();
        time = new ManualTimeProvider();
        context.Services.AddLogging();
        context.Services.AddSingleton(new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root }
        ));
        context.Services.AddSingleton<AtomicFileStore>();
        context.Services.AddAiAccountManagerDesktop(true);
        context.Services.AddSingleton<IUpdateEngine>(engine);
        context.Services.AddSingleton<TimeProvider>(time);
        context.Services.AddSingleton<IPackageIdentity>(NoPackageIdentity.Instance);
        context.Services.AddSingleton<SettingsService.IStartupRegistration, NoStartupRegistration>();
        context.Services.AddSingleton<ISettingsRepository>(provider => new ControlledSettingsRepository(
            ActivatorUtilities.CreateInstance<JsonSettingsRepository>(provider)
        ));
    }

    private IUpdateService Updates => Context.Services.GetRequiredService<IUpdateService>();

    private async Task<IRenderedComponent<SettingsPage>> RenderPageAsync(
        string? feedUrl,
        bool autoCheck = true,
        bool failFirstLoad = false
    ) {
        ControlledSettingsRepository repository =
            (ControlledSettingsRepository)Context.Services.GetRequiredService<ISettingsRepository>();
        ISettingsRepository.Snapshot initial = await repository.LoadAsync(CancellationToken.None);
        await repository.SaveAsync(
            initial.Settings with { UpdateFeedUrl = feedUrl, AutoCheckUpdates = autoCheck },
            initial.Sha256,
            CancellationToken.None
        );
        SettingsService settings = Context.Services.GetRequiredService<SettingsService>();
        repository.FailLoad = failFirstLoad;
        await settings.InitializeAsync(CancellationToken.None);
        repository.FailLoad = false;
        // 實際啟動時由套件宿主在設定載入後建立。
        Context.Services.GetRequiredService<SettingsRecoveryHandler>();
        Context.Render<MudPopoverProvider>();
        RenderSnackbarProvider();
        return Context.Render<SettingsPage>();
    }

    private async Task<IRenderedComponent<SettingsPage>> RenderReadyPageAsync() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(FeedA);
        await Updates.CheckAsync();
        await Updates.DownloadAsync();
        await RenderWait.UntilAsync(() => cut.Markup.Contains(ApplyText, StringComparison.Ordinal), "套用按鈕出現");
        return cut;
    }

    private sealed class NoStartupRegistration : SettingsService.IStartupRegistration {
        public string? Read() => null;

        public void SetEnabled(bool enabled, bool startMinimized) { }

        public void Restore(string? value) { }
    }
}
