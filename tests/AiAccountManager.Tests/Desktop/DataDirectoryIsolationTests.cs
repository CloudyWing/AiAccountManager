using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Windows.Agy;
using CloudyWing.AiAccountManager.Windows.Claude;
using CloudyWing.AiAccountManager.Windows.Codex;
using CloudyWing.AiAccountManager.Windows.Runtime;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 驗證資料目錄被導向時不接觸使用者真實的 Claude、Codex 與 Antigravity。
/// </summary>
[TestFixture]
public sealed class DataDirectoryIsolationTests {
    private string root = "";

    [SetUp]
    public void SetUp() {
        root = Path.Combine(Path.GetTempPath(), "AiAccountManager.IsolationTests", Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(root)) {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Redirected_UserProfilePathsStayUnderDataDirectoryAsync() {
        await using ServiceProvider provider = BuildProvider(isRedirected: true);
        string profile = Path.Combine(root, "user-profile");
        string authFile = Path.Combine(profile, ".codex", "auth.json");

        WindowsCodexLocalAuthIdentityReader reader =
            (WindowsCodexLocalAuthIdentityReader)provider.GetRequiredService<ICodexLocalAuthIdentityReader>();
        WindowsCodexDesktopAuthStore store =
            (WindowsCodexDesktopAuthStore)provider.GetRequiredService<ICodexDesktopAuthStore>();
        WindowsCodexLocalAuthFileChangeNotifier notifier =
            (WindowsCodexLocalAuthFileChangeNotifier)provider.GetRequiredService<ICodexLocalAuthFileChangeNotifier>();
        WindowsClaudeSessionHistoryStore history =
            (WindowsClaudeSessionHistoryStore)provider.GetRequiredService<IClaudeSessionHistoryStore>();

        using (Assert.EnterMultipleScope()) {
            Assert.That(reader.AuthFilePath, Is.EqualTo(authFile));
            Assert.That(store.AuthFilePath, Is.EqualTo(authFile));
            Assert.That(notifier.UserProfilePath, Is.EqualTo(profile));
            Assert.That(history.UserProfilePath, Is.EqualTo(profile));
        }
    }

    [Test]
    public async Task Redirected_ClaudeDesktopIsNotInstalledAndCannotBeLaunchedAsync() {
        await using ServiceProvider provider = BuildProvider(isRedirected: true);
        IClaudeDesktopInstallationLocator locator = provider.GetRequiredService<IClaudeDesktopInstallationLocator>();
        IClaudeDesktopProcessController controller = provider.GetRequiredService<IClaudeDesktopProcessController>();

        IClaudeDesktopInstallationLocator.LocateResult located = await locator.LocateAsync(CancellationToken.None);
        IClaudeDesktopInstallationLocator.ObservationResult observed =
            await locator.ObserveRunningAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(located.Status, Is.EqualTo(IClaudeDesktopInstallationLocator.LocateStatus.Unknown));
            Assert.That(located.Installation, Is.Null);
            Assert.That(observed.Status, Is.EqualTo(IClaudeDesktopInstallationLocator.LocateStatus.Unsupported));
            Assert.That(observed.Installation, Is.Null);
            Assert.That(observed.Observation, Is.Null);
            Assert.That(
                () => controller.LaunchAsync(null!, CancellationToken.None),
                Throws.InvalidOperationException
            );
        }
    }

    [Test]
    public async Task Redirected_AgyIsNotInstalledAndNoCodexDesktopIsTouchedAsync() {
        await using ServiceProvider provider = BuildProvider(isRedirected: true);
        ICodexDesktopProcessController controller = provider.GetRequiredService<ICodexDesktopProcessController>();

        AgyUsageResult usage = await provider.GetRequiredService<IAgyUsageClient>()
            .QueryAsync(CancellationToken.None);
        CodexDesktopProcessStatusSnapshot status = await provider.GetRequiredService<ICodexDesktopProcessStatusSource>()
            .ReadStatusAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(provider.GetRequiredService<IAgyExecutableLocator>().Locate(), Is.Null);
            Assert.That(usage.Outcome, Is.EqualTo(AgyUsageOutcome.NotInstalled));
            Assert.That(status.Status, Is.EqualTo(CodexDesktopProcessStatus.NotRunning));
            Assert.That(
                () => controller.LaunchAsync("synthetic!App", CancellationToken.None),
                Throws.InvalidOperationException
            );
        }
    }

    [Test]
    public async Task NotRedirected_ResolvesRealAdaptersAndUserProfileAsync() {
        await using ServiceProvider provider = BuildProvider(isRedirected: false);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string authFile = Path.Combine(profile, ".codex", "auth.json");

        // 只比對型別與路徑字串，不讀取任何檔案。
        WindowsCodexLocalAuthIdentityReader reader =
            (WindowsCodexLocalAuthIdentityReader)provider.GetRequiredService<ICodexLocalAuthIdentityReader>();
        WindowsCodexDesktopAuthStore store =
            (WindowsCodexDesktopAuthStore)provider.GetRequiredService<ICodexDesktopAuthStore>();
        WindowsCodexLocalAuthFileChangeNotifier notifier =
            (WindowsCodexLocalAuthFileChangeNotifier)provider.GetRequiredService<ICodexLocalAuthFileChangeNotifier>();
        WindowsClaudeSessionHistoryStore history =
            (WindowsClaudeSessionHistoryStore)provider.GetRequiredService<IClaudeSessionHistoryStore>();

        using (Assert.EnterMultipleScope()) {
            Assert.That(reader.AuthFilePath, Is.EqualTo(authFile));
            Assert.That(store.AuthFilePath, Is.EqualTo(authFile));
            Assert.That(notifier.UserProfilePath, Is.EqualTo(profile));
            Assert.That(history.UserProfilePath, Is.EqualTo(profile));
            Assert.That(
                provider.GetRequiredService<IClaudeDesktopInstallationLocator>(),
                Is.TypeOf<WindowsClaudeDesktopInstallationLocator>()
            );
            Assert.That(
                provider.GetRequiredService<IClaudeDesktopProcessController>(),
                Is.TypeOf<WindowsClaudeDesktopProcessController>()
            );
            Assert.That(
                provider.GetRequiredService<ICodexDesktopProcessController>(),
                Is.TypeOf<WindowsCodexDesktopProcessController>()
            );
            Assert.That(
                provider.GetRequiredService<ICodexDesktopProcessStatusSource>(),
                Is.TypeOf<WindowsCodexDesktopProcessStatusSource>()
            );
            Assert.That(provider.GetRequiredService<IAgyExecutableLocator>(), Is.TypeOf<WindowsAgyExecutableLocator>());
        }
    }

    private ServiceProvider BuildProvider(bool isRedirected) {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root }
        ));
        services.AddAiAccountManagerDesktop(isRedirected);
        return services.BuildServiceProvider();
    }
}
