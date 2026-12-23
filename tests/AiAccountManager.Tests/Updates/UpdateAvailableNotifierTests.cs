using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.AiAccountManager.Tests.Desktop;
using CloudyWing.DesktopKit.Updates;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 以實際的更新服務驗證新版本通知的時機、去重與點擊行為。
/// </summary>
[TestFixture]
public sealed class UpdateAvailableNotifierTests {
    private UpdateHarness harness = null!;
    private RecordingNotificationService notifications = null!;
    private FakeMainWindowPresenter presenter = null!;
    private UpdateAvailableNotifier notifier = null!;

    [SetUp]
    public async Task SetUpAsync() {
        harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        notifications = new RecordingNotificationService();
        presenter = new FakeMainWindowPresenter();
        notifier = new UpdateAvailableNotifier(
            harness.Updates,
            new TrayNotificationQueue(notifications, harness.Time),
            presenter
        );
    }

    [TearDown]
    public async Task TearDownAsync() {
        notifier.Dispose();
        await harness.DisposeAsync();
    }

    [Test]
    public async Task Check_WindowHidden_NotifiesOncePerVersionAsync() {
        await harness.Updates.CheckAsync();
        await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(notifications.Shown.Select(shown => shown.Title), Is.EqualTo(new[] { "有新版本 1.0.1" }));
            Assert.That(notifications.Shown[0].Message, Is.EqualTo("按下這則通知前往設定頁，即可查看並下載。"));
        }
    }

    [Test]
    public async Task Check_WindowVisible_DoesNotNotifyAsync() {
        presenter.IsVisible = true;

        UpdateState state = await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.Phase, Is.EqualTo(UpdatePhase.Available));
            Assert.That(notifications.Attempts, Is.Zero);
        }
    }

    [Test]
    public async Task Check_UpToDate_DoesNotNotifyAsync() {
        harness.Engine.AvailableVersion = null;

        await harness.Updates.CheckAsync();

        Assert.That(notifications.Attempts, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Check_ShowFailed_RetriesSameVersionAsync(bool throws) {
        notifications.Result = throws ? () => throw new InvalidOperationException("synthetic failure") : () => false;
        await harness.Updates.CheckAsync();
        int failedCount = notifications.Shown.Count;
        notifications.Result = () => true;

        await harness.Updates.CheckAsync();
        await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(failedCount, Is.Zero);
            Assert.That(notifications.Shown.Select(shown => shown.Title), Is.EqualTo(new[] { "有新版本 1.0.1" }));
        }
    }

    [Test]
    public async Task Check_FinishedWhileSkippingForCheck_StillNotifiesAsync() {
        InterruptedUpdateService updates = new(harness.Updates);
        using UpdateAvailableNotifier interrupted = new(
            updates,
            new TrayNotificationQueue(notifications, harness.Time),
            presenter
        );
        notifier.Dispose();
        await harness.Updates.CheckAsync();
        notifications.Shown.Clear();
        harness.Time.Advance(TimeSpan.FromSeconds(6));

        updates.CheckDuringNextShow();

        await UpdateHarness.WaitUntilAsync(() => notifications.Shown.Count == 1, "檢查結束後顯示通知");
    }

    [Test]
    public async Task Check_NewerVersion_NotifiesAgainAsync() {
        await harness.Updates.CheckAsync();
        harness.Engine.AvailableVersion = "1.0.2";
        harness.Time.Advance(TimeSpan.FromSeconds(6));

        await harness.Updates.CheckAsync();

        Assert.That(
            notifications.Shown.Select(shown => shown.Title),
            Is.EqualTo(new[] { "有新版本 1.0.1", "有新版本 1.0.2" })
        );
    }

    [Test]
    public async Task Click_UpdateNotification_OpensSettingsAsync() {
        await harness.Updates.CheckAsync();

        notifications.Click(notifications.Shown[0].Data);

        Assert.That(presenter.OpenedRoutes, Is.EqualTo(new[] { "/settings" }));
    }

    [TestCase("codex")]
    [TestCase(null)]
    public void Click_OtherNotification_IsIgnored(string? data) {
        notifications.Click(data);

        Assert.That(presenter.OpenedRoutes, Is.Empty);
    }

    [Test]
    public async Task Dispose_StopsNotifyingAndHandlingClicksAsync() {
        notifier.Dispose();

        await harness.Updates.CheckAsync();
        notifications.Click("update");

        using (Assert.EnterMultipleScope()) {
            Assert.That(notifications.Attempts, Is.Zero);
            Assert.That(presenter.OpenedRoutes, Is.Empty);
        }
    }
}
