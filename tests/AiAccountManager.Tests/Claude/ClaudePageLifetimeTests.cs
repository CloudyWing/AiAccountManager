using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Desktop.Components.Claude;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Claude;

/// <summary>
/// 驗證 Claude 帳號頁在作業進行中被移除時，作業照常完成，且重新進入頁面後顯示作業結果。
/// </summary>
[TestFixture]
public sealed class ClaudePageLifetimeTests {
    private const string LoadingText = "正在讀取最新 Claude Desktop 狀態";

    private ClaudePageFixture fixture = null!;
    private TaskCompletionSource<CancellationToken> closeStarted = null!;
    private TaskCompletionSource closeRelease = null!;

    [SetUp]
    public async Task SetUpAsync() {
        fixture = await ClaudePageFixture.CreateAsync();
        closeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        closeRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.CloseGate = async cancellationToken => {
            // 只停住第一次關閉，還原步驟的關閉照常完成。
            if (closeStarted.TrySetResult(cancellationToken)) {
                await closeRelease.Task.WaitAsync(cancellationToken);
            }
        };
    }

    [TearDown]
    public async Task TearDownAsync() {
        closeRelease.TrySetResult();
        await fixture.DisposeAsync();
    }

    [Test]
    public async Task Switch_PageRemovedWhileRunning_CompletesAndNewPageShowsResultAsync() {
        Task operation = await StartSwitchAsync();
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);

        await fixture.LeavePageAsync();
        bool isCancelled = operationToken.IsCancellationRequested;
        await fixture.EnterPageAsync();
        await AssertNewPageCannotStartOperationAsync();
        closeRelease.TrySetResult();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);
        string html = await WaitForLoadedAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.False);
            Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-b"));
            Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(1));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
            Assert.That(GetCurrentIdentity(html), Does.Contain("Beta"));
            AssertNoError(html);
        }
    }

    [Test]
    public async Task StartAddAccount_PageRemovedWhileRunning_CompletesAndNewPageShowsProgressAsync() {
        Task operation = fixture.InvokeAsync(fixture.Page, "StartAddAccountAsync");
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);

        await fixture.LeavePageAsync();
        bool isCancelled = operationToken.IsCancellationRequested;
        await fixture.EnterPageAsync();
        await AssertNewPageCannotStartOperationAsync();
        closeRelease.TrySetResult();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);
        string html = await WaitForLoadedAsync();

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.False);
            Assert.That(
                fixture.Repository.AddAccountSession!.CurrentStage,
                Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn)
            );
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
            Assert.That(html, Does.Contain("新增帳號進行中，完成或取消後會更新目前身分。"));
            AssertNoError(html);
        }
    }

    [Test]
    public async Task EnterPage_LoadFailsDuringAddAccount_ShowsReloadThenResumesDialogAsync() {
        fixture.Process.CloseGate = null;
        await fixture.InvokeAsync(fixture.Page, "StartAddAccountAsync");
        await fixture.LeavePageAsync();
        fixture.Repository.ThrowOnLoadAddAccountSession = true;

        await fixture.EnterPageAsync();
        string html = await WaitForLoadedAsync();
        bool isVisibleAfterFailure = fixture.AddAccountDialog.Visible;
        fixture.Repository.ThrowOnLoadAddAccountSession = false;
        await fixture.InvokeAsync(fixture.Page, "RetryLoadAsync").WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(html, Does.Contain("無法載入 Claude Desktop 帳號與身分狀態，請重新載入後再試。"));
            Assert.That(isVisibleAfterFailure, Is.False);
            Assert.That(fixture.AddAccountDialog.Visible, Is.True);
            Assert.That(fixture.AddAccountDialog.IsSubmitting, Is.False);
            Assert.That(fixture.AddAccountDialog.Mode, Is.EqualTo(ClaudeAddAccountDialog.DialogMode.AwaitingSignIn));
            Assert.That(
                fixture.Repository.AddAccountSession!.CurrentStage,
                Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn)
            );
        }
    }

    [TestCase("CompleteAddAccountAsync", ClaudeAddAccountSession.Stage.Completed)]
    [TestCase("CancelAddAccountAsync", ClaudeAddAccountSession.Stage.Cancelled)]
    public async Task FinishAddAccount_PageRemovedWhileRunning_CompletesAsync(
        string methodName,
        ClaudeAddAccountSession.Stage expected
    ) {
        Func<CancellationToken, Task> gate = fixture.Process.CloseGate!;
        fixture.Process.CloseGate = null;
        await fixture.InvokeAsync(fixture.Page, "StartAddAccountAsync");
        ClaudeAccountProfile.DesktopSnapshot signedIn = ClaudeTestData.CreateSnapshot("account-b", "token-b");
        fixture.ProfileStore.CurrentSnapshot = signedIn;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        fixture.ProfileStore.SetCandidates(signedIn, "token-b");
        fixture.Process.CloseGate = gate;

        Task operation = fixture.InvokeAsync(fixture.Page, methodName);
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.LeavePageAsync();
        bool isCancelled = operationToken.IsCancellationRequested;
        closeRelease.TrySetResult();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.False);
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(expected));
        }
    }

    [Test]
    public async Task SaveCurrentAccount_PageRemovedWhileRunning_CompletesAsync() {
        Task operation = fixture.InvokeAsync(fixture.Page, "SaveCurrentAccountAsync");
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);

        await fixture.LeavePageAsync();
        bool isCancelled = operationToken.IsCancellationRequested;
        closeRelease.TrySetResult();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.False);
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task UpdateAlias_PageRemovedWhileWaitingForGate_SavesAliasAsync() {
        ClaudeOperationGate.Lease running = await fixture.Gate.EnterAsync(CancellationToken.None);
        Task operation = fixture.InvokeAsync(fixture.Page, "UpdateAliasAsync", fixture.ProfileB, "Gamma");

        await fixture.LeavePageAsync();
        await running.DisposeAsync();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);

        Assert.That(
            fixture.Repository.Profiles.Single(profile => profile.ProfileId == fixture.ProfileB.ProfileId).Alias,
            Is.EqualTo("Gamma")
        );
    }

    [Test]
    public async Task Switch_ApplicationClosing_IsCancelledAndRestoredAsync() {
        Task operation = await StartSwitchAsync();
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.LeavePageAsync();

        fixture.Coordinator.StopAccepting(new StopAcceptingOptions { CancelActiveOperations = true });
        bool isCancelled = operationToken.IsCancellationRequested;
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.Coordinator.WaitForIdleAsync().WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.True);
            Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        }
    }

    [Test]
    public async Task StartAddAccount_ApplicationClosing_IsCancelledWithoutClearingAsync() {
        Task operation = fixture.InvokeAsync(fixture.Page, "StartAddAccountAsync");
        CancellationToken operationToken = await closeStarted.Task.WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.LeavePageAsync();

        fixture.Coordinator.StopAccepting(new StopAcceptingOptions { CancelActiveOperations = true });
        bool isCancelled = operationToken.IsCancellationRequested;
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCancelled, Is.True);
            Assert.That(fixture.Repository.AddAccountSession, Is.Null);
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        }
    }

    [Test]
    public async Task Switch_ApplicationClosingWhileWaitingForGate_DoesNotStartAsync() {
        await fixture.InvokeAsync(fixture.Page, "PreviewSwitchAsync", fixture.ProfileB);
        ClaudeOperationGate.Lease running = await fixture.Gate.EnterAsync(CancellationToken.None);
        Task operation = fixture.InvokeAsync(fixture.Page, "ConfirmSwitchAsync");
        await fixture.LeavePageAsync();

        fixture.Coordinator.StopAccepting(new StopAcceptingOptions { CancelActiveOperations = true });
        await running.DisposeAsync();
        await operation.WaitAsync(ClaudePageFixture.WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Repository.Transaction, Is.Null);
        }
    }

    private async Task<Task> StartSwitchAsync() {
        await fixture.InvokeAsync(fixture.Page, "PreviewSwitchAsync", fixture.ProfileB);
        return fixture.InvokeAsync(fixture.Page, "ConfirmSwitchAsync");
    }

    // 作業進行中，新頁面停在載入狀態；此時按下任何作業都直接返回，不排隊也不出錯。
    private async Task AssertNewPageCannotStartOperationAsync() {
        ClaudePage page = fixture.Page;
        string html = await fixture.WaitForHtmlAsync(value => value.Contains(LoadingText, StringComparison.Ordinal));

        await fixture.InvokeAsync(page, "StartAddAccountAsync").WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.InvokeAsync(page, "SaveCurrentAccountAsync").WaitAsync(ClaudePageFixture.WaitLimit);
        await fixture.InvokeAsync(page, "PreviewSwitchAsync", fixture.ProfileB).WaitAsync(ClaudePageFixture.WaitLimit);

        AssertNoError(html);
        Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(1));
    }

    private Task<string> WaitForLoadedAsync()
        => fixture.WaitForHtmlAsync(html => !html.Contains(LoadingText, StringComparison.Ordinal));

    private static string GetCurrentIdentity(string html) {
        int start = html.IndexOf("claude-current-identity", StringComparison.Ordinal);
        return html[start..html.IndexOf("identity-banner-details", start, StringComparison.Ordinal)];
    }

    private static void AssertNoError(string html) {
        Assert.That(html, Does.Not.Contain("mud-alert-outlined-error"));
    }
}
