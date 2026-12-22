using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Application.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 套用更新凍結來源期間，設定服務的保存與重新讀取行為。
/// </summary>
[TestFixture]
public sealed class SettingsServiceFeedFreezeTests {
    [Test]
    public async Task Reload_AfterFailureChangedFeedDuringHandoff_RejectsPublication() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        harness.Repository.FailLoad = true;
        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        Assert.That(harness.Settings.Settings, Is.Null);
        harness.Repository.FailLoad = false;
        await BeginApplyAsync(harness);
        await harness.WriteStoredSettingsAsync(current => current with { UpdateFeedUrl = UpdateHarness.FeedB });
        long version = harness.Settings.UpdateFeedVersion;

        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Settings.Settings, Is.Null);
            Assert.That(harness.Settings.UpdateFeedVersion, Is.EqualTo(version));
            Assert.That(harness.Settings.SettingsError, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public async Task Reload_AfterFailureUnchangedFeed_PublishesWithoutChangingVersion() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        harness.Repository.FailLoad = true;
        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        harness.Repository.FailLoad = false;
        long version = harness.Settings.UpdateFeedVersion;

        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Settings.Settings, Is.Not.Null);
            Assert.That(harness.Settings.Settings?.UpdateFeedUrl, Is.Null);
            Assert.That(harness.Settings.UpdateFeedVersion, Is.EqualTo(version));
            Assert.That(harness.Settings.SettingsError, Is.Null);
        }
    }

    [Test]
    public async Task Reload_ChangedFeedDuringHandoff_PreservesSnapshotAndVersion() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await BeginApplyAsync(harness);
        AppSettings? original = harness.Settings.Settings;
        long version = harness.Settings.UpdateFeedVersion;
        await harness.WriteStoredSettingsAsync(current => current with { UpdateFeedUrl = UpdateHarness.FeedB });
        int catalogLoads = harness.Catalog.LoadCount;
        int startupReads = harness.StartupReadCount;

        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Catalog.LoadCount, Is.EqualTo(catalogLoads + 1));
            Assert.That(harness.StartupReadCount, Is.EqualTo(startupReads + 1));
            Assert.That(harness.Settings.Settings, Is.SameAs(original));
            Assert.That(harness.Settings.UpdateFeedVersion, Is.EqualTo(version));
            Assert.That(harness.Settings.SettingsError, Is.EqualTo("正在套用更新，暫時無法載入變更後的更新來源。"));
        }
    }

    [Test]
    public async Task Reload_UnchangedFeedDuringHandoff_Succeeds() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await BeginApplyAsync(harness);
        long version = harness.Settings.UpdateFeedVersion;
        await harness.WriteStoredSettingsAsync(current => current with { QuotaRefreshIntervalMinutes = 15 });

        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Settings.Settings?.QuotaRefreshIntervalMinutes, Is.EqualTo(15));
            Assert.That(harness.Settings.UpdateFeedVersion, Is.EqualTo(version));
            Assert.That(harness.Settings.SettingsError, Is.Null);
        }
    }

    [Test]
    public async Task Save_ApplyHandoffFirst_RejectsBeforeRepositorySave() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await BeginApplyAsync(harness);

        bool saved = await harness.SaveFeedAsync(UpdateHarness.FeedB);

        using (Assert.EnterMultipleScope()) {
            Assert.That(saved, Is.False);
            Assert.That(harness.Repository.SaveStarted.Task.IsCompleted, Is.False);
        }
    }

    [Test]
    public async Task Save_FeedChangedDuringHandoff_RejectsWithoutPersisting() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await BeginApplyAsync(harness);

        bool saved = await harness.SaveFeedAsync(UpdateHarness.FeedB);
        string? error = harness.Settings.SettingsError;
        ISettingsRepository.Snapshot snapshot = await harness.Repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(saved, Is.False);
            Assert.That(error, Does.Contain("正在套用更新"));
            Assert.That(snapshot.Settings.UpdateFeedUrl, Is.EqualTo(UpdateHarness.FeedA));
        }
    }

    [Test]
    public async Task Save_UnchangedFeedDuringHandoff_Succeeds() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await BeginApplyAsync(harness);

        bool saved = await harness.Settings.UpdateAsync(
            current => current with { QuotaRefreshIntervalMinutes = 15 },
            CancellationToken.None
        );
        ISettingsRepository.Snapshot snapshot = await harness.Repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(saved, Is.True);
            Assert.That(snapshot.Settings.QuotaRefreshIntervalMinutes, Is.EqualTo(15));
        }
    }

    private static async Task BeginApplyAsync(UpdateHarness harness) {
        UpdateFeedApplyCoordinator coordinator = harness.Services.GetRequiredService<UpdateFeedApplyCoordinator>();
        using (await coordinator.EnterAsync(CancellationToken.None)) {
            coordinator.BeginApply();
        }
    }
}
