using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class DesktopExternalBrowserLauncherTests {
    [Test]
    public async Task OpenAsync_HttpsUrl_OpensThroughLauncher() {
        FakeLauncher launcher = new();
        DesktopExternalBrowserLauncher target = new(launcher);

        await target.OpenAsync(new Uri("https://auth.example.test/authorize?state=a%20b"), CancellationToken.None);

        Assert.That(launcher.Urls, Is.EqualTo(new[] { "https://auth.example.test/authorize?state=a%20b" }));
    }

    [TestCase("http://auth.example.test/")]
    [TestCase("https://user:password@auth.example.test/")]
    [TestCase("file:///C:/Windows/System32/calc.exe")]
    [TestCase("relative/path")]
    public async Task OpenAsync_UnsafeUrl_IsRejectedWithoutLaunching(string url) {
        FakeLauncher launcher = new();
        DesktopExternalBrowserLauncher target = new(launcher);

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await target.OpenAsync(new Uri(url, UriKind.RelativeOrAbsolute), CancellationToken.None));

        Assert.That(launcher.Urls, Is.Empty);
    }

    [Test]
    public async Task OpenAsync_LauncherDoesNotStart_Throws() {
        FakeLauncher launcher = new() { Status = ExternalLaunchStatus.Failed };
        DesktopExternalBrowserLauncher target = new(launcher);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await target.OpenAsync(new Uri("https://auth.example.test/"), CancellationToken.None));
    }

    private sealed class FakeLauncher : IExternalLauncher {
        public List<string> Urls { get; } = [];

        public ExternalLaunchStatus Status { get; init; } = ExternalLaunchStatus.Started;

        public Task<ExternalLaunchStatus> OpenUrlAsync(string url, CancellationToken cancellationToken = default) {
            Urls.Add(url);
            return Task.FromResult(Status);
        }

        public Task<ExternalLaunchStatus> OpenFolderAsync(string path, CancellationToken cancellationToken = default) {
            throw new NotSupportedException();
        }
    }
}
