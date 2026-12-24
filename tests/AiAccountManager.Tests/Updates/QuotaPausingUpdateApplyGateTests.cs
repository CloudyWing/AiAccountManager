using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

[TestFixture]
public sealed class QuotaPausingUpdateApplyGateTests {
    [Test]
    public async Task Services_ApplyGate_IsQuotaPausingGate() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();

        Assert.That(harness.Services.GetRequiredService<IUpdateApplyGate>(), Is.TypeOf<QuotaPausingUpdateApplyGate>());
    }

    [Test]
    public async Task Apply_AccountOperationInProgress_PausesSchedulerAndAppliesOnce() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        IOperationLease operation = await harness.Coordinator.BeginOperationAsync();
        bool canApplyWhileBusy = harness.Updates.GetApplyAvailability().CanApply;

        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");
        int countWhileWaiting = harness.Engine.ApplyCount;
        await operation.DisposeAsync();
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(canApplyWhileBusy, Is.True);
            Assert.That(countWhileWaiting, Is.Zero);
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Started));
            Assert.That(harness.Engine.ApplyCount, Is.EqualTo(1));
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task Apply_OperationOutlastsTimeout_TimesOutAndStaysReady() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        await using IOperationLease operation = await harness.Coordinator.BeginOperationAsync();

        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");
        harness.Time.Advance(TimeSpan.FromSeconds(30));
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.TimedOut));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
            Assert.That(harness.Updates.State.Phase, Is.EqualTo(UpdatePhase.Ready));
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task Apply_CoordinatorStoppedAccepting_IsBlockedAndResumesScheduler() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        harness.Coordinator.StopAccepting();

        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Blocked));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task Apply_CanceledWhileWaiting_ReleasesFeedFreeze() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        await using IOperationLease operation = await harness.Coordinator.BeginOperationAsync();
        using CancellationTokenSource cancellation = new();

        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync(cancellation.Token);
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");
        await cancellation.CancelAsync();
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Cancelled));
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task Apply_EngineThrows_ReleasesFeedFreeze() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        harness.Engine.FailApply = true;

        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Failed));
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task Apply_SaveInProgressFirst_WaitsForPublicationAndRejects() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        harness.Repository.SaveGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> save = harness.SaveFeedAsync(UpdateHarness.FeedB);
        await harness.Repository.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        bool completedBeforeSave = apply.IsCompleted;
        harness.Repository.SaveGate.SetResult();

        using (Assert.EnterMultipleScope()) {
            Assert.That(completedBeforeSave, Is.False);
            Assert.That(await save.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(
                (await apply.WaitAsync(TimeSpan.FromSeconds(5))).Status,
                Is.EqualTo(UpdateApplyStatus.SourceChanged)
            );
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task Apply_FeedSavedFirst_RejectsOldDownload() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        bool saved = await harness.SaveFeedAsync(UpdateHarness.FeedB);

        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(saved, Is.True);
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task Apply_FeedChangedWhileWaitingForAccountOperation_RejectsOldDownload() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        IOperationLease operation = await harness.Coordinator.BeginOperationAsync();
        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");

        bool saved = await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await operation.DisposeAsync();
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(saved, Is.True);
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedA), Is.True);
        }
    }

    [Test]
    public async Task Apply_FeedReloadedWhileWaiting_RejectsOldDownload() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.DownloadUpdateAsync();
        IOperationLease operation = await harness.Coordinator.BeginOperationAsync();
        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");

        await harness.WriteStoredSettingsAsync(current => current with { UpdateFeedUrl = UpdateHarness.FeedB });
        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        await operation.DisposeAsync();
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Settings.Settings?.UpdateFeedUrl, Is.EqualTo(UpdateHarness.FeedB));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task Apply_ReloadedFeedChangedAfterLoadFailure_RejectsOldDownload() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        await harness.DownloadUpdateAsync();
        harness.Repository.FailLoad = true;
        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        harness.Repository.FailLoad = false;
        await harness.WriteStoredSettingsAsync(current => current with { UpdateFeedUrl = UpdateHarness.FeedB });

        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task EnterAsync_Granted_FreezesFeedUntilLeaseReleased() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        IUpdateApplyGate gate = harness.Services.GetRequiredService<IUpdateApplyGate>();
        string before = await File.ReadAllTextAsync(harness.SettingsPath);

        UpdateApplyGateResult result = await gate.EnterAsync(CancellationToken.None);
        bool pausedWhileHeld = harness.Scheduler.IsPaused;
        bool savedWhileHeld = await harness.SaveFeedAsync(UpdateHarness.FeedB);
        string during = await File.ReadAllTextAsync(harness.SettingsPath);
        await result.Lease!.DisposeAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.IsGranted, Is.True);
            Assert.That(pausedWhileHeld, Is.True);
            Assert.That(savedWhileHeld, Is.False);
            Assert.That(during, Is.EqualTo(before));
            Assert.That(harness.Scheduler.IsPaused, Is.False);
            Assert.That(harness.Coordinator.IsAccepting, Is.True);
            Assert.That(await harness.SaveFeedAsync(UpdateHarness.FeedB), Is.True);
        }
    }

    [Test]
    public async Task StopAndResumeAccepting_Busy_UpdatesAvailabilityImmediately() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        IUpdateApplyGate gate = harness.Services.GetRequiredService<IUpdateApplyGate>();
        await using IOperationLease operation = await harness.Coordinator.BeginOperationAsync();
        List<bool> availability = [];
        int busyChangedCount = 0;
        gate.AvailabilityChanged += (_, _) => availability.Add(gate.GetAvailability().CanApply);
        harness.Coordinator.BusyChanged += (_, _) => busyChangedCount++;

        harness.Coordinator.StopAccepting();
        harness.Coordinator.ResumeAccepting();

        using (Assert.EnterMultipleScope()) {
            Assert.That(availability, Is.EqualTo(new[] { false, true }));
            Assert.That(busyChangedCount, Is.Zero);
        }
    }
}
