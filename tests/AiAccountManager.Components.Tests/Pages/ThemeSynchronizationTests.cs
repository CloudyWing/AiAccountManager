using Bunit;
using CloudyWing.AiAccountManager.Components.Tests.Shared;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Components.Layout;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.AiAccountManager.Desktop.Components.Settings;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates.MudBlazor;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Pages;

[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class ThemeSynchronizationTests : ComponentTestBase {
    private IRenderedComponent<MudPopoverProvider> popovers = null!;
    private SettingsService settings = null!;

    [Test]
    public async Task AppBarMenu_PickDark_UpdatesSettingsPageAndSavedValue() {
        IRenderedComponent<MainLayout> cut = await RenderSettingsInLayoutAsync();

        cut.FindByLabel("主題：跟隨系統").Click();
        popovers.FindMenuItem("深色").Click();

        cut.WaitForAssertion(() => {
            Assert.That(cut.FindToggleItem("深色").IsPressed(), Is.True);
            Assert.That(settings.Settings!.ThemeMode, Is.EqualTo(AppThemeMode.Dark));
        });
    }

    [Test]
    public async Task SettingsPage_PickLight_UpdatesAppBarMenuAndSavedValue() {
        IRenderedComponent<MainLayout> cut = await RenderSettingsInLayoutAsync();

        cut.FindToggleItem("淺色").Click();

        cut.WaitForAssertion(() => {
            Assert.That(cut.FindByLabel("主題：淺色"), Is.Not.Null);
            Assert.That(settings.Settings!.ThemeMode, Is.EqualTo(AppThemeMode.Light));
        });
    }

    protected override void ConfigureContext(BunitContext context) {
        context.Services.AddSingleton<IThemePreferenceStore, SettingsThemePreferenceStore>();
        context.Services.AddDesktopKitMudBlazor();
        context.Services.AddTestUpdates();
    }

    private async Task<IRenderedComponent<MainLayout>> RenderSettingsInLayoutAsync() {
        settings = new SettingsService(new StoringSettingsRepository(), new EmptyCatalogRepository());
        await settings.InitializeAsync(CancellationToken.None);
        Context.Services.AddSingleton(settings);
        Context.Services.AddSingleton<ILowQuotaTestNotificationService>(new UnusedTestNotificationService());
        Context.ComponentFactories.AddStub<UpdateSettingsPanel>();
        popovers = Context.Render<MudPopoverProvider>();
        return Context.Render<MainLayout>(parameters => parameters.Add(layout => layout.Body, builder => {
            builder.OpenComponent<SettingsPage>(0);
            builder.CloseComponent();
        }));
    }

    private sealed class StoringSettingsRepository : ISettingsRepository {
        private AppSettings current = AppSettings.Defaults;

        public Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new ISettingsRepository.Snapshot(current, "settings-hash"));

        public Task<ISettingsRepository.SaveResult> SaveAsync(
            AppSettings newSettings,
            string expectedSha256,
            CancellationToken cancellationToken
        ) {
            current = newSettings;
            return Task.FromResult(new ISettingsRepository.SaveResult(
                true,
                new ISettingsRepository.Snapshot(newSettings, "settings-hash"),
                false
            ));
        }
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
