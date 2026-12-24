using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Tests.Updates;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class TrayNotificationSinkTests {
    private static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(6);

    private ManualTimeProvider time = null!;

    [SetUp]
    public void SetUp() => time = new ManualTimeProvider();

    [Test]
    public async Task SendAsync_ReplacementBalloon_ActivatesLatestProvider() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        await sink.SendAsync(new("one", "message", "test", "claude"), CancellationToken.None);
        time.Advance(DisplayDuration);
        await sink.SendAsync(new("two", "message", "test", "codex"), CancellationToken.None);
        tray.Click();

        Assert.That(activated, Is.EqualTo("codex"));
    }

    [Test]
    public async Task SendAsync_AgyProvider_ShowsBalloonAndClickActivatesAgy() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        bool sent = await sink.SendAsync(new("額度偏低", "Antigravity Gemini Models 5 小時額度剩 15%", "low-quota", "agy"), CancellationToken.None);
        tray.Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(sent, Is.True);
            Assert.That(tray.SentCount, Is.EqualTo(1));
            Assert.That(activated, Is.EqualTo("agy"));
        }
    }

    [Test]
    public async Task SendAsync_AgyNonActivatable_ShowsBalloonButClickDoesNotActivate() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        bool sent = await sink.SendAsync(new("title", "message", "test", "agy", false), CancellationToken.None);
        tray.Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(sent, Is.True);
            Assert.That(activated, Is.Null);
        }
    }

    [Test]
    public async Task SendAsync_UnknownProvider_DoesNotShowBalloon() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));

        bool sent = await sink.SendAsync(new NotificationRequest("title", "message", "test", "other"), CancellationToken.None);

        Assert.That(sent, Is.False);
        Assert.That(tray.SentCount, Is.Zero);
    }

    [Test]
    public async Task SendAsync_NonActivatableRequest_ShowsBalloonButClickDoesNotActivate() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        bool sent = await sink.SendAsync(new("額度偏低", "message", "low-quota", "codex", false), CancellationToken.None);
        tray.Click();

        using (Assert.EnterMultipleScope()) {
            Assert.That(sent, Is.True);
            Assert.That(tray.SentCount, Is.EqualTo(1));
            Assert.That(activated, Is.Null);
        }
    }

    [Test]
    public async Task SendAsync_NonActivatableAfterActivatable_ClickDoesNotActivate() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        await sink.SendAsync(new("one", "message", "test", "claude"), CancellationToken.None);
        time.Advance(DisplayDuration);
        await sink.SendAsync(new("two", "message", "test", "codex", false), CancellationToken.None);
        tray.Click();

        Assert.That(activated, Is.Null);
    }

    [Test]
    public async Task SendAsync_ActivatableAfterNonActivatable_ClickActivatesLatestProvider() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));
        string? activated = null;
        sink.Activated += provider => activated = provider;

        await sink.SendAsync(new("one", "message", "test", "codex", false), CancellationToken.None);
        time.Advance(DisplayDuration);
        await sink.SendAsync(new("two", "message", "test", "claude"), CancellationToken.None);
        tray.Click();

        Assert.That(activated, Is.EqualTo("claude"));
    }

    [Test]
    public async Task SendAsync_NonActivatableUnknownProvider_StillRejected() {
        FakeTray tray = new();
        using TrayNotificationSink sink = new(new TrayNotificationQueue(tray, time));

        bool sent = await sink.SendAsync(new("title", "message", "test", "other", false), CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(sent, Is.False);
            Assert.That(tray.SentCount, Is.Zero);
        }
    }

    private sealed class FakeTray : IUserNotificationService {
        private string? data;

        public event EventHandler<UserNotificationClickedEventArgs>? Clicked;

        public int SentCount { get; private set; }

        public bool TryShow(UserNotification notification) {
            data = notification.Data;
            SentCount++;
            return true;
        }

        public void Click() => Clicked?.Invoke(this, new UserNotificationClickedEventArgs(data));
    }
}
