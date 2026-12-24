using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Hosting;
using CloudyWing.DesktopKit.Wpf;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class DesktopAppOptionsFactoryTests {
    [TestCase(false, @"Local\AiAccountManager-{Sid}", "AiAccountManager-{Sid}", "AiAccountManager")]
    [TestCase(true, @"Local\AiAccountManager.UiTests-{Sid}", "AiAccountManager.UiTests-{Sid}", "AiAccountManager.UiTests")]
    public void Names_DependOnDataDirectoryRedirection(bool isRedirected, string mutex, string pipe, string runValue) {
        SingleInstanceOptions instance = new();

        DesktopAppOptionsFactory.ConfigureSingleInstance(instance, isRedirected);

        using (Assert.EnterMultipleScope()) {
            Assert.That(instance.MutexNameFormat, Is.EqualTo(mutex));
            Assert.That(instance.PipeNameFormat, Is.EqualTo(pipe));
            Assert.That(DesktopAppOptionsFactory.GetStartupValueName(isRedirected), Is.EqualTo(runValue));
        }
    }

    [Test]
    public void Create_SetsDataDirectoryAndUninstallValues() {
        DesktopAppOptions options = DesktopAppOptionsFactory.Create(_ => null);
        UserDataDirectoryOptions directory = new();

        options.ConfigureDataDirectory!(directory);

        using (Assert.EnterMultipleScope()) {
            Assert.That(options.AppId, Is.EqualTo("AiAccountManager"));
            Assert.That(directory.RootOverride, Is.EqualTo(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiAccountManager", "data")));
            Assert.That(directory.RestrictToCurrentUser, Is.True);
            Assert.That(options.Velopack.StartupRegistrationValueName, Is.EqualTo("AiAccountManager"));
            Assert.That(options.ApplyUpdateOnExit, Is.False);
            Assert.That(options.StartUpdateServiceOnStartup, Is.True);
            Assert.That(options.DisplayName, Is.EqualTo(AppIdentity.DisplayName));
        }
    }

    [TestCase(null, false)]
    [TestCase("", false)]
    [TestCase("relative", false)]
    [TestCase(@"C:\isolated-data", true)]
    public void Create_DataDirectoryVariable_ReplacesVelopackStepOnlyWhenRedirected(string? value, bool isReplaced) {
        DesktopAppOptions options = DesktopAppOptionsFactory.Create(
            name => name == "DESKTOPKIT_USER_DATA_DIRECTORY" ? value : null
        );

        Assert.That(options.Velopack.Replacement is not null, Is.EqualTo(isReplaced));
    }

    [TestCase(true, CloseBehavior.MinimizeToTray)]
    [TestCase(false, CloseBehavior.Exit)]
    public async Task ConfigureClose_LoadedSettings_UsesMinimizeToTraySettingAsync(bool minimizeToTray, CloseBehavior expected) {
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults with { MinimizeToTray = minimizeToTray }),
            new FakeAccountCatalogRepository()
        );
        await settings.InitializeAsync(CancellationToken.None);
        WindowCloseOptions options = new();

        DesktopAppOptionsFactory.ConfigureClose(options, settings);

        Assert.That(options.BehaviorProvider!(), Is.EqualTo(expected));
    }

    [Test]
    public void ConfigureClose_SettingsNotLoaded_ExitsAndWaitsForCancelledOperations() {
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults with { MinimizeToTray = true }),
            new FakeAccountCatalogRepository()
        );
        WindowCloseOptions options = new() { NoticeTitle = "套件已設定的標題" };

        DesktopAppOptionsFactory.ConfigureClose(options, settings);

        using (Assert.EnterMultipleScope()) {
            Assert.That(options.NoticeTitle, Is.EqualTo("套件已設定的標題"));
            Assert.That(options.SessionEndingShutdownTimeout, Is.EqualTo(TimeSpan.FromSeconds(4)));
            Assert.That(options.BehaviorProvider!(), Is.EqualTo(CloseBehavior.Exit));
            Assert.That(options.CancelActiveOperationsOnClose, Is.True);
            Assert.That(options.ShutdownTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(options.ShutdownTimedOutMessage, Is.EqualTo("背景工作尚未安全完成。資料仍保留，請稍後再試一次關閉。"));
        }
    }

    [Test]
    public void ConfigureWebView_RestrictsDataDirectoryAndExternalContent() {
        string root = Path.Combine(Path.GetTempPath(), "options-factory-tests-" + Guid.NewGuid().ToString("N"));
        UserDataDirectory directory = new(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root, RestrictToCurrentUser = true }
        );
        WebViewHostOptions options = new();
        try {
            DesktopAppOptionsFactory.ConfigureWebView(options, directory);

            DirectorySecurity security = new DirectoryInfo(root).GetAccessControl();
            AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
            using (Assert.EnterMultipleScope()) {
                Assert.That(options.UserDataFolder, Is.EqualTo(Path.Combine(directory.FullPath, "webview2")));
                Assert.That(options.ExternalLinks, Is.EqualTo(ExternalLinkMode.OpenInDefaultBrowser));
                Assert.That(options.AllowedPermissions, Is.EqualTo(WebViewPermissions.None));
                Assert.That(security.AreAccessRulesProtected, Is.True);
                Assert.That(rules, Has.Count.GreaterThan(0));
                Assert.That(rules.Cast<FileSystemAccessRule>(), Has.All.Matches<FileSystemAccessRule>(rule =>
                    rule!.AccessControlType == AccessControlType.Allow
                    && rule.IdentityReference.Equals(WindowsIdentity.GetCurrent().User)));
            }
        } finally {
            if (Directory.Exists(root)) {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
