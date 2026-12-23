using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Tests.Agy;
using CloudyWing.AiAccountManager.Tests.Updates;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 以 App 實際的服務註冊驗證額度通知在排隊期間狀態改變時，不顯示過時的內容。
/// </summary>
[TestFixture]
public sealed class QuotaNotificationCoordinatorTests {
    private static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(6);

    private AgyTestQuotaRepository quota = null!;
    private RecordingNotificationService notifications = null!;
    private UpdateHarness harness = null!;
    private QuotaNotificationCoordinator coordinator = null!;

    [SetUp]
    public async Task SetUpAsync() {
        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        quota = new AgyTestQuotaRepository { AfterLoad = _ => loaded.TrySetResult() };
        SeedRemaining(10);
        notifications = new RecordingNotificationService();
        harness = await UpdateHarness.CreateAsync(configureServices: services => {
            services.AddSingleton<IAgyQuotaRepository>(quota);
            services.AddSingleton<IUserNotificationService>(notifications);
        });
        coordinator = harness.Services.GetRequiredService<QuotaNotificationCoordinator>();

        // 先占用顯示時間，讓額度通知進入等待。
        await harness.Services.GetRequiredService<TrayNotificationQueue>()
            .ShowAsync(new UserNotification("前一則", "內容"), null, CancellationToken.None);
        await coordinator.StartAsync(CancellationToken.None);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200);
    }

    [TearDown]
    public async Task TearDownAsync() {
        await coordinator.StopAsync(CancellationToken.None);
        await harness.DisposeAsync();
    }

    [Test]
    public async Task Waiting_NothingChanged_ShowsQuotaAfterPreviousAsync() {
        harness.Time.Advance(DisplayDuration);

        await UpdateHarness.WaitUntilAsync(() => notifications.Shown.Count == 2, "顯示額度通知");
        Assert.That(notifications.Shown[1].Data, Is.EqualTo("agy"));
    }

    [Test]
    public async Task Waiting_NotificationsTurnedOff_DoesNotShowQuotaAsync() {
        await harness.Settings.UpdateAsync(
            current => current with { LowQuotaNotificationsEnabled = false },
            CancellationToken.None
        );
        harness.Time.Advance(DisplayDuration);
        await Task.Delay(300);

        Assert.That(notifications.Shown, Has.Count.EqualTo(1));
    }

    [TestCase("codex", 80, 1)]
    [TestCase("codex", 5, 2)]
    [TestCase("claude", 80, 1)]
    public async Task Waiting_AccountSwitched_ShowsOnlyCurrentQuotaAsync(
        string provider, int remaining, int expectedCount
    ) {
        SeedRemaining(remaining);
        // 切換服務的各項作業發出相同的事件，這裡用不會變更登入的作業觸發。
        if (provider == "codex") {
            await harness.Services.GetRequiredService<CodexDesktopSwitchService>()
                .ForgetAsync(Guid.NewGuid(), CancellationToken.None);
        } else {
            await harness.Services.GetRequiredService<ClaudeDesktopSwitchService>()
                .PreviewSwitchAsync(Guid.NewGuid(), CancellationToken.None);
        }

        await Task.Delay(200);
        harness.Time.Advance(DisplayDuration);
        await Task.Delay(300);

        Assert.That(notifications.Shown, Has.Count.EqualTo(expectedCount));
        if (expectedCount == 2) {
            Assert.That(notifications.Shown[1].Message, Does.Contain($"{remaining}%"));
        }
    }

    private void SeedRemaining(int remaining) => quota.Seed(new AgyQuotaSnapshot.View(
        new AgyQuotaSnapshot(
            DateTimeOffset.UtcNow,
            [new("Gemini Models", new(remaining, false, null), new(90, false, null))]
        ),
        AgyQuotaSnapshot.RefreshStatus.Fresh,
        DateTimeOffset.UtcNow,
        null
    ));
}
