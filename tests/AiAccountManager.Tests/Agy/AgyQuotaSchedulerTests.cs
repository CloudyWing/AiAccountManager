using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class AgyQuotaSchedulerTests {
    private AgyTestUsageClient client = null!;
    private AgyQuotaService service = null!;

    [SetUp]
    public void SetUp() {
        client = new AgyTestUsageClient();
        service = new AgyQuotaService(
            client,
            new AgyTestQuotaRepository(),
            new BusyCoordinator(),
            new AgyTestClock()
        );
    }

    [Test]
    public async Task StartAsync_RefreshesOnceAtStartup() {
        SettingsService settings = await CreateSettingsAsync(5);
        using AgyQuotaScheduler scheduler = new(settings, service);

        await scheduler.StartAsync();
        await WaitUntilAsync(() => client.CallCount >= 1 && scheduler.CurrentIntervalMinutes == 5);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.That(client.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task StartAsync_RefreshesAgainWhenIntervalElapses() {
        SettingsService settings = await CreateSettingsAsync(1);
        using AgyQuotaScheduler scheduler = new(settings, service);

        await scheduler.StartAsync();
        await WaitUntilAsync(() => client.CallCount >= 2, TimeSpan.FromSeconds(90));
        await scheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(client.CallCount, Is.EqualTo(2));
    }

    [Test]
    public async Task SettingsChange_RebuildsTimerWithoutImmediateRefresh() {
        SettingsService settings = await CreateSettingsAsync(5);
        using AgyQuotaScheduler scheduler = new(settings, service);
        await scheduler.StartAsync();
        await WaitUntilAsync(() => client.CallCount >= 1 && scheduler.CurrentIntervalMinutes == 5);

        await settings.SaveAsync(AppSettings.Defaults with { QuotaRefreshIntervalMinutes = 15 }, CancellationToken.None);
        await WaitUntilAsync(() => scheduler.CurrentIntervalMinutes == 15);
        await Task.Delay(500);
        await scheduler.StopAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(scheduler.CurrentIntervalMinutes, Is.EqualTo(15));
            Assert.That(client.CallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StartAsync_SettingsNotLoaded_UsesDefaultInterval() {
        SettingsService settings = new(new FakeSettingsRepository(AppSettings.Defaults), new FakeAccountCatalogRepository());
        using AgyQuotaScheduler scheduler = new(settings, service);

        await scheduler.StartAsync();
        await WaitUntilAsync(() => client.CallCount >= 1 && scheduler.CurrentIntervalMinutes != 0);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.That(scheduler.CurrentIntervalMinutes, Is.EqualTo(AppSettings.Defaults.QuotaRefreshIntervalMinutes));
    }

    [Test]
    public async Task StopAsync_DuringRefresh_CompletesNormally() {
        SettingsService settings = await CreateSettingsAsync(5);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Handler = async token => {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        };
        using AgyQuotaScheduler scheduler = new(settings, service);

        await scheduler.StartAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(client.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task StartAsync_CalledTwice_ThrowsInvalidOperationException() {
        SettingsService settings = await CreateSettingsAsync(5);
        using AgyQuotaScheduler scheduler = new(settings, service);
        await scheduler.StartAsync();

        try {
            Assert.That(() => scheduler.StartAsync(), Throws.InstanceOf<InvalidOperationException>());
        } finally {
            await scheduler.StopAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task StartAsync_RefreshThrowsNonCancellationException_LoopContinues() {
        SettingsService settings = await CreateSettingsAsync(5);
        ThrowOnceClock throwingClock = new();
        AgyQuotaService faultingService = new(
            client,
            new AgyTestQuotaRepository(),
            new BusyCoordinator(),
            throwingClock
        );
        using AgyQuotaScheduler scheduler = new(settings, faultingService);

        await scheduler.StartAsync();
        await WaitUntilAsync(() => throwingClock.HasThrown && scheduler.CurrentIntervalMinutes == 5);
        await scheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(throwingClock.HasThrown, Is.True);
            Assert.That(scheduler.CurrentIntervalMinutes, Is.EqualTo(5));
        }
    }

    [Test]
    public async Task StopAsync_WithoutStart_ReturnsImmediately() {
        SettingsService settings = await CreateSettingsAsync(5);
        using AgyQuotaScheduler scheduler = new(settings, service);

        await scheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(client.CallCount, Is.Zero);
    }

    private static async Task<SettingsService> CreateSettingsAsync(int intervalMinutes) {
        SettingsService settings = new(new FakeSettingsRepository(AppSettings.Defaults), new FakeAccountCatalogRepository());
        await settings.InitializeAsync(CancellationToken.None);
        await settings.SaveAsync(
            AppSettings.Defaults with { QuotaRefreshIntervalMinutes = intervalMinutes },
            CancellationToken.None
        );
        return settings;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null) {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition()) {
            if (DateTime.UtcNow > deadline) {
                Assert.Fail("等待條件成立逾時。");
            }

            await Task.Delay(25);
        }
    }

    private sealed class ThrowOnceClock : IClock {
        private int thrown;

        public bool HasThrown => Volatile.Read(ref thrown) != 0;

        public DateTimeOffset UtcNow {
            get {
                if (Interlocked.Exchange(ref thrown, 1) == 0) {
                    throw new InvalidOperationException("clock failure");
                }

                return AgyTestData.Now;
            }
        }

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }
    }
}
