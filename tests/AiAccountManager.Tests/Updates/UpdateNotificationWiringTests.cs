using System.Runtime.CompilerServices;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 驗證啟動完成的步驟會接上新版本通知。
/// </summary>
[TestFixture]
public sealed class UpdateNotificationWiringTests {
    [Test]
    public async Task OnStarted_NewVersionFoundWhileHidden_ShowsNotificationAsync() {
        RecordingNotificationService notifications = new();
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(
            UpdateHarness.FeedA,
            configureServices: services => services.AddSingleton<IUserNotificationService>(notifications)
        );
        DesktopAppOptions options = DesktopAppOptionsFactory.Create(_ => null);

        await options.OnStarted!(CreateApp(harness.Services));
        await harness.Updates.CheckAsync();

        Assert.That(notifications.Shown.Select(shown => shown.Title), Is.EqualTo(new[] { "有新版本 1.0.1" }));
    }

    // DesktopApp 只能由 WPF Application 建立且沒有公開建構式；啟動步驟只讀取 Services，因此只補上 Host。
    private static DesktopApp CreateApp(IServiceProvider services) {
        DesktopApp app = (DesktopApp)RuntimeHelpers.GetUninitializedObject(typeof(DesktopApp));
        typeof(DesktopApp).GetProperty(nameof(DesktopApp.Host))!
            .GetSetMethod(nonPublic: true)!
            .Invoke(app, [new StubHost(services)]);
        return app;
    }

    private sealed class StubHost(IServiceProvider services) : IHost {
        public IServiceProvider Services => services;

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() { }
    }
}
