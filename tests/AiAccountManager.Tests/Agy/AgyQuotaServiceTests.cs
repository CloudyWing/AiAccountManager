using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class AgyQuotaServiceTests {
    private const string StdoutMarker = "STDOUT-MARKER-DO-NOT-LEAK";

    private AgyTestUsageClient client = null!;
    private AgyTestQuotaRepository repository = null!;
    private AgyTestClock clock = null!;
    private BusyCoordinator coordinator = null!;
    private AgyQuotaService service = null!;

    [SetUp]
    public void SetUp() {
        client = new AgyTestUsageClient();
        repository = new AgyTestQuotaRepository();
        clock = new AgyTestClock();
        coordinator = new BusyCoordinator();
        service = new AgyQuotaService(client, repository, coordinator, clock);
    }

    [Test]
    public async Task RefreshAsync_Success_ReturnsFreshAndSavesSnapshot() {
        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(view.Message, Is.Null);
            Assert.That(view.FailureCount, Is.Zero);
            Assert.That(view.RetryAtUtc, Is.Null);
            Assert.That(view.Snapshot!.Groups, Has.Count.EqualTo(2));
            Assert.That(view.Snapshot.RetrievedAtUtc, Is.EqualTo(clock.UtcNow));
            Assert.That(repository.SaveCallCount, Is.EqualTo(1));
            Assert.That(repository.StoredView!.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(service.GetCurrentView(), Is.EqualTo(view));
        }
    }

    [Test]
    public async Task RefreshAsync_NotInstalledWithoutSnapshot_ReturnsNotInstalledWithoutBackoff() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.NotInstalled, null));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.NotInstalled));
            Assert.That(view.Snapshot, Is.Null);
            Assert.That(view.FailureCount, Is.Zero);
            Assert.That(view.RetryAtUtc, Is.Null);
            Assert.That(view.Message, Is.EqualTo("找不到 agy CLI，請先安裝並登入後再刷新。"));
        }
    }

    [Test]
    public async Task RefreshAsync_FailedAfterSuccess_KeepsSnapshotAndSchedulesBackoff() {
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Failed, null));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(view.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(86));
            Assert.That(view.FailureCount, Is.EqualTo(1));
            Assert.That(view.RetryAtUtc, Is.GreaterThanOrEqualTo(clock.UtcNow + TimeSpan.FromMinutes(0.8)));
            Assert.That(view.RetryAtUtc, Is.LessThanOrEqualTo(clock.UtcNow + TimeSpan.FromMinutes(1.2)));
            Assert.That(view.Message, Does.StartWith("目前無法查詢額度，請確認 agy 已登入後再刷新。"));
            Assert.That(view.Message, Does.EndWith("顯示的是上次成功的結果。"));
        }
    }

    [Test]
    public async Task RefreshAsync_FailedWithoutSnapshot_ReturnsError() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Failed, null));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.Snapshot, Is.Null);
            Assert.That(view.Message, Is.EqualTo("目前無法查詢額度，請確認 agy 已登入後再刷新。"));
        }
    }

    [Test]
    public async Task RefreshAsync_SevenConsecutiveFailures_CapsBackoffAtThirtySixMinutes() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Failed, null));
        AgyQuotaSnapshot.View view = null!;

        for (int index = 0; index < 7; index++) {
            view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        }

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.FailureCount, Is.EqualTo(7));
            Assert.That(view.RetryAtUtc, Is.LessThanOrEqualTo(clock.UtcNow + TimeSpan.FromMinutes(36)));
            Assert.That(view.RetryAtUtc, Is.GreaterThanOrEqualTo(clock.UtcNow + TimeSpan.FromMinutes(24)));
        }
    }

    [Test]
    public async Task RefreshAsync_FailureCountIsCappedAtThirty() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Failed, null));
        AgyQuotaSnapshot.View view = null!;

        for (int index = 0; index < 32; index++) {
            view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        }

        Assert.That(view.FailureCount, Is.EqualTo(30));
        Assert.That(repository.StoredView!.FailureCount, Is.EqualTo(30));
    }

    [Test]
    public async Task RefreshAsync_TimedOut_ReportsTimeoutMessage() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.TimedOut, null));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.Message, Is.EqualTo("額度查詢逾時，請稍後再試。"));
            Assert.That(view.FailureCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task RefreshAsync_ClientThrows_TreatedAsFailure() {
        client.Handler = _ => throw new InvalidOperationException(StdoutMarker);

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.FailureCount, Is.EqualTo(1));
            Assert.That(view.Message, Does.Not.Contain(StdoutMarker));
        }
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("not json " + StdoutMarker)]
    [TestCase("{\"status\":\"SUCCESS\",\"command\":{\"data\":{\"groups\":[]}}} " + StdoutMarker)]
    public async Task RefreshAsync_UnrecognizedOutput_ReturnsIncompleteWithoutLeakingOutput(string output) {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Success, output));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Incomplete));
            Assert.That(view.Message, Is.EqualTo("額度資料格式無法辨識，請稍後再試。"));
            Assert.That(view.Message, Does.Not.Contain(StdoutMarker));
            Assert.That(view.FailureCount, Is.EqualTo(1));
            Assert.That(view.RetryAtUtc, Is.Not.Null);
        }
    }

    [Test]
    public async Task RefreshAsync_IncompleteAfterSuccess_KeepsSnapshotWithIncompleteStatus() {
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-missing-weekly.json")));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Incomplete));
            Assert.That(view.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(86));
        }
    }

    [Test]
    public async Task RefreshAsync_CliReportedFailure_TreatedAsFailed() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-status-failed.json")));

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.Message, Is.EqualTo("目前無法查詢額度，請確認 agy 已登入後再刷新。"));
            Assert.That(view.FailureCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task RefreshAsync_ScheduledBeforeRetryTime_SkipsQueryAndKeepsView() {
        AgyQuotaSnapshot.View backedOff = new(
            AgyTestData.CreateSnapshot(),
            AgyQuotaSnapshot.RefreshStatus.Stale,
            clock.UtcNow,
            "目前無法查詢額度，請確認 agy 已登入後再刷新。顯示的是上次成功的結果。",
            2,
            clock.UtcNow + TimeSpan.FromMinutes(10)
        );
        repository.Seed(backedOff);

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(client.CallCount, Is.Zero);
            Assert.That(repository.SaveCallCount, Is.Zero);
            Assert.That(view, Is.EqualTo(backedOff));
            Assert.That(service.GetCurrentView(), Is.EqualTo(backedOff));
        }
    }

    [Test]
    public async Task RefreshAsync_ScheduledInBackoffAfterSaveFailureWithFileUnchanged_KeepsFailureView() {
        repository.Seed(CreateBackedOffView(10));
        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        AgyQuotaSnapshot.View scheduled = await service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None);
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            Assert.That(client.CallCount, Is.EqualTo(1), "排程刷新落在退避期間時不得重新查詢。");
            Assert.That(repository.SaveCallCount, Is.EqualTo(1));
            Assert.That(scheduled, Is.EqualTo(failed));
            Assert.That(reloaded, Is.EqualTo(failed));
            Assert.That(service.GetCurrentView(), Is.EqualTo(failed));
            Assert.That(changes, Is.Zero);
        }
    }

    [Test]
    public async Task RefreshAsync_ScheduledInBackoffAfterSaveFailureWithUnknownBaselineAndFileUnchanged_KeepsFailureView() {
        repository.Seed(CreateBackedOffView(10));
        repository.ThrowOnSave = true;
        client.Handler = _ => {
            // 發佈失敗 view 時重讀雜湊失敗，記錄尚無基準。
            repository.ThrowOnLoad = true;
            return Task.FromResult(
                new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"))
            );
        };
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        repository.ThrowOnLoad = false;

        AgyQuotaSnapshot.View scheduled = await service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None);
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(client.CallCount, Is.EqualTo(1));
            Assert.That(scheduled, Is.EqualTo(failed));
            Assert.That(reloaded, Is.EqualTo(failed));
            Assert.That(service.GetCurrentView(), Is.EqualTo(failed));
        }
    }

    [Test]
    public async Task RefreshAsync_ScheduledInBackoffAfterSaveFailureWithFileRewritten_ShowsStoredFile() {
        repository.Seed(CreateBackedOffView(10));
        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View external = CreateBackedOffView(10) with { Snapshot = AgyTestData.CreateSnapshot(55) };
        repository.Seed(external);

        AgyQuotaSnapshot.View scheduled = await service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None);
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            Assert.That(client.CallCount, Is.EqualTo(1));
            Assert.That(scheduled, Is.EqualTo(external));
            Assert.That(reloaded, Is.EqualTo(external));
            Assert.That(service.GetCurrentView(), Is.EqualTo(external));
        }
    }

    [Test]
    public async Task RefreshAsync_ManualBeforeRetryTime_BypassesBackoff() {
        repository.Seed(CreateBackedOffView(10));

        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        Assert.That(client.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task RefreshAsync_ScheduledAfterRetryTime_QueriesAgain() {
        repository.Seed(CreateBackedOffView(10));
        clock.UtcNow += TimeSpan.FromMinutes(11);

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(client.CallCount, Is.EqualTo(1));
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(view.FailureCount, Is.Zero);
            Assert.That(view.RetryAtUtc, Is.Null);
        }
    }

    [Test]
    public async Task RefreshAsync_SuccessAfterFailures_ResetsFailureCount() {
        client.Returns(new AgyUsageResult(AgyUsageOutcome.Failed, null));
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        client.Handler = _ => Task.FromResult(
            new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"))
        );

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        Assert.That(view.FailureCount, Is.Zero);
        Assert.That(repository.StoredView!.FailureCount, Is.Zero);
    }

    [Test]
    public async Task RefreshAsync_SaveConflict_ReportsStaleWithLatestSavedData() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ConflictOnNextSave = true;

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(view.Message, Is.EqualTo("額度資料已在其他作業中更新，顯示最新保存的資料。"));
            Assert.That(view.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
        }
    }

    [Test]
    public async Task RefreshAsync_SaveFailsWithPreviousSnapshot_ReportsStale() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(view.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
        }
    }

    [Test]
    public async Task RefreshAsync_SaveFailsAfterNewerQuery_ShowsLastSavedSnapshotNotUnsavedResult() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(view.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
            Assert.That(view.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            Assert.That(service.GetCurrentView()!.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
            Assert.That(repository.StoredView!.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
        }
    }

    [Test]
    public async Task RefreshAsync_SaveFailsWithoutSavedSnapshot_ReturnsErrorWithoutUnsavedResult() {
        repository.ThrowOnSave = true;

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.Snapshot, Is.Null);
            Assert.That(view.Message, Is.EqualTo("無法保存額度查詢結果，目前沒有可顯示的額度。"));
            Assert.That(view.Message, Does.Not.Contain("上次成功"));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RefreshAsync_SaveConflictWithoutLatestSnapshot_ReturnsErrorWithoutUnsavedResult(bool corruptStoredFile) {
        if (corruptStoredFile) {
            repository.SeedCorrupt();
        }

        repository.ConflictOnNextSave = true;

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(view.Snapshot, Is.Null);
            Assert.That(view.Message, Is.EqualTo("額度資料已在其他作業中更新，目前沒有可顯示的額度，請重新整理。"));
            Assert.That(view.Message, Does.Not.Contain("顯示最新保存的資料"));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailure_KeepsFailureViewWhileStoredFileUnchanged() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(reloaded, Is.EqualTo(failed));
            Assert.That(reloaded.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(reloaded.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            Assert.That(reloaded.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
            Assert.That(service.GetCurrentView(), Is.EqualTo(failed));
            Assert.That(changes, Is.Zero);
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailureAndExternalRewrite_ReturnsStoredFileAndRaisesStateChanged() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View external = AgyTestData.CreateFreshView(55);
        repository.Seed(external);
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);
        AgyQuotaSnapshot.View reloadedAgain = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(reloaded, Is.EqualTo(external));
            Assert.That(reloaded.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(reloaded.Message, Is.Null);
            Assert.That(reloadedAgain, Is.EqualTo(external));
            Assert.That(service.GetCurrentView(), Is.EqualTo(external));
            Assert.That(changes, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailureWithFileRewrittenBeforePublish_KeepsFailureViewUntilNextChange() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        client.Handler = _ => {
            // 刷新開始讀到 A 之後、保存失敗之前，檔案被其他作業改寫為 B。
            repository.Seed(AgyTestData.CreateFreshView(55));
            return Task.FromResult(
                new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"))
            );
        };
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        AgyQuotaSnapshot.View first = await service.GetViewAsync(CancellationToken.None);
        int changesAfterFirst = changes;
        AgyQuotaSnapshot.View third = AgyTestData.CreateFreshView(40);
        repository.Seed(third);
        AgyQuotaSnapshot.View second = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(failed.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
            Assert.That(first, Is.EqualTo(failed));
            Assert.That(changesAfterFirst, Is.Zero);
            Assert.That(second, Is.EqualTo(third));
            Assert.That(changes, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailureWhenRereadFailsAndFileUnchanged_KeepsFailureView() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        client.Handler = _ => {
            repository.ThrowOnLoad = true;
            return Task.FromResult(
                new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"))
            );
        };
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        repository.ThrowOnLoad = false;

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);
        AgyQuotaSnapshot.View reloadedAgain = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(reloaded, Is.EqualTo(failed));
            Assert.That(reloadedAgain, Is.EqualTo(failed));
            Assert.That(service.GetCurrentView(), Is.EqualTo(failed));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailureWhenRereadFailsAndFileRewrittenDuringRefresh_KeepsFailureViewUntilNextChange() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        client.Handler = _ => {
            // 刷新開始讀到 A 之後，檔案被其他作業改寫為 B，之後重讀雜湊失敗，沒有發佈當下的雜湊可記錄。
            repository.Seed(AgyTestData.CreateFreshView(55));
            repository.ThrowOnLoad = true;
            return Task.FromResult(
                new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"))
            );
        };
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        // 讀取仍然失敗：例外傳給呼叫端，畫面維持失敗 view。
        await Assert.CatchAsync<IOException>(() => service.GetViewAsync(CancellationToken.None));
        AgyQuotaSnapshot.View whileLoadFails = service.GetCurrentView()!;
        repository.ThrowOnLoad = false;
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        // 第一次成功讀取以 B 的雜湊建立基準，失敗 view 不因 B 與刷新開始時的 A 不同而消失。
        AgyQuotaSnapshot.View baselineRead = await service.GetViewAsync(CancellationToken.None);
        AgyQuotaSnapshot.View sameFileRead = await service.GetViewAsync(CancellationToken.None);
        int changesBeforeRewrite = changes;
        AgyQuotaSnapshot.View third = AgyTestData.CreateFreshView(40);
        repository.Seed(third);
        AgyQuotaSnapshot.View afterRewrite = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(failed.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
            Assert.That(whileLoadFails, Is.EqualTo(failed));
            Assert.That(baselineRead, Is.EqualTo(failed));
            Assert.That(sameFileRead, Is.EqualTo(failed));
            Assert.That(changesBeforeRewrite, Is.Zero);
            Assert.That(afterRewrite, Is.EqualTo(third));
            Assert.That(afterRewrite.Message, Is.Null);
            Assert.That(changes, Is.EqualTo(1));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetViewAsync_AfterSaveFailureWithWriteAfterReread_FollowsStoredFileChange(
        bool externalWriteAfterReread
    ) {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View external = AgyTestData.CreateFreshView(55);
        // 第 1 次讀取是刷新開始，第 2 次是保存失敗後重讀雜湊；外部寫入發生在重讀之後、失敗 view 發佈之前。
        repository.AfterLoad = count => {
            if (count == 2 && externalWriteAfterReread) {
                repository.Seed(external);
            }
        };
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(failed.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            if (externalWriteAfterReread) {
                // 寫入發生在失敗之後，保存檔確實變動了，失敗提示依規格隨之消失。
                Assert.That(reloaded, Is.EqualTo(external));
                Assert.That(reloaded.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
                Assert.That(reloaded.Message, Is.Null);
            } else {
                Assert.That(reloaded, Is.EqualTo(failed));
                Assert.That(reloaded.Message, Is.EqualTo("無法保存額度查詢結果，顯示的是上次成功的結果。"));
            }
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveConflict_KeepsFailureViewWhileStoredFileUnchanged() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ConflictOnNextSave = true;
        AgyQuotaSnapshot.View conflicted = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(conflicted.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(reloaded, Is.EqualTo(conflicted));
            Assert.That(reloaded.Message, Is.EqualTo("額度資料已在其他作業中更新，顯示最新保存的資料。"));
            Assert.That(reloaded.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(70));
        }
    }

    [Test]
    public async Task RefreshAsync_SaveConflictWithConcurrentRewrite_ShowsLatestSavedDataAndRecordsRereadHash() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        // 刷新開始時讀到 70；保存回報衝突時，保存檔已被其他作業改寫為 55，雜湊與刷新開始時不同。
        repository.RewriteOnConflict = AgyTestData.CreateFreshView(55);
        repository.ConflictOnNextSave = true;

        AgyQuotaSnapshot.View conflicted = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);
        AgyQuotaSnapshot.View third = AgyTestData.CreateFreshView(40);
        repository.Seed(third);
        AgyQuotaSnapshot.View afterRewrite = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(conflicted.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Stale));
            Assert.That(conflicted.Message, Is.EqualTo("額度資料已在其他作業中更新，顯示最新保存的資料。"));
            Assert.That(conflicted.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(55));
            // 記錄的是衝突重讀的雜湊：保存檔沒有再變動時，衝突提示持續；記成刷新開始時的雜湊則會被保存檔蓋掉。
            Assert.That(reloaded, Is.EqualTo(conflicted));
            Assert.That(afterRewrite, Is.EqualTo(third));
            Assert.That(client.CallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveConflictAndExternalRewrite_ReturnsStoredFile() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ConflictOnNextSave = true;
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View external = AgyTestData.CreateFreshView(55);
        repository.Seed(external);

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        Assert.That(reloaded, Is.EqualTo(external));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GetViewAsync_AfterSaveFailureWithoutSnapshot_KeepsErrorViewWhileStoredFileUnchanged(
        bool corruptStoredFile
    ) {
        if (corruptStoredFile) {
            repository.SeedCorrupt();
        }

        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(failed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Error));
            Assert.That(reloaded, Is.EqualTo(failed));
            Assert.That(reloaded.Snapshot, Is.Null);
            Assert.That(reloaded.Message, Is.EqualTo("無法保存額度查詢結果，目前沒有可顯示的額度。"));
        }
    }

    [Test]
    public async Task GetViewAsync_AfterSaveFailureWithoutSnapshotAndFileCreated_ReturnsStoredFile() {
        repository.ThrowOnSave = true;
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View external = AgyTestData.CreateFreshView(55);
        repository.Seed(external);

        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        Assert.That(reloaded, Is.EqualTo(external));
    }

    [Test]
    public async Task RefreshAsync_SuccessAfterSaveFailure_ReturnsFreshAndStaysFreshOnReload() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        repository.ThrowOnSave = false;

        AgyQuotaSnapshot.View refreshed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(refreshed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(refreshed.Message, Is.Null);
            Assert.That(reloaded, Is.EqualTo(refreshed));
            Assert.That(repository.StoredView, Is.EqualTo(refreshed));
        }
    }

    [Test]
    public async Task RefreshAsync_CancelledAfterSaveFailure_RestoresFailureViewAndKeepsItOnReload() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        AgyQuotaSnapshot.View failed = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Handler = async token => {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        };
        using CancellationTokenSource cancellation = new();

        Task<AgyQuotaSnapshot.View> refresh = service.RefreshAsync(AgyRefreshTrigger.Manual, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.CatchAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
        AgyQuotaSnapshot.View restored = service.GetCurrentView()!;
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(restored, Is.EqualTo(failed));
            Assert.That(reloaded, Is.EqualTo(failed));
        }
    }

    [Test]
    public async Task GetViewAsync_DuringRefreshAfterSaveFailure_DoesNotRestoreFailureViewOverRefreshing() {
        repository.Seed(AgyTestData.CreateFreshView(70));
        repository.ThrowOnSave = true;
        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        repository.ThrowOnSave = false;
        client.Handler = async _ => {
            started.TrySetResult();
            await release.Task;
            return new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"));
        };

        Task<AgyQuotaSnapshot.View> refresh = service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AgyQuotaSnapshot.View during = await service.GetViewAsync(CancellationToken.None);
        release.SetResult();
        AgyQuotaSnapshot.View refreshed = await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(during.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Refreshing));
            Assert.That(refreshed.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
        }
    }

    [Test]
    public async Task RefreshAsync_CorruptStoredFile_IsOverwrittenByNextSuccess() {
        repository.SeedCorrupt();

        AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(repository.SaveCallCount, Is.EqualTo(1));
            Assert.That(repository.StoredView!.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
        }
    }

    [Test]
    public async Task RefreshAsync_TokenAlreadyCancelled_ThrowsOperationCanceled() {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(
            () => service.RefreshAsync(AgyRefreshTrigger.Manual, cancellation.Token)
        );
        Assert.That(client.CallCount, Is.Zero);
    }

    [Test]
    public async Task RefreshAsync_CancelledDuringQuery_ThrowsAndRestoresViewBeforeRefreshWithoutCountingFailure() {
        AgyQuotaSnapshot.View beforeRefresh = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Handler = async token => {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        };
        using CancellationTokenSource cancellation = new();

        Task<AgyQuotaSnapshot.View> refresh = service.RefreshAsync(AgyRefreshTrigger.Manual, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.CatchAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
        AgyQuotaSnapshot.View view = service.GetCurrentView()!;

        using (Assert.EnterMultipleScope()) {
            Assert.That(view, Is.EqualTo(beforeRefresh));
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(view.Message, Is.Null);
            Assert.That(view.FailureCount, Is.Zero);
            Assert.That(view.RetryAtUtc, Is.Null);
            Assert.That(repository.SaveCallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task RefreshAsync_CancelledDuringQueryWithStoredFresh_ThrowsAndRestoresStoredViewWithoutSaving() {
        AgyQuotaSnapshot.View stored = AgyTestData.CreateFreshView(70);
        repository.Seed(stored);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Handler = async token => {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        };
        List<AgyQuotaSnapshot.RefreshStatus?> observed = [];
        service.StateChanged += (_, _) => observed.Add(service.GetCurrentView()?.Status);
        using CancellationTokenSource cancellation = new();

        Task<AgyQuotaSnapshot.View> refresh = service.RefreshAsync(AgyRefreshTrigger.Manual, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.CatchAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
        AgyQuotaSnapshot.View reloaded = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(service.GetCurrentView(), Is.EqualTo(stored));
            Assert.That(reloaded, Is.EqualTo(stored));
            Assert.That(repository.StoredView, Is.EqualTo(stored));
            Assert.That(repository.SaveCallCount, Is.Zero);
            Assert.That(
                observed,
                Is.EqualTo(new AgyQuotaSnapshot.RefreshStatus?[] {
                    AgyQuotaSnapshot.RefreshStatus.Refreshing,
                    AgyQuotaSnapshot.RefreshStatus.Fresh
                })
            );
        }
    }

    [Test]
    public async Task RefreshAsync_CancelledBeforeSave_ThrowsAndRestoresStoredViewWithoutSaving() {
        AgyQuotaSnapshot.View stored = AgyTestData.CreateFreshView(70);
        repository.Seed(stored);
        using CancellationTokenSource cancellation = new();
        client.Handler = async _ => {
            await cancellation.CancelAsync();
            return new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"));
        };

        await Assert.CatchAsync<OperationCanceledException>(
            () => service.RefreshAsync(AgyRefreshTrigger.Manual, cancellation.Token)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(service.GetCurrentView(), Is.EqualTo(stored));
            Assert.That(repository.SaveCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task RefreshAsync_ConcurrentCalls_DoNotOverlapClientCalls() {
        client.Handler = async token => {
            await Task.Delay(100, token);
            return new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json"));
        };

        await Task.WhenAll(
            service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None),
            service.RefreshAsync(AgyRefreshTrigger.Scheduled, CancellationToken.None),
            service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(client.MaxConcurrent, Is.EqualTo(1));
            Assert.That(client.CallCount, Is.EqualTo(3));
        }
    }

    [Test]
    public async Task RefreshAsync_WhileUpdateApplyReserved_WaitsUntilReleased() {
        IAsyncDisposable updateLease = await coordinator.AcquireExclusiveAsync(CancellationToken.None);

        Task<AgyQuotaSnapshot.View> refresh = service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        await Task.Delay(200);
        bool completedWhileReserved = refresh.IsCompleted;
        int callsWhileReserved = client.CallCount;
        await updateLease.DisposeAsync();
        AgyQuotaSnapshot.View view = await refresh.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(completedWhileReserved, Is.False);
            Assert.That(callsWhileReserved, Is.Zero);
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
        }
    }

    [Test]
    public async Task RefreshAsync_RaisesStateChangedForRefreshingAndResult() {
        List<AgyQuotaSnapshot.RefreshStatus?> observed = [];
        service.StateChanged += (_, _) => observed.Add(service.GetCurrentView()?.Status);

        await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

        Assert.That(
            observed,
            Is.EqualTo(new AgyQuotaSnapshot.RefreshStatus?[] {
                AgyQuotaSnapshot.RefreshStatus.Refreshing,
                AgyQuotaSnapshot.RefreshStatus.Fresh
            })
        );
    }

    [Test]
    public async Task RefreshAsync_StatusMessagesNeverContainClientOutput() {
        AgyUsageResult[] results = [
            new(AgyUsageOutcome.Success, StdoutMarker),
            new(AgyUsageOutcome.Failed, StdoutMarker),
            new(AgyUsageOutcome.TimedOut, StdoutMarker),
            new(AgyUsageOutcome.NotInstalled, StdoutMarker)
        ];

        foreach (AgyUsageResult result in results) {
            client.Returns(result);
            AgyQuotaSnapshot.View view = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);

            Assert.That(view.Message, Does.Not.Contain(StdoutMarker));
        }
    }

    [Test]
    public async Task GetViewAsync_NoStoredFile_ReturnsUnknownWithGuidance() {
        AgyQuotaSnapshot.View view = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Unknown));
            Assert.That(view.Snapshot, Is.Null);
            Assert.That(view.Message, Is.EqualTo("尚未查詢額度。"));
            Assert.That(client.CallCount, Is.Zero);
        }
    }

    [Test]
    public async Task GetViewAsync_CorruptStoredFile_ReturnsUnknownWithFixedMessage() {
        repository.SeedCorrupt();

        AgyQuotaSnapshot.View view = await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(view.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Unknown));
            Assert.That(view.Message, Is.EqualTo("先前保存的額度資料無法讀取，請重新整理。"));
        }
    }

    [Test]
    public async Task GetViewAsync_StoredView_ReturnsItAndRaisesStateChangedOnlyOnChange() {
        repository.Seed(AgyTestData.CreateFreshView());
        int changes = 0;
        service.StateChanged += (_, _) => changes++;

        AgyQuotaSnapshot.View first = await service.GetViewAsync(CancellationToken.None);
        await service.GetViewAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
            Assert.That(first.Snapshot!.Groups[0].Weekly.RemainingPercent, Is.EqualTo(86));
            Assert.That(changes, Is.EqualTo(1));
        }
    }

    private AgyQuotaSnapshot.View CreateBackedOffView(int retryInMinutes) {
        return new AgyQuotaSnapshot.View(
            AgyTestData.CreateSnapshot(),
            AgyQuotaSnapshot.RefreshStatus.Stale,
            clock.UtcNow,
            "目前無法查詢額度，請確認 agy 已登入後再刷新。顯示的是上次成功的結果。",
            2,
            clock.UtcNow + TimeSpan.FromMinutes(retryInMinutes)
        );
    }
}
