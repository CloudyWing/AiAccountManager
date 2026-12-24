using System.Text.Json.Nodes;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

[TestFixture]
public sealed class SettingsUpdatePreferenceStoreTests {
    [Test]
    public async Task LoadDownloadMode_AfterSavingAutomatic_ReturnsManual() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        IUpdatePreferenceStore store = harness.Services.GetRequiredService<IUpdatePreferenceStore>();

        await store.SaveDownloadModeAsync(UpdateDownloadMode.Automatic, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(store, Is.TypeOf<SettingsUpdatePreferenceStore>());
            Assert.That(store.LoadDownloadMode(), Is.EqualTo(UpdateDownloadMode.Manual));
        }
    }

    [Test]
    public async Task LoadAutoCheckEnabled_SettingsWithoutProperty_ReturnsTrueAndKeepsOtherValuesAfterDisable() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA, initialize: false);
        JsonObject document = JsonNode.Parse(await File.ReadAllTextAsync(harness.SettingsPath))!.AsObject();
        Assert.That(document.Remove("autoCheckUpdates"), Is.True);
        await File.WriteAllTextAsync(harness.SettingsPath, document.ToJsonString());
        await harness.Settings.InitializeAsync(CancellationToken.None);
        IUpdatePreferenceStore store = harness.Services.GetRequiredService<IUpdatePreferenceStore>();
        bool before = store.LoadAutoCheckEnabled();

        await store.SaveAutoCheckEnabledAsync(false, CancellationToken.None);
        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(before, Is.True);
            Assert.That(store.LoadAutoCheckEnabled(), Is.False);
            Assert.That(harness.Settings.Settings?.UpdateFeedUrl, Is.EqualTo(UpdateHarness.FeedA));
        }
    }

    [Test]
    public async Task SaveAutoCheckEnabledAsync_FeedUnaffected() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        long version = harness.Settings.UpdateFeedVersion;

        await harness.Updates.SetAutoCheckEnabledAsync(false);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Settings.Settings?.AutoCheckUpdates, Is.False);
            Assert.That(harness.Settings.UpdateFeedVersion, Is.EqualTo(version));
        }
    }
}
