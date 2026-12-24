using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Windows.Agy;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class WindowsAgyQuotaRepositoryTests {
    private string rootPath = null!;
    private JsonAgyQuotaRepository repository = null!;

    private string QuotaPath => Path.Combine(rootPath, "agy-quota", "quota.json");

    [SetUp]
    public void SetUp() {
        rootPath = Path.Combine(Path.GetTempPath(), "AiAccountManagerTests", Guid.NewGuid().ToString("N"));
        repository = new JsonAgyQuotaRepository(new AtomicFileStore(WindowsServiceCollectionExtensions.CreateDataDirectory(rootPath)));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(rootPath)) {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Test]
    public async Task SaveAndLoadAsync_RoundTripsView() {
        AgyQuotaSnapshot.View view = AgyTestData.CreateFreshView();

        IAgyQuotaRepository.SaveResult save = await repository.SaveAsync(view, null, CancellationToken.None);
        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        AgyQuotaSnapshot.View loadedView = loaded!.View!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(save.Saved, Is.True);
            Assert.That(save.Conflict, Is.False);
            Assert.That(loaded.Sha256, Is.EqualTo(save.Snapshot!.Sha256));
            Assert.That(loadedView.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(loadedView.LastAttemptAtUtc, Is.EqualTo(view.LastAttemptAtUtc));
            Assert.That(loadedView.Snapshot!.RetrievedAtUtc, Is.EqualTo(view.Snapshot!.RetrievedAtUtc));
            Assert.That(loadedView.Snapshot.Groups, Is.EqualTo(view.Snapshot.Groups));
            Assert.That(File.ReadAllText(QuotaPath), Does.Contain("\"fresh\""));
        }
    }

    [Test]
    public async Task SaveAndLoadAsync_ViewWithoutSnapshot_KeepsFailureState() {
        AgyQuotaSnapshot.View view = new(
            null,
            AgyQuotaSnapshot.RefreshStatus.Error,
            AgyTestData.Now,
            "目前無法查詢額度，請確認 agy 已登入後再刷新。",
            3,
            AgyTestData.Now.AddMinutes(4)
        );

        await repository.SaveAsync(view, null, CancellationToken.None);
        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        Assert.That(loaded!.View, Is.EqualTo(view));
    }

    [Test]
    public async Task LoadAsync_FileMissing_ReturnsNull() {
        Assert.That(await repository.LoadAsync(CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task LoadAsync_OversizedFile_ReturnsNullViewWithHash() {
        Directory.CreateDirectory(Path.GetDirectoryName(QuotaPath)!);
        await File.WriteAllTextAsync(QuotaPath, new string(' ', 1024 * 1024 + 1));

        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded!.View, Is.Null);
            Assert.That(loaded.Sha256, Is.Not.Empty);
        }
    }

    [TestCase("{ not json")]
    [TestCase("{\"schemaVersion\":1,\"view\":{\"status\":\"fresh\",\"failureCount\":0,\"extra\":true}}")]
    [TestCase("{\"schemaVersion\":2,\"view\":{\"status\":\"unknown\",\"failureCount\":0}}")]
    [TestCase("{\"schemaVersion\":1,\"view\":{\"status\":\"fresh\",\"failureCount\":0}}")]
    public async Task LoadAsync_InvalidContent_ReturnsNullViewWithHash(string content) {
        Directory.CreateDirectory(Path.GetDirectoryName(QuotaPath)!);
        await File.WriteAllTextAsync(QuotaPath, content);

        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded!.View, Is.Null);
            Assert.That(loaded.Sha256, Is.Not.Empty);
        }
    }

    [Test]
    public async Task LoadAsync_CompleteHandWrittenFile_ReturnsView() {
        await WriteQuotaFileAsync(CreateQuotaJson("{\"remainingPercent\":50,\"isFull\":false,\"resetsAtUtc\":null}"));

        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded!.View, Is.Not.Null);
            Assert.That(loaded.View!.Snapshot!.Groups[0].FiveHour.RemainingPercent, Is.EqualTo(50));
        }
    }

    [TestCase("{\"isFull\":false,\"resetsAtUtc\":null}")]
    [TestCase("{\"remainingPercent\":50,\"resetsAtUtc\":null}")]
    [TestCase("{\"remainingPercent\":50,\"isFull\":false}")]
    [TestCase("{}")]
    public async Task LoadAsync_WindowMissingRequiredField_ReturnsNullViewWithHash(string windowJson) {
        await WriteQuotaFileAsync(CreateQuotaJson(windowJson));

        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded!.View, Is.Null);
            Assert.That(loaded.Sha256, Is.Not.Empty);
        }
    }

    [Test]
    public async Task SaveAsync_AfterInvalidContent_OverwritesWithReportedHash() {
        Directory.CreateDirectory(Path.GetDirectoryName(QuotaPath)!);
        await File.WriteAllTextAsync(QuotaPath, "{ not json");
        IAgyQuotaRepository.Snapshot? corrupt = await repository.LoadAsync(CancellationToken.None);

        IAgyQuotaRepository.SaveResult save = await repository.SaveAsync(
            AgyTestData.CreateFreshView(),
            corrupt!.Sha256,
            CancellationToken.None
        );
        IAgyQuotaRepository.Snapshot? loaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(save.Saved, Is.True);
            Assert.That(loaded!.View, Is.Not.Null);
        }
    }

    [Test]
    public async Task SaveAsync_StaleHash_ReturnsConflictAndKeepsContent() {
        AgyQuotaSnapshot.View first = AgyTestData.CreateFreshView(10);
        AgyQuotaSnapshot.View second = AgyTestData.CreateFreshView(20);
        await repository.SaveAsync(first, null, CancellationToken.None);

        IAgyQuotaRepository.SaveResult conflict = await repository.SaveAsync(
            second,
            new string('a', 64),
            CancellationToken.None
        );
        IAgyQuotaRepository.Snapshot? stored = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(conflict.Saved, Is.False);
            Assert.That(conflict.Conflict, Is.True);
            Assert.That(stored!.View!.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(10));
        }
    }

    [Test]
    public async Task SaveAsync_ExistingFileWithoutExpectedHash_ReturnsConflict() {
        await repository.SaveAsync(AgyTestData.CreateFreshView(), null, CancellationToken.None);

        IAgyQuotaRepository.SaveResult result = await repository.SaveAsync(
            AgyTestData.CreateFreshView(),
            null,
            CancellationToken.None
        );

        Assert.That(result.Conflict, Is.True);
    }

    [Test]
    public async Task SaveAsync_MalformedExpectedHash_ThrowsArgumentException() {
        await Assert.ThrowsAsync<ArgumentException>(
            () => repository.SaveAsync(AgyTestData.CreateFreshView(), "not-a-hash", CancellationToken.None)
        );
    }

    [TestCaseSource(nameof(InvalidViews))]
    public async Task SaveAsync_InvalidView_ThrowsArgumentExceptionAndWritesNothing(AgyQuotaSnapshot.View view) {
        await Assert.ThrowsAsync<ArgumentException>(
            () => repository.SaveAsync(view, null, CancellationToken.None)
        );

        Assert.That(File.Exists(QuotaPath), Is.False);
    }

    public static IEnumerable<TestCaseData> InvalidViews() {
        AgyQuotaSnapshot snapshot = AgyTestData.CreateSnapshot();
        TimeSpan offset = TimeSpan.FromHours(8);
        AgyQuotaSnapshot.Window okWindow = new(50, false, null);

        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(null, AgyQuotaSnapshot.RefreshStatus.Fresh, AgyTestData.Now, null)
        ).SetName("FreshWithoutSnapshot");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(null, AgyQuotaSnapshot.RefreshStatus.Stale, AgyTestData.Now, null)
        ).SetName("StaleWithoutSnapshot");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(snapshot, AgyQuotaSnapshot.RefreshStatus.Refreshing, AgyTestData.Now, null)
        ).SetName("RefreshingStatus");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(snapshot, AgyQuotaSnapshot.RefreshStatus.Fresh, AgyTestData.Now, null, 31)
        ).SetName("FailureCountAboveLimit");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(snapshot, AgyQuotaSnapshot.RefreshStatus.Fresh, AgyTestData.Now, null, -1)
        ).SetName("NegativeFailureCount");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                snapshot,
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now.ToOffset(offset),
                null
            )
        ).SetName("LastAttemptNotUtc");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                snapshot,
                AgyQuotaSnapshot.RefreshStatus.Stale,
                AgyTestData.Now,
                null,
                1,
                AgyTestData.Now.AddMinutes(1).ToOffset(offset)
            )
        ).SetName("RetryAtNotUtc");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                snapshot,
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now,
                null,
                0,
                AgyTestData.Now.AddMinutes(1)
            )
        ).SetName("RetryAtOnFresh");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                snapshot,
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now,
                new string('x', 501)
            )
        ).SetName("MessageTooLong");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                new AgyQuotaSnapshot(AgyTestData.Now.ToOffset(offset), snapshot.Groups),
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now,
                null
            )
        ).SetName("RetrievedAtNotUtc");
        yield return new TestCaseData(
            CreateFreshViewWith(new AgyQuotaSnapshot.Group("G", new AgyQuotaSnapshot.Window(99, true, null), okWindow))
        ).SetName("FullWithNinetyNinePercent");
        yield return new TestCaseData(
            CreateFreshViewWith(new AgyQuotaSnapshot.Group("G", new AgyQuotaSnapshot.Window(100, false, null), okWindow))
        ).SetName("NotFullWithHundredPercent");
        yield return new TestCaseData(
            CreateFreshViewWith(new AgyQuotaSnapshot.Group("G", new AgyQuotaSnapshot.Window(101, false, null), okWindow))
        ).SetName("PercentAboveHundred");
        yield return new TestCaseData(
            CreateFreshViewWith(
                new AgyQuotaSnapshot.Group(
                    "G",
                    new AgyQuotaSnapshot.Window(50, false, AgyTestData.Now.ToOffset(offset)),
                    okWindow
                )
            )
        ).SetName("ResetNotUtc");
        yield return new TestCaseData(
            CreateFreshViewWith(new AgyQuotaSnapshot.Group(" ", okWindow, okWindow))
        ).SetName("BlankGroupName");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                new AgyQuotaSnapshot(AgyTestData.Now, []),
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now,
                null
            )
        ).SetName("NoGroups");
        yield return new TestCaseData(
            new AgyQuotaSnapshot.View(
                new AgyQuotaSnapshot(
                    AgyTestData.Now,
                    [new AgyQuotaSnapshot.Group("G", okWindow, okWindow), new AgyQuotaSnapshot.Group("G", okWindow, okWindow)]
                ),
                AgyQuotaSnapshot.RefreshStatus.Fresh,
                AgyTestData.Now,
                null
            )
        ).SetName("DuplicateGroupName");
    }

    private static string CreateQuotaJson(string fiveHourWindowJson) {
        const string FullWindow = "{\"remainingPercent\":100,\"isFull\":true,\"resetsAtUtc\":null}";
        return "{\"schemaVersion\":1,\"view\":{\"snapshot\":{\"retrievedAtUtc\":\"2026-12-05T12:00:00+00:00\","
            + "\"groups\":[{\"name\":\"Gemini Models\",\"fiveHour\":" + fiveHourWindowJson
            + ",\"weekly\":" + FullWindow + "}]},\"status\":\"fresh\","
            + "\"lastAttemptAtUtc\":\"2026-12-05T12:00:00+00:00\",\"message\":null,\"failureCount\":0,\"retryAtUtc\":null}}";
    }

    private async Task WriteQuotaFileAsync(string content) {
        Directory.CreateDirectory(Path.GetDirectoryName(QuotaPath)!);
        await File.WriteAllTextAsync(QuotaPath, content);
    }

    private static AgyQuotaSnapshot.View CreateFreshViewWith(AgyQuotaSnapshot.Group group) {
        return new AgyQuotaSnapshot.View(
            new AgyQuotaSnapshot(AgyTestData.Now, [group]),
            AgyQuotaSnapshot.RefreshStatus.Fresh,
            AgyTestData.Now,
            null
        );
    }
}
