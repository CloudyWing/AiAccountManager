using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

[TestFixture]
public sealed class UpdateFeedChangeHandlerTests {
    [Test]
    public async Task FeedChangedWhileAvailable_RejectsOldDownloadThenRechecksNewSource() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.Updates.CheckAsync();
        await harness.SaveFeedAsync(UpdateHarness.FeedB);

        UpdateState rejected = await harness.Updates.DownloadAsync();
        int downloads = harness.Engine.DownloadCount;
        StartHandler(harness);
        await harness.SaveFeedAsync(UpdateHarness.FeedA);
        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedA);

        using (Assert.EnterMultipleScope()) {
            Assert.That(rejected.Phase, Is.EqualTo(UpdatePhase.Failed));
            Assert.That(rejected.FailureKind, Is.EqualTo(UpdateFailureKind.Download));
            Assert.That(downloads, Is.Zero);
        }
    }

    [Test]
    public async Task FeedChangeAfterDownloadRequiresNewCheckBeforeApply() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync("https://updates.example.test/old");
        await harness.DownloadUpdateAsync();
        await harness.WriteStoredSettingsAsync(current => current with { UpdateFeedUrl = "https://updates.example.test/new" });
        await harness.Settings.RetryLoadAsync(CancellationToken.None);

        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task FeedChangedWhileReady_RechecksAndLeavesReadyWhenNoNewerVersion() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        await harness.DownloadUpdateAsync();
        harness.Engine.AvailableVersion = null;

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.UpToDate, "已是最新版");

        Assert.That(harness.Engine.ApplyCount, Is.Zero);
    }

    [Test]
    public async Task FeedChangesAwayAndBack_AppliesOnlyWithLastCheckedSourceEqualToCurrent() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        await harness.DownloadUpdateAsync();
        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        await harness.SaveFeedAsync(UpdateHarness.FeedA);
        await WaitForCheckAsync(harness, 3, UpdateHarness.FeedA);
        await harness.Updates.DownloadAsync();

        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Started));
            Assert.That(harness.Engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(UpdateHarness.FeedA));
        }
    }

    [Test]
    public async Task CancelingDownloadDoesNotPermitApply() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        await harness.Updates.CheckAsync();
        harness.Engine.DownloadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<UpdateState> download = harness.Updates.DownloadAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Engine.DownloadCount == 1, "下載開始");

        harness.Updates.CancelDownload();
        UpdateState canceled = await download.WaitAsync(TimeSpan.FromSeconds(5));
        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(canceled.Phase, Is.Not.EqualTo(UpdatePhase.Ready));
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.NotReady));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task FeedChangedWhileChecking_RechecksAfterCheckCompletes() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Engine.CheckGate = gate;
        Task<UpdateState> check = harness.Updates.CheckAsync();

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        harness.Engine.CheckGate = null;
        gate.SetResult();
        await check;

        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
    }

    [Test]
    public async Task FeedChangedWhileDownloading_RechecksAfterDownloadCompletes() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        await harness.Updates.CheckAsync();
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Engine.DownloadGate = gate;
        Task<UpdateState> download = harness.Updates.DownloadAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Engine.DownloadCount == 1, "下載開始");

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        int checksWhileDownloading = harness.Engine.CheckCount;
        gate.SetResult();
        await download;

        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        Assert.That(checksWhileDownloading, Is.EqualTo(1));
    }

    [Test]
    public async Task FeedChangedWhileApplying_RechecksAfterApplyEnds() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        await harness.DownloadUpdateAsync();
        await using var operation = await harness.Coordinator.BeginOperationAsync();
        Task<UpdateApplyResult> apply = harness.Updates.ApplyAndRestartAsync();
        await UpdateHarness.WaitUntilAsync(() => harness.Scheduler.IsPaused, "額度排程暫停");

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        int checksWhileApplying = harness.Engine.CheckCount;
        await operation.DisposeAsync();
        UpdateApplyResult result = await apply.WaitAsync(TimeSpan.FromSeconds(5));

        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        using (Assert.EnterMultipleScope()) {
            Assert.That(checksWhileApplying, Is.EqualTo(1));
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.SourceChanged));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
        }
    }

    [Test]
    public async Task FeedChangedWhileOperationLockHeld_RetriesAfterOneSecond() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        using ManualResetEventSlim release = new();
        Task<UpdateState> check = HoldLockAfterCheck(harness, release);
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.UpToDate, "檢查完成");

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await UpdateHarness.WaitUntilAsync(() => harness.Time.HasPendingTimer(TimeSpan.FromSeconds(1)), "等待重試");
        int checksBeforeRetry = harness.Engine.CheckCount;
        release.Set();
        await check.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Time.Advance(TimeSpan.FromSeconds(1));

        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        Assert.That(checksBeforeRetry, Is.EqualTo(1));
    }

    [Test]
    public async Task FeedChangedWhileOperationLockHeld_GivesUpAfterFiveRetries() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        StartHandler(harness);
        using ManualResetEventSlim release = new();
        Task<UpdateState> check = HoldLockAfterCheck(harness, release);
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.UpToDate, "檢查完成");
        await harness.SaveFeedAsync(UpdateHarness.FeedB);

        for (int retry = 1; retry <= 5; retry++) {
            await UpdateHarness.WaitUntilAsync(() => harness.Time.HasPendingTimer(TimeSpan.FromSeconds(1)), "等待重試");
            harness.Time.Advance(TimeSpan.FromSeconds(1));
        }

        // 第五次重試後沒有下一個計時器可等待，保留時間讓背景工作結束。
        await Task.Delay(200);
        bool hasNextRetry = harness.Time.HasPendingTimer(TimeSpan.FromSeconds(1));
        release.Set();
        await check.WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(hasNextRetry, Is.False);
            Assert.That(harness.Engine.CheckCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task FeedChanged_OtherCheckStartsDuringRecheck_StillChecksNewSource() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(
            UpdateHarness.FeedA,
            configureServices: services => services.AddSingleton<IUpdateFeedProvider>(
                provider => new StaleFirstFeedProvider(provider.GetRequiredService<SettingsUpdateFeedProvider>())
            )
        );
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Engine.CheckGate = gate;
        RacingUpdateService updates = new(harness.Updates);
        using UpdateFeedChangeHandler handler = new(harness.Settings, updates, harness.Time);

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await updates.RaceFinished.WaitAsync(TimeSpan.FromSeconds(5));
        string? racedSource = harness.Engine.LastSource?.Location.AbsoluteUri;
        harness.Engine.CheckGate = null;
        gate.SetResult();

        await WaitForCheckAsync(harness, 2, UpdateHarness.FeedB);
        Assert.That(racedSource, Is.EqualTo(UpdateHarness.FeedA));
    }

    [Test]
    public async Task FeedChanged_NotInstalled_DoesNotCallEngine() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(UpdateHarness.FeedA);
        harness.Engine.IsInstalled = false;
        StartHandler(harness);

        await harness.SaveFeedAsync(UpdateHarness.FeedB);
        await Task.Delay(200);

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Updates.State.Phase, Is.EqualTo(UpdatePhase.NotInstalled));
            Assert.That(harness.Engine.CheckCount, Is.Zero);
        }
    }

    [Test]
    public async Task UpdateServiceApplyPreservesRepositorySettingsAndCatalog() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(
            "https://updates.example.test/channel/stable?ring=preview"
        );
        IAccountCatalogRepository catalog = harness.Services.GetRequiredService<IAccountCatalogRepository>();
        IAccountCatalogRepository.Snapshot initialCatalog = await catalog.LoadAsync(CancellationToken.None);
        CodexAccountProfile profile = new(
            Guid.NewGuid(),
            "Work",
            "w•••@example.test",
            "identity-fingerprint",
            1,
            DateTimeOffset.UtcNow,
            "connected",
            "external-account-id"
        );
        IAccountCatalogRepository.SaveResult catalogSave = await catalog.SaveAsync(
            [profile],
            initialCatalog.Sha256,
            CancellationToken.None
        );
        Assert.That(catalogSave.Saved, Is.True);
        ISettingsRepository.Snapshot settingsBefore = await harness.Repository.LoadAsync(CancellationToken.None);
        IAccountCatalogRepository.Snapshot catalogBefore = await catalog.LoadAsync(CancellationToken.None);
        StartHandler(harness);

        await harness.DownloadUpdateAsync();
        UpdateApplyResult result = await harness.Updates.ApplyAndRestartAsync();

        ISettingsRepository.Snapshot settingsAfter = await harness.Repository.LoadAsync(CancellationToken.None);
        IAccountCatalogRepository.Snapshot catalogAfter = await catalog.LoadAsync(CancellationToken.None);
        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Started));
            Assert.That(settingsAfter.Settings, Is.EqualTo(settingsBefore.Settings));
            Assert.That(catalogAfter.Accounts, Is.EqualTo(catalogBefore.Accounts));
            Assert.That(harness.Engine.ApplyCount, Is.EqualTo(1));
        }
    }

    private static void StartHandler(UpdateHarness harness)
        => harness.Services.GetRequiredService<UpdateFeedChangeHandler>();

    private static async Task WaitForCheckAsync(UpdateHarness harness, int count, string source) {
        // 更新服務釋放作業鎖前就發出事件，處理物件可能需要一秒後重試，期間推進手動時間。
        await UpdateHarness.WaitUntilAsync(
            () => {
                if (harness.Engine.CheckCount < count && harness.Time.HasPendingTimer(TimeSpan.FromSeconds(1))) {
                    harness.Time.Advance(TimeSpan.FromSeconds(1));
                }

                return harness.Engine.CheckCount == count;
            },
            $"第 {count} 次檢查"
        );
        await UpdateHarness.WaitUntilAsync(
            () => harness.Updates.State.Phase is not UpdatePhase.Checking,
            "檢查結束"
        );
        Assert.That(harness.Engine.LastSource?.Location.AbsoluteUri, Is.EqualTo(source));
    }

    // 套件先改變狀態、後釋放作業鎖。在狀態事件中停住檢查執行緒，重現「不在檢查中但仍持有鎖」。
    private static Task<UpdateState> HoldLockAfterCheck(UpdateHarness harness, ManualResetEventSlim release) {
        harness.Engine.AvailableVersion = null;
        bool held = false;
        harness.Updates.StateChanged += (_, _) => {
            if (!held && harness.Updates.State.Phase == UpdatePhase.UpToDate) {
                held = true;
                release.Wait(TimeSpan.FromSeconds(10));
            }
        };

        return Task.Run(() => harness.Updates.CheckAsync());
    }

    // 定時檢查在更換來源前就已讀到舊來源，因此第一次讀取回傳舊來源。
    private sealed class StaleFirstFeedProvider(IUpdateFeedProvider inner) : IUpdateFeedProvider {
        private int readCount;

        public string? GetCustomFeedUrl()
            => Interlocked.Increment(ref readCount) == 1 ? UpdateHarness.FeedA : inner.GetCustomFeedUrl();
    }
}
