using System.Text.Json.Nodes;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

[TestFixture]
public sealed class SettingsUpdateFeedProviderTests {
    [Test]
    public async Task NullFeedUsesDefaultUpdateSource() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();

        UpdateState state = await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.Phase, Is.EqualTo(UpdatePhase.Available));
            Assert.That(harness.Engine.CheckCount, Is.EqualTo(1));
            Assert.That(harness.Engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(UpdateFeedResolver.DefaultFeedUrl));
            Assert.That(harness.Engine.DownloadCount, Is.Zero);
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task ChangingAndClearingFeed_UsesSavedSource() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync("https://updates.example.test/custom");
        await harness.Updates.CheckAsync();
        string? first = harness.Engine.LastSource?.Location.AbsoluteUri;

        await harness.SaveFeedAsync(null);
        await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(first, Is.EqualTo("https://updates.example.test/custom"));
            Assert.That(harness.Engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(UpdateFeedResolver.DefaultFeedUrl));
        }
    }

    [TestCase("https://updates.example.test?channel=preview")]
    [TestCase("https://updates.example.test/Channel/Stable?channel=preview&path=%2Fbeta")]
    public async Task CheckKeepsCanonicalFeedPathAndQuery(string feedUrl) {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(feedUrl);

        await harness.Updates.CheckAsync();

        Assert.That(harness.Engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(new Uri(feedUrl).AbsoluteUri));
    }

    [TestCase("http://updates.example.test/feed")]
    [TestCase("https://user:secret@updates.example.test/feed")]
    [TestCase("relative/feed")]
    public async Task InvalidFeedDoesNotCallUpdateEngine(string feedUrl) {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(initialize: false);
        // 儲存庫拒絕寫入無效網址，直接改檔案模擬被人為修改的設定。
        JsonObject document = JsonNode.Parse(await File.ReadAllTextAsync(harness.SettingsPath))!.AsObject();
        document["updateFeedUrl"] = feedUrl;
        await File.WriteAllTextAsync(harness.SettingsPath, document.ToJsonString());
        await harness.Settings.InitializeAsync(CancellationToken.None);

        UpdateState state = await harness.Updates.CheckAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.Phase, Is.EqualTo(UpdatePhase.Failed));
            Assert.That(state.FailureKind, Is.EqualTo(UpdateFailureKind.Check));
            Assert.That(harness.Engine.CheckCount, Is.Zero);
        }
    }

    [Test]
    public async Task GetCustomFeedUrl_SettingsNotLoaded_Throws() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA, initialize: false);
        IUpdateFeedProvider provider = harness.Services.GetRequiredService<IUpdateFeedProvider>();

        Assert.That(provider.GetCustomFeedUrl, Throws.InvalidOperationException);
    }

    [TestCase(null, UpdateFeedResolver.DefaultFeedUrl)]
    [TestCase(UpdateHarness.FeedA, UpdateHarness.FeedA)]
    public async Task GetCustomFeedUrl_AfterContainerDisposed_StillReturnsSource(string? feedUrl, string expected) {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(feedUrl);
        IUpdateFeedProvider provider = harness.Services.GetRequiredService<IUpdateFeedProvider>();
        await harness.DisposeProviderAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(provider, Is.TypeOf<SettingsUpdateFeedProvider>());
            Assert.That(provider.GetCustomFeedUrl(), Is.EqualTo(expected));
        }
    }
}
