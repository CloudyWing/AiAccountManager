using CloudyWing.DesktopKit.Updates;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 以 App 的更新註冊值驗證套件的檢查、下載與結束時行為。
/// </summary>
[TestFixture]
public sealed class UpdateCheckPolicyTests {
    [Test]
    public async Task Start_AutoCheckEnabled_ChecksAtStartupAndDailyWithoutDownloading() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();

        harness.Updates.Start();
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.Available, "啟動時檢查");
        int downloadsAfterStartup = harness.Engine.DownloadCount;
        await harness.Updates.DownloadAsync();
        harness.Engine.AvailableVersion = "1.0.2";
        harness.Time.Advance(TimeSpan.FromHours(24));
        await UpdateHarness.WaitUntilAsync(() => harness.Engine.CheckCount == 2, "24 小時後檢查");
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.Available, "新版本可下載");

        using (Assert.EnterMultipleScope()) {
            Assert.That(downloadsAfterStartup, Is.Zero);
            Assert.That(harness.Engine.DownloadCount, Is.EqualTo(1));
            Assert.That(harness.Updates.DownloadMode, Is.EqualTo(UpdateDownloadMode.Manual));
        }
    }

    [Test]
    public async Task Start_AutoCheckDisabled_DoesNotCheck() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync(autoCheck: false);

        harness.Updates.Start();
        harness.Time.Advance(TimeSpan.FromHours(48));
        // 沒有可等待的完成訊號，保留時間讓排入的背景工作執行完畢。
        await Task.Delay(200);

        Assert.That(harness.Engine.CheckCount, Is.Zero);
    }

    [Test]
    public async Task SetAutoCheck_DisabledWhileRunning_StopsPeriodicChecks() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        harness.Updates.Start();
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.Available, "啟動時檢查");

        await harness.Updates.SetAutoCheckEnabledAsync(false);
        harness.Time.Advance(TimeSpan.FromHours(24));
        int countWhileDisabled = harness.Engine.CheckCount;
        await harness.Updates.SetAutoCheckEnabledAsync(true);
        harness.Time.Advance(TimeSpan.FromHours(24));

        // 重新開啟後的定時檢查會增加次數，證明關閉期間沒有增加不是因為計時器失效。
        await UpdateHarness.WaitUntilAsync(() => harness.Engine.CheckCount == 2, "重新開啟後檢查");
        Assert.That(countWhileDisabled, Is.EqualTo(1));
    }

    [Test]
    public async Task ApplyOnExit_ReadyUpdate_IsSkipped() {
        await using UpdateHarness harness = await UpdateHarness.CreateAsync();
        await harness.DownloadUpdateAsync();

        UpdateApplyResult result = await harness.Updates.ApplyOnExitAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Status, Is.EqualTo(UpdateApplyStatus.Skipped));
            Assert.That(harness.Engine.ApplyCount, Is.Zero);
            Assert.That(harness.Engine.ApplyOnExitCount, Is.Zero);
        }
    }
}
