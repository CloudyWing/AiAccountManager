using Bunit;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Components;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Pages;

[TestFixture]
[SetUICulture("zh-Hant")]
public sealed class AboutPageTests : ComponentTestBase {
    private const string Email = "person@example.com";
    private const string AccountId = "acct-synthetic-123456";
    private const string FeedUrl = "https://updates.internal.example.com/feed";

    private FakeExternalLauncher launcher = null!;
    private FakeClipboardService clipboard = null!;
    private string root = "";

    [SetUp]
    public void CreateRoot() {
        root = Path.Combine(Path.GetTempPath(), "AiAccountManager.AboutPageTests", Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void DeleteRoot() {
        if (Directory.Exists(root)) {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Render_ShowsApplicationVersionAndCollapsedNotices() {
        IRenderedComponent<AboutPage> cut = await RenderPageAsync();

        string version = ApplicationVersion.FromAssembly(typeof(App).Assembly);
        Assert.Multiple(() => {
            Assert.That(cut.Markup, Does.Contain("v" + version));
            Assert.That(cut.Markup, Does.Contain("OpenAI Codex app-server"));
            Assert.That(cut.FindAll(".mud-expand-panel.mud-panel-expanded"), Is.Empty);
        });
    }

    [Test]
    public async Task FolderButtons_OpenDataAndLogDirectories() {
        IRenderedComponent<AboutPage> cut = await RenderPageAsync();

        Assert.That(
            cut.FindAll("button").Where(button => button.TextContent.Trim() == "開啟資料資料夾").ToArray(),
            Has.Length.EqualTo(1)
        );
        cut.FindButton("開啟資料資料夾").Click();
        cut.FindButton("開啟記錄資料夾").Click();

        cut.WaitForAssertion(() => Assert.That(launcher.Folders, Is.EqualTo(new[] { root, Path.Combine(root, "logs") })));
    }

    [Test]
    public async Task CopyDiagnostics_ContainsOnlySixFieldsAndNoPrivateValues() {
        IRenderedComponent<AboutPage> cut = await RenderPageAsync();

        cut.FindButton("複製診斷資訊").Click();

        cut.WaitForAssertion(() => Assert.That(clipboard.Text, Is.Not.Null));
        string[] labels = clipboard.Text!.Split(Environment.NewLine)
            .Select(line => line[..line.IndexOf(':')])
            .ToArray();
        Assert.Multiple(() => {
            Assert.That(labels, Is.EqualTo(new[] { "版本", "作業系統", ".NET 版本", "記錄資料夾", "WebView2 版本", "更新來源" }));
            Assert.That(clipboard.Text, Does.Contain("更新來源: 自訂"));
            foreach (string secret in new[] { Email, AccountId, FeedUrl, "updates.internal.example.com" }) {
                Assert.That(clipboard.Text, Does.Not.Contain(secret));
                Assert.That(cut.Markup, Does.Not.Contain(secret));
            }
        });
    }

    private async Task<IRenderedComponent<AboutPage>> RenderPageAsync() {
        launcher = new FakeExternalLauncher();
        clipboard = new FakeClipboardService();
        SettingsService settings = new(new FixedSettingsRepository(), new SingleAccountCatalogRepository());
        await settings.InitializeAsync(CancellationToken.None);
        Context.Services.AddSingleton(settings);
        Context.Services.AddSingleton<IExternalLauncher>(launcher);
        Context.Services.AddSingleton<IClipboardService>(clipboard);
        Context.Services.AddSingleton(new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root }
        ));
        Context.Render<MudPopoverProvider>();
        RenderSnackbarProvider();
        return Context.Render<AboutPage>();
    }

    private sealed class FakeExternalLauncher : IExternalLauncher {
        public List<string> Folders { get; } = [];

        public Task<ExternalLaunchStatus> OpenUrlAsync(string url, CancellationToken cancellationToken = default)
            => Task.FromResult(ExternalLaunchStatus.Rejected);

        public Task<ExternalLaunchStatus> OpenFolderAsync(string path, CancellationToken cancellationToken = default) {
            Folders.Add(path);
            return Task.FromResult(ExternalLaunchStatus.Started);
        }
    }

    private sealed class FakeClipboardService : IClipboardService {
        public string? Text { get; private set; }

        public Task<bool> TrySetTextAsync(string text, CancellationToken cancellationToken = default) {
            Text = text;
            return Task.FromResult(true);
        }

        public Task<string?> TryGetTextAsync(CancellationToken cancellationToken = default) => Task.FromResult(Text);
    }

    private sealed class FixedSettingsRepository : ISettingsRepository {
        public Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new ISettingsRepository.Snapshot(
                AppSettings.Defaults with { UpdateFeedUrl = FeedUrl },
                "settings-hash"
            ));

        public Task<ISettingsRepository.SaveResult> SaveAsync(
            AppSettings newSettings,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new ISettingsRepository.SaveResult(false, null, false));
    }

    private sealed class SingleAccountCatalogRepository : IAccountCatalogRepository {
        public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new IAccountCatalogRepository.Snapshot(
                [new CodexAccountProfile(Guid.NewGuid(), null, Email, "fingerprint", 1, DateTimeOffset.UnixEpoch, "Active", AccountId)],
                "catalog-hash"
            ));

        public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
            IReadOnlyList<CodexAccountProfile> accounts,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new IAccountCatalogRepository.SaveResult(false, null, false));
    }
}
