using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.AiAccountManager.Tests.Desktop;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 以 App 實際的服務註冊驗證額度通知與新版通知接連發生時，兩則先後顯示。
/// </summary>
[TestFixture]
public sealed class NotificationSequenceTests {
    private static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(6);

    private UpdateHarness harness = null!;
    private RecordingNotificationService notifications = null!;
    private FakeMainWindowPresenter presenter = null!;
    private INotificationSink sink = null!;
    private List<string> activated = null!;

    [SetUp]
    public async Task SetUpAsync() {
        notifications = new RecordingNotificationService();
        presenter = new FakeMainWindowPresenter();
        harness = await UpdateHarness.CreateAsync(
            UpdateHarness.FeedA,
            configureServices: services => {
                services.AddSingleton<IUserNotificationService>(notifications);
                services.AddSingleton<IMainWindowPresenter>(presenter);
            }
        );
        harness.Services.GetRequiredService<UpdateAvailableNotifier>();
        sink = harness.Services.GetRequiredService<INotificationSink>();
        activated = [];
        sink.Activated += activated.Add;
    }

    [TearDown]
    public async Task TearDownAsync() => await harness.DisposeAsync();

    [Test]
    public async Task QuotaThenUpdate_ShownOneAfterAnotherAndClicksOpenOwnPagesAsync() {
        bool isSent = await SendQuotaAsync();
        await harness.Updates.CheckAsync();
        string[] shownAtOnce = [.. notifications.Shown.Select(shown => shown.Title)];

        notifications.Click(notifications.Shown[^1].Data);
        await UpdateHarness.WaitUntilAsync(() => notifications.Shown.Count == 2, "顯示第二則通知");
        notifications.Click(notifications.Shown[^1].Data);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isSent, Is.True);
            Assert.That(shownAtOnce, Is.EqualTo(new[] { "額度偏低" }));
            Assert.That(notifications.Shown[1].Title, Is.EqualTo("有新版本 1.0.1"));
            Assert.That(activated, Is.EqualTo(new[] { "codex" }));
            Assert.That(presenter.OpenedRoutes, Is.EqualTo(new[] { "/settings" }));
        }
    }

    [Test]
    public async Task QuotaClickedWhileUpdateWaiting_WindowOpening_DoesNotShowUpdateAsync() {
        sink.Activated += provider => presenter.Open("/" + provider);
        await SendQuotaAsync();
        await harness.Updates.CheckAsync();

        notifications.Click(notifications.Shown[0].Data);
        await Task.Delay(100);

        using (Assert.EnterMultipleScope()) {
            Assert.That(presenter.OpenedRoutes, Is.EqualTo(new[] { "/codex" }));
            Assert.That(notifications.Shown, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task UpdateThenQuota_QuotaWaitsForDisplayTimeAsync() {
        await harness.Updates.CheckAsync();
        Task<bool> quota = SendQuotaAsync();
        harness.Time.Advance(DisplayDuration - TimeSpan.FromMilliseconds(1));
        await Task.Delay(50);
        int shownBefore = notifications.Shown.Count;

        harness.Time.Advance(TimeSpan.FromMilliseconds(1));
        bool isSent = await quota.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(shownBefore, Is.EqualTo(1));
            Assert.That(isSent, Is.True);
            Assert.That(notifications.Shown.Select(shown => shown.Title), Is.EqualTo(new[] { "有新版本 1.0.1", "額度偏低" }));
        }
    }

    [Test]
    public async Task QuotaWaiting_IconHiddenWhenTurnComes_ReportsNotSentAsync() {
        await harness.Updates.CheckAsync();
        Task<bool> quota = SendQuotaAsync();
        notifications.Result = () => false;

        harness.Time.Advance(DisplayDuration);
        bool isSent = await quota.WaitAsync(TimeSpan.FromSeconds(5));

        // 沒有顯示就不能回報已送出，額度通知的去重紀錄才不會誤記。
        Assert.That(isSent, Is.False);
    }

    [Test]
    public async Task UpdateWaiting_WindowShownWhenTurnComes_IsSkippedAndNotifiedNextTimeAsync() {
        await SendQuotaAsync();
        await harness.Updates.CheckAsync();
        presenter.IsVisible = true;
        harness.Time.Advance(DisplayDuration);
        await Task.Delay(50);
        int shownWhileVisible = notifications.Shown.Count;
        presenter.IsVisible = false;

        await harness.Updates.CheckAsync();

        await UpdateHarness.WaitUntilAsync(() => notifications.Shown.Count == 2, "下次檢查時顯示新版通知");
        Assert.That(shownWhileVisible, Is.EqualTo(1));
    }

    [Test]
    public async Task QuotaWaiting_ApplicationStopping_ReturnsWithoutWaitingAsync() {
        await harness.Updates.CheckAsync();
        Task<bool> quota = SendQuotaAsync();

        await harness.Services.GetServices<IHostedService>().Last().StopAsync(CancellationToken.None);
        bool isSent = await quota.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(isSent, Is.False);
            Assert.That(notifications.Shown, Has.Count.EqualTo(1));
        }
    }

    private Task<bool> SendQuotaAsync() => sink.SendAsync(
        new NotificationRequest("額度偏低", "Codex 額度剩 15%", "low-quota", "codex"),
        CancellationToken.None
    );
}
