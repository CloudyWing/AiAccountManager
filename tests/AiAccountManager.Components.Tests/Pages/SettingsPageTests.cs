using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Components.Tests.Shared;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.AiAccountManager.Desktop.Components.Settings;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates.MudBlazor;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Pages;

[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class SettingsPageTests : ComponentTestBase {
    private static readonly AppSettings Initial = AppSettings.Defaults with {
        QuotaRefreshIntervalMinutes = 5,
        LowQuotaThresholdPercent = 30,
        AutoUseResetCreditsMinutes = 45
    };

    private IRenderedComponent<MudPopoverProvider> popovers = null!;
    private StoringSettingsRepository repository = null!;
    private FakeStartupRegistration startup = null!;

    [TestCase("重置消息", "停用")]
    [TestCase("刷新間隔", "15 分鐘")]
    [TestCase("額度偏低通知", "關閉")]
    [TestCase("通知門檻", "10%")]
    [TestCase("重置券到期前自動使用", "啟用")]
    public async Task Select_PickOption_SavesOnlyThatSetting(string label, string option) {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        cut.OpenSelect(label);
        popovers.PickOption(option);

        AppSettings expected = label switch {
            "重置消息" => Initial with { IsCodexResetNewsEnabled = false },
            "刷新間隔" => Initial with { QuotaRefreshIntervalMinutes = 15 },
            "額度偏低通知" => Initial with { LowQuotaNotificationsEnabled = false },
            "通知門檻" => Initial with { LowQuotaThresholdPercent = 10 },
            _ => Initial with { AutoUseResetCredits = true }
        };
        cut.WaitForAssertion(() => Assert.That(repository.Current, Is.EqualTo(expected)));
    }

    [Test]
    public async Task AutoUseMinutes_Change_SavesOnlyThatSetting() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        cut.FindByLabel("到期前分鐘數").Change("60");

        cut.WaitForAssertion(() => Assert.That(repository.Current, Is.EqualTo(Initial with { AutoUseResetCreditsMinutes = 60 })));
    }

    [Test]
    public async Task CloseBehavior_PickMinimize_SavesOnlyThatSetting() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        cut.FindRadio("縮到系統匣").GetInput().Click();

        cut.WaitForAssertion(() => Assert.That(repository.Current, Is.EqualTo(Initial with { MinimizeToTray = true })));
    }

    [Test]
    public async Task Theme_PickDark_SavesOnlyThatSetting() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        cut.FindToggleItem("深色").Click();

        cut.WaitForAssertion(() => Assert.That(repository.Current, Is.EqualTo(Initial with { ThemeMode = AppThemeMode.Dark })));
    }

    [Test]
    public async Task Startup_Disabled_StartMinimizedIsCheckedAndDisabled() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        IElement checkbox = cut.FindCheckbox("啟動時最小化");

        Assert.Multiple(() => {
            Assert.That(checkbox.GetInput().HasAttribute("checked"), Is.True);
            Assert.That(checkbox.GetInput().HasAttribute("disabled"), Is.True);
            Assert.That(cut.Markup, Does.Contain("目前使用者啟動項目：未啟用"));
        });
    }

    [Test]
    public async Task Startup_EnableThenClearStartMinimized_RewritesRegistration() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        cut.FindCheckbox("登入 Windows 時自動啟動").GetInput().Change(true);
        cut.WaitForAssertion(() => Assert.That(repository.Current, Is.EqualTo(Initial with { StartWithWindows = true })));
        cut.FindCheckbox("啟動時最小化").GetInput().Change(false);

        cut.WaitForAssertion(() => {
            Assert.That(
                repository.Current,
                Is.EqualTo(Initial with { StartWithWindows = true, StartMinimizedWithWindows = false })
            );
            Assert.That(startup.Value, Is.EqualTo("normal"));
        });
    }

    [Test]
    public async Task Startup_RegistrationFails_ShowsErrorInSectionAndKeepsSetting() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);
        startup.FailOnSet = true;

        cut.FindCheckbox("登入 Windows 時自動啟動").GetInput().Change(true);

        cut.WaitForAssertion(() => Assert.That(
            cut.FindComponent<StartupSettingsSection>().Markup,
            Does.Contain("無法更新 Windows 開機啟動設定。")
        ));
        Assert.That(repository.Current, Is.EqualTo(Initial));
    }

    [Test]
    public async Task ResidencySections_DoNotUseSelects() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        Assert.Multiple(() => {
            Assert.That(cut.FindComponent<CloseBehaviorSettingsSection<bool>>().Markup, Does.Not.Contain("mud-select"));
            Assert.That(cut.FindComponent<StartupSettingsSection>().Markup, Does.Not.Contain("mud-select"));
        });
    }

    [Test]
    public async Task Sections_AreInDesignOrder() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(Initial);

        Assert.That(
            cut.FindAll(".content-card .mud-typography-h6").Select(title => title.TextContent.Trim()),
            Is.EqualTo(new[] { "外觀", "重置消息", "額度刷新", "額度通知", "重置券自動使用", "關閉視窗時", "開機自動啟動" })
        );
    }

    [Test]
    public async Task Reload_AfterLoadFailure_SynchronizesTheme() {
        IRenderedComponent<SettingsPage> cut = await RenderPageAsync(
            Initial with { ThemeMode = AppThemeMode.Dark },
            failFirstLoad: true
        );
        ThemeService theme = Context.Services.GetRequiredService<ThemeService>();
        Assert.That(theme.Mode, Is.EqualTo(ThemeMode.System));

        cut.FindButton("重新讀取").Click();

        cut.WaitForAssertion(() => Assert.That(theme.Mode, Is.EqualTo(ThemeMode.Dark)));
    }

    protected override void ConfigureContext(BunitContext context) {
        context.Services.AddSingleton<SettingsThemePreferenceStore>();
        context.Services.AddSingleton<IThemePreferenceStore>(
            provider => provider.GetRequiredService<SettingsThemePreferenceStore>()
        );
        context.Services.AddSingleton<SettingsUpdatePreferenceStore>();
        context.Services.AddSingleton<SettingsUpdateFeedProvider>();
        context.Services.AddSingleton<SettingsRecoveryHandler>();
        context.Services.AddDesktopKitMudBlazor();
        context.Services.AddTestUpdates();
    }

    private async Task<IRenderedComponent<SettingsPage>> RenderPageAsync(AppSettings initial, bool failFirstLoad = false) {
        repository = new StoringSettingsRepository(initial) { FailNextLoad = failFirstLoad };
        startup = new FakeStartupRegistration();
        SettingsService settings = new(repository, new EmptyCatalogRepository(), startup);
        await settings.InitializeAsync(CancellationToken.None);
        Context.Services.AddSingleton(settings);
        Context.Services.AddSingleton<ILowQuotaTestNotificationService>(new UnusedTestNotificationService());
        Context.ComponentFactories.AddStub<UpdateSettingsPanel>();
        // 實際啟動時由套件宿主在設定載入後建立。
        Context.Services.GetRequiredService<SettingsRecoveryHandler>();
        popovers = Context.Render<MudPopoverProvider>();
        return Context.Render<SettingsPage>();
    }

    private sealed class StoringSettingsRepository(AppSettings settings) : ISettingsRepository {
        public AppSettings Current { get; private set; } = settings;

        public bool FailNextLoad { get; set; }

        public Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken) {
            if (FailNextLoad) {
                FailNextLoad = false;
                throw new InvalidDataException("synthetic load failure");
            }

            return Task.FromResult(new ISettingsRepository.Snapshot(Current, "settings-hash"));
        }

        public Task<ISettingsRepository.SaveResult> SaveAsync(
            AppSettings newSettings,
            string expectedSha256,
            CancellationToken cancellationToken
        ) {
            Current = newSettings;
            return Task.FromResult(new ISettingsRepository.SaveResult(
                true,
                new ISettingsRepository.Snapshot(newSettings, "settings-hash"),
                false
            ));
        }
    }

    private sealed class FakeStartupRegistration : SettingsService.IStartupRegistration {
        public string? Value { get; private set; }

        public bool FailOnSet { get; set; }

        public string? Read() => Value;

        public void SetEnabled(bool enabled, bool startMinimized) {
            if (FailOnSet) {
                throw new InvalidOperationException("synthetic startup failure");
            }

            Value = enabled ? (startMinimized ? "minimized" : "normal") : null;
        }

        public void Restore(string? value) => Value = value;
    }

    private sealed class UnusedTestNotificationService : ILowQuotaTestNotificationService {
        public Task<bool> SendAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class EmptyCatalogRepository : IAccountCatalogRepository {
        public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new IAccountCatalogRepository.Snapshot([], "catalog-hash"));

        public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
            IReadOnlyList<CodexAccountProfile> accounts,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new IAccountCatalogRepository.SaveResult(false, null, false));
    }
}
