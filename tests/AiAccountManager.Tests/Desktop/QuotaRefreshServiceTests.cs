using CloudyWing.AiAccountManager.Application.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 驗證由系統匣觸發的重新整理涵蓋全部來源、彼此隔離，且能在結束程式時取消。
/// </summary>
[TestFixture]
public sealed class QuotaRefreshServiceTests {
    private QuotaRefreshFixture fixture = null!;

    [SetUp]
    public void SetUp() {
        fixture = new QuotaRefreshFixture();
    }

    [TearDown]
    public void TearDown() {
        fixture.Dispose();
    }

    [Test]
    public async Task TryStart_AllSourcesAvailable_RefreshesEveryAccountOnceAsync() {
        bool started = fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started, Is.True);
            Assert.That(fixture.ClaudeClient.UsageTokens, Is.EqualTo(new[] { "token-a", "token-b" }));
            Assert.That(fixture.Codex.Factory.CreatedAccountIds, Is.EqualTo(new[] { fixture.Codex.Account.AccountId }));
            Assert.That(fixture.AgyClient.CallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StartAsync_HostStarts_DoesNotRefreshAsync() {
        await fixture.Service.StartAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Service.IsRefreshing, Is.False);
            Assert.That(fixture.AgyClient.CallCount, Is.Zero);
        }
    }

    [Test]
    public async Task TryStart_WhileRefreshing_IsRejectedUntilFinishedAsync() {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        HoldAgy(release.Task);
        fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => fixture.AgyClient.CallCount == 1);

        bool isRefreshing = fixture.Service.IsRefreshing;
        bool second = fixture.Service.TryStart();
        release.SetResult();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);
        bool third = fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isRefreshing, Is.True);
            Assert.That(second, Is.False);
            Assert.That(third, Is.True);
            Assert.That(fixture.AgyClient.CallCount, Is.EqualTo(2));
        }
    }

    [TestCase("Claude")]
    [TestCase("Codex")]
    [TestCase("Antigravity")]
    public async Task TryStart_OneSourceFails_RefreshesOthersAndRecoversAsync(string failing) {
        Func<CancellationToken, Task> fail = _ => Task.FromException(new IOException("synthetic failure"));
        switch (failing) {
            case "Claude":
                fixture.ClaudeAccounts.BeforeLoadProfilesAsync = fail;
                break;
            case "Codex":
                fixture.Codex.Catalog.BeforeLoadAsync = fail;
                break;
            default:
                fixture.AgyClient.Handler = _ => Task.FromException<AgyUsageResult>(new IOException("synthetic failure"));
                break;
        }

        fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.ClaudeClient.UsageTokens, Has.Count.EqualTo(failing == "Claude" ? 0 : 2));
            Assert.That(fixture.Codex.Factory.CreateCount, Is.EqualTo(failing == "Codex" ? 0 : 1));
            Assert.That(fixture.AgyClient.CallCount, Is.EqualTo(1));
            Assert.That(fixture.Service.TryStart(), Is.True);
        }

        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);
    }

    [Test]
    public async Task TryStart_CodexSchedulerPaused_SkipsOnlyCodexAsync() {
        using IDisposable pause = fixture.CodexScheduler.Pause();

        fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Codex.Factory.CreateCount, Is.Zero);
            Assert.That(fixture.ClaudeClient.UsageTokens, Has.Count.EqualTo(2));
            Assert.That(fixture.AgyClient.CallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StopAsync_WhileRefreshing_CancelsAndRejectsNewRoundAsync() {
        HoldAgy(Task.Delay(Timeout.Infinite));
        fixture.Service.TryStart();
        await QuotaRefreshFixture.WaitUntilAsync(() => fixture.AgyClient.CallCount == 1);

        await fixture.Service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Service.IsRefreshing, Is.False);
            Assert.That(fixture.Service.TryStart(), Is.False);
            Assert.That(fixture.AgyClient.CallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StopAsync_SourceIgnoresCancellation_ReturnsWhenHostGivesUpAsync() {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.ClaudeAccounts.BeforeLoadProfilesAsync = _ => release.Task;
        fixture.Service.TryStart();
        using CancellationTokenSource hostTimeout = new(TimeSpan.FromMilliseconds(100));

        await fixture.Service.StopAsync(hostTimeout.Token).WaitAsync(TimeSpan.FromSeconds(5));
        bool isRefreshing = fixture.Service.IsRefreshing;
        release.SetResult();
        await QuotaRefreshFixture.WaitUntilAsync(() => !fixture.Service.IsRefreshing);

        Assert.That(isRefreshing, Is.True);
    }

    private void HoldAgy(Task release) {
        Func<CancellationToken, Task<AgyUsageResult>> succeed = fixture.AgyClient.Handler;
        fixture.AgyClient.Handler = async token => {
            await release.WaitAsync(token);
            return await succeed(token);
        };
    }
}
