using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Claude;

[TestFixture]
public sealed class ClaudeAddAccountServiceTests {
    private const string OriginalAlias = "主帳號";

    [Test]
    public async Task StartAsync_VerifiedSavedIdentity_ResavesClearsAndLaunchesAsync() {
        Fixture fixture = CreateSavedIdentityFixture();

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, false, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(
                fixture.Process.Operations.Where(operation => operation is "close" or "launch"),
                Is.EqualTo(new[] { "close", "launch" })
            );
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(2));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Repository.AddAccountSession.OriginalProfileId, Is.EqualTo(fixture.ProfileId));
            Assert.That(fixture.Store.Operations, Does.Contain("prepare-clear-auth"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("commit-transaction"));
        }
    }

    [Test]
    public async Task StartAsync_UnsavedIdentityWithoutConfirmation_ReturnsConfirmationRequiredWithoutChangesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, false, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.ConfirmationRequired));
            Assert.That(result.Message, Does.Contain("尚未保存或登入已失效，清除後要重新登入這個帳號。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Repository.AddAccountSession, Is.Null);
            Assert.That(fixture.Repository.SaveAddAccountSessionCallCount, Is.Zero);
            Assert.That(fixture.Store.Operations, Does.Not.Contain("prepare-clear-auth"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("apply-restore"));
        }
    }

    [Test]
    public async Task StartAsync_UnsavedIdentityConfirmed_KeepsClearTransactionUncommittedAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(fixture.Repository.AddAccountSession!.OriginalProfileId, Is.Null);
            Assert.That(fixture.Repository.AddAccountSession.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth"), Is.EqualTo(1));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "apply-restore"), Is.EqualTo(1));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("commit-transaction"));
        }
    }

    [Test]
    public async Task StartAsync_IdentityUnknown_BlocksAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.OAuth.ProfileResults.Clear();

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Blocked));
            Assert.That(result.Message, Is.EqualTo("目前無法驗證 Claude Desktop 帳號，請稍後重試。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Store.Operations, Does.Not.Contain("prepare-clear-auth"));
            Assert.That(fixture.Repository.AddAccountSession, Is.Null);
        }
    }

    [Test]
    public async Task StartAsync_PendingSwitchJournal_BlocksAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.Repository.Transaction = CreatePendingTransaction();

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Blocked));
            Assert.That(result.Message, Is.EqualTo("有尚未完成的帳號切換，完成復原或清理後才能新增帳號。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Repository.AddAccountSession, Is.Null);
        }
    }

    [Test]
    public async Task StartAsync_CloseTimeout_FailsWithoutClearingAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.Process.CloseResult = false;

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, false, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(result.Message, Is.EqualTo("Claude Desktop 未能正常關閉，沒有清除登入資料。"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("prepare-clear-auth"));
            Assert.That(fixture.Repository.AddAccountSession, Is.Null);
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StartAsync_ClearApplyFails_RestoresAndCancelsAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        fixture.Store.ThrowOnApplyRestore = true;

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(result.Message, Is.EqualTo("無法清除 Claude Desktop 的登入資料，已還原原本的狀態。"));
            Assert.That(fixture.Store.Operations, Does.Contain("restore-transaction"));
            Assert.That(fixture.Store.Operations, Does.Contain("commit-transaction"));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_failed"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task StartAsync_LaunchFails_StillAwaitsSignInAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Process.ThrowOnLaunch = true;

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(result.Message, Is.EqualTo("Claude Desktop 沒有自動開啟，請自行開啟 Claude Desktop 並登入要加入的帳號。"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
        }
    }

    [Test]
    public async Task StartAsync_SessionEnding_DoesNotLaunchAndCanBeCancelledLaterAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.SessionEnding.IsSessionEnding = true;

        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }

        fixture.SessionEnding.IsSessionEnding = false;
        await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Store.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-x"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StartAsync_CancelledAfterCleared_CanBeCompletedLaterAsync(bool launchObservesCancellation) {
        Fixture fixture = CreateUnsavedIdentityFixture();
        using CancellationTokenSource cancellation = new();
        fixture.Process.OnLaunch = () => {
            cancellation.Cancel();
            if (launchObservesCancellation) {
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };

        await Assert.CatchAsync<OperationCanceledException>(
            async () => await fixture.Service.StartAsync("工作", true, cancellation.Token)
        );

        Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));

        fixture.Process.OnLaunch = null;
        SignIn(fixture, "account-b", "org-b", "token-b");
        await fixture.Service.CompleteAsync(CancellationToken.None);

        Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StartAsync_CancelledAfterCleared_CanBeCancelledLaterAsync(bool launchObservesCancellation) {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        using CancellationTokenSource cancellation = new();
        fixture.Process.OnLaunch = () => {
            cancellation.Cancel();
            if (launchObservesCancellation) {
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };

        await Assert.CatchAsync<OperationCanceledException>(
            async () => await fixture.Service.StartAsync("工作", true, cancellation.Token)
        );

        fixture.Process.OnLaunch = null;
        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task StartAsync_SessionEndingAndClearApplyFails_RestoresWithoutLaunchAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        fixture.Store.ThrowOnApplyRestore = true;
        fixture.SessionEnding.IsSessionEnding = true;

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task CompleteAsync_SessionEnding_SavesWithoutLaunchAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        int launchesBefore = fixture.Process.LaunchCallCount;
        fixture.SessionEnding.IsSessionEnding = true;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.SavedLaunchFailed));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchesBefore));
        }
    }

    [Test]
    public async Task CancelAsync_SessionEnding_RestoresWithoutLaunchAsync() {
        Fixture fixture = await StartUnsavedAsync(null);
        int launchesBefore = fixture.Process.LaunchCallCount;
        fixture.SessionEnding.IsSessionEnding = true;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredUnverified));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Store.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-x"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchesBefore));
        }
    }

    [Test]
    public async Task SaveCurrentAsync_SessionEnding_SavesWithoutLaunchAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.SessionEnding.IsSessionEnding = true;

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.SavedLaunchFailed));
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(2));
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task CompleteAsync_NewIdentity_SavesVerifiedProfileCommitsAndRelaunchesAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        int launchesBefore = fixture.Process.LaunchCallCount;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(result.Message, Is.EqualTo("已保存 工作，Claude Desktop 已重新開啟。"));
            Assert.That(fixture.Repository.Profiles, Has.Count.EqualTo(1));
            Assert.That(fixture.Repository.Profiles[0].AccountUuid, Is.EqualTo("account-b"));
            Assert.That(fixture.Repository.Profiles[0].Status, Is.EqualTo(ClaudeAccountProfile.VerificationStatus.Verified));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.Null);
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchesBefore + 1));
            Assert.That(fixture.Process.Operations.Last(operation => operation is "close" or "launch"), Is.EqualTo("launch"));
            Assert.That(
                fixture.Process.Operations.LastIndexOf("launch"),
                Is.GreaterThan(fixture.Process.Operations.LastIndexOf("close"))
            );
        }
    }

    [Test]
    public async Task CompleteAsync_LaunchFails_ReturnsSavedLaunchFailedAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.Process.ThrowOnLaunch = true;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.SavedLaunchFailed));
            Assert.That(result.Message, Is.EqualTo("已保存 工作，但 Claude Desktop 沒有自動開啟，請自行開啟。"));
            Assert.That(fixture.Repository.Profiles, Has.Count.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
        }
    }

    [Test]
    public async Task CompleteAsync_CommitFails_KeepsCleanupPendingMarkerAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        }
    }

    [Test]
    public async Task CompleteAsync_ExistingIdentity_UpdatesSameProfileAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        await fixture.Service.StartAsync(null, false, CancellationToken.None);
        SignIn(fixture, "account-a", "org-a", "token-a2");

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(fixture.Repository.Profiles.Count(profile => profile.AccountUuid == "account-a"), Is.EqualTo(1));
            Assert.That(fixture.Repository.Profiles, Has.Count.EqualTo(1));
            Assert.That(fixture.Repository.Profiles[0].ProfileId, Is.EqualTo(fixture.ProfileId));
            Assert.That(fixture.Repository.Profiles[0].ProfileRevision, Is.EqualTo(3));
        }
    }

    [Test]
    public async Task CompleteAsync_CookiesMissing_ReturnsSignInIncompleteAndRelaunchesAsync() {
        Fixture fixture = await StartUnsavedAsync(null);
        fixture.Locator.Result = new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, "data-layout-unknown");
        int launchesBefore = fixture.Process.LaunchCallCount;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.SignInIncomplete));
            Assert.That(result.Message, Is.EqualTo("尚未偵測到 Claude Desktop 完成登入。請登入後再按「完成並保存」。"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchesBefore + 1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Repository.Profiles, Is.Empty);
        }
    }

    [Test]
    public async Task CompleteAsync_IdentityUnknown_ReturnsNotSavedWithoutLaunchAsync() {
        Fixture fixture = await StartUnsavedAsync(null);
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.OAuth.ProfileResults.Clear();
        int launchesBefore = fixture.Process.LaunchCallCount;

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.NotSaved));
            Assert.That(result.Message, Is.EqualTo("目前無法驗證 Claude Desktop 帳號，帳號沒有保存，請重試。"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchesBefore));
            Assert.That(fixture.Repository.Profiles, Is.Empty);
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
        }
    }

    [Test]
    public async Task CompleteAsync_UsesAliasFromSessionAsync() {
        Fixture fixture = await StartUnsavedAsync("  備用帳號  ");
        SignIn(fixture, "account-b", "org-b", "token-b");

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(fixture.Repository.Profiles.Single().Alias, Is.EqualTo("備用帳號"));
        }
    }

    [Test]
    public async Task CompleteAsync_DoesNotTouchSessionHistoryAsync() {
        Fixture fixture = await StartUnsavedAsync(null);
        SignIn(fixture, "account-b", "org-b", "token-b");

        await fixture.Service.CompleteAsync(CancellationToken.None);

        AssertDoesNotUseSessionHistory(fixture);
    }

    [Test]
    public async Task CancelAsync_WithOriginalSnapshot_RestoresClearTransactionAndVerifiesOriginalAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        await fixture.Service.StartAsync(null, false, CancellationToken.None);

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(result.Message, Is.EqualTo($"已取消新增帳號，Claude Desktop 已切回 {OriginalAlias}。"));
            Assert.That(fixture.Store.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
            Assert.That(fixture.Store.Operations, Does.Contain("restore-transaction"));
            Assert.That(fixture.Store.Operations, Does.Contain("commit-transaction"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("prepare-restore"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Process.Operations.Last(operation => operation is "close" or "launch"), Is.EqualTo("launch"));
        }
    }

    [Test]
    public async Task CancelAsync_WithoutOriginalSnapshot_RestoresClearTransactionAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(result.Message, Is.EqualTo("已取消新增帳號，Claude Desktop 已還原為清除前的登入狀態。"));
            Assert.That(fixture.Store.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth"), Is.EqualTo(1));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Process.Operations.Last(operation => operation is "close" or "launch"), Is.EqualTo("launch"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_OriginalRejected_ReturnsRestoredUnverifiedAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        await fixture.Service.StartAsync(null, false, CancellationToken.None);
        fixture.OAuth.ProfileResults["token-a"] = new(IClaudeOAuthClient.Outcome.Unauthorized, null, null, null, null, null);

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredUnverified));
            Assert.That(result.Message, Is.EqualTo("已還原原帳號，但原帳號保存的登入資料已失效。請用「新增帳號」重新登入這個帳號。"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_DesktopCannotClose_KeepsStageAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Process.CloseResult = false;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.DesktopStillRunning));
            Assert.That(result.Message, Is.EqualTo("Claude Desktop 未能正常關閉。請結束 Claude Desktop 後再按「取消」。"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("restore-transaction"));
        }
    }

    [Test]
    public async Task CancelAsync_InterruptedDuringClear_RestoresOriginalFilesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.ClearApplyStarted);

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(result.Message, Is.EqualTo("新增帳號沒有完成，已還原 Claude Desktop 原本的登入資料。"));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_ResumeAfterRecoveryRequired_RestoresClearTransactionAgainAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnRestoreTransaction = true;

        ClaudeAddAccountService.CancelResult first = await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnRestoreTransaction = false;
        ClaudeAddAccountService.CancelResult second = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RecoveryRequired));
            Assert.That(first.Message, Is.EqualTo("取消沒有完成，請再按一次「取消」。"));
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.RecoveryRequired));
            Assert.That(pending.RecoveryFromStage, Is.EqualTo(ClaudeAddAccountSession.Stage.CancelStarted));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth"), Is.EqualTo(1));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task StartAsync_ClearFailureRestoredThenTerminalWriteFails_CancelCompletesWithoutRestoringAgainAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        fixture.Store.ThrowOnApplyRestore = true;
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;

        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(null, true, CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        fixture.Store.ThrowOnApplyRestore = false;
        ClaudeAddAccountService.CancelResult cancelled = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(started.Message, Is.EqualTo("無法清除 Claude Desktop 的登入資料，已還原原本的狀態。"));
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Restored));
            Assert.That(cancelled.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "restore-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_RestoredStageWriteFails_RetryRestoresAgainAndCancelsAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Restored;

        ClaudeAddAccountService.CancelResult first = await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        ClaudeAddAccountService.CancelResult second = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RecoveryRequired));
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.RecoveryRequired));
            Assert.That(pending.RecoveryFromStage, Is.EqualTo(ClaudeAddAccountSession.Stage.CancelStarted));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_PreparedWithoutTransactionDirectory_CancelsAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Store.ThrowOnPrepareClearAuth = true;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnPrepareClearAuth = false;
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.Prepared);
        fixture.Store.Operations.Clear();

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(result.Message, Is.EqualTo("已取消新增帳號，Claude Desktop 的登入資料沒有變動。"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_WithoutOriginalSnapshot_LaunchFails_ReturnsRestoredUnverifiedAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Process.ThrowOnLaunch = true;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredUnverified));
            Assert.That(result.Message, Is.EqualTo("已還原清除前的登入資料，但 Claude Desktop 沒有自動開啟，請自行開啟。"));
            Assert.That(fixture.Store.Operations, Does.Contain("restore-transaction"));
            Assert.That(fixture.Store.Operations, Does.Contain("commit-transaction"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_DoesNotTouchSessionHistoryAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);

        await fixture.Service.CancelAsync(CancellationToken.None);

        AssertDoesNotUseSessionHistory(fixture);
    }

    [Test]
    public async Task SaveCurrentAsync_VerifiedRunningDesktop_ClosesSavesAndRelaunchesAsync() {
        Fixture fixture = CreateSavedIdentityFixture();

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Saved));
            Assert.That(result.Message, Is.EqualTo($"已保存 {OriginalAlias}。"));
            Assert.That(
                fixture.Process.Operations.Where(operation => operation is "close" or "launch"),
                Is.EqualTo(new[] { "close", "launch" })
            );
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(2));
            AssertNoClearOperations(fixture);
        }
    }

    [Test]
    public async Task SaveCurrentAsync_VerifiedUnsavedIdentity_AddsProfileAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync("工作", CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Saved));
            Assert.That(fixture.Repository.Profiles, Has.Count.EqualTo(1));
            Assert.That(fixture.Repository.Profiles[0].Status, Is.EqualTo(ClaudeAccountProfile.VerificationStatus.Verified));
            Assert.That(fixture.Repository.Profiles[0].Alias, Is.EqualTo("工作"));
            AssertNoClearOperations(fixture);
        }
    }

    [Test]
    public async Task SaveCurrentAsync_DesktopNotRunning_SavesWithoutLaunchAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.Process.Status = IClaudeDesktopProcessController.ProcessStatus.NotRunning;

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Saved));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task SaveCurrentAsync_IdentityNotVerified_BlocksAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.OAuth.ProfileResults["token-a"] = new(IClaudeOAuthClient.Outcome.Unauthorized, null, null, null, null, null);

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Blocked));
            Assert.That(result.Message, Is.EqualTo("Claude Desktop 目前的帳號沒有通過驗證，沒有保存。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task SaveCurrentAsync_PendingAddAccountSession_BlocksAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        int closesBefore = fixture.Process.CloseCallCount;

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Blocked));
            Assert.That(result.Message, Is.EqualTo("新增帳號進行中，完成或取消後才能保存目前帳號。"));
            Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(closesBefore));
        }
    }

    [Test]
    public async Task SaveCurrentAsync_CloseTimeout_FailsWithoutSavingAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.Process.CloseResult = false;

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.Failed));
            Assert.That(result.Message, Is.EqualTo("Claude Desktop 未能正常關閉，帳號沒有保存。"));
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task SaveCurrentAsync_LaunchFails_ReturnsSavedLaunchFailedAsync() {
        Fixture fixture = CreateSavedIdentityFixture();
        fixture.Process.ThrowOnLaunch = true;

        ClaudeAddAccountService.SaveCurrentResult result = await fixture.Service.SaveCurrentAsync(null, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.SaveCurrentOutcome.SavedLaunchFailed));
            Assert.That(result.Message, Is.EqualTo($"已保存 {OriginalAlias}，但 Claude Desktop 沒有自動開啟，請自行開啟。"));
            Assert.That(fixture.Repository.Profiles.Single().ProfileRevision, Is.EqualTo(2));
        }
    }

    [Test]
    public async Task CancelAsync_ClearedThenTerminalWriteFails_ReturnsRestoredNotRecordedAndRetryCompletesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;

        ClaudeAddAccountService.CancelResult first = await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        int launchCountAfterFirst = fixture.Process.LaunchCallCount;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        ClaudeAddAccountService.CancelResult second = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredNotRecorded));
            Assert.That(
                first.Message,
                Is.EqualTo("已還原原本的登入資料，但無法記錄新增帳號已結束，請重新載入後再按「取消」。")
            );
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Restored));
            Assert.That(pending.IsTerminal, Is.False);
            Assert.That(second.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "restore-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchCountAfterFirst));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.Null);
        }
    }

    [Test]
    public async Task CancelAsync_InterruptedClearThenTerminalWriteFails_ReturnsRestoredNotRecordedAndRetryCompletesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.ClearApplyStarted);
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;

        ClaudeAddAccountService.CancelResult first = await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        ClaudeAddAccountService.CancelResult second = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredNotRecorded));
            Assert.That(
                first.Message,
                Is.EqualTo("已還原原本的登入資料，但無法記錄新增帳號已結束，請重新載入後再按「取消」。")
            );
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Restored));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "restore-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task CancelAsync_PreparedThenTerminalWriteFails_ReturnsRestoredNotRecordedAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Store.ThrowOnPrepareClearAuth = true;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnPrepareClearAuth = false;
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.Prepared);
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredNotRecorded));
            Assert.That(
                result.Message,
                Is.EqualTo("Claude Desktop 的登入資料沒有變動，但無法記錄新增帳號已結束，請重新載入後再按「取消」。")
            );
            Assert.That(result.Message, Does.Not.Contain("已還原"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Prepared));
        }
    }

    [Test]
    public async Task StartAsync_PreparedStageThenCancelledWriteFails_KeepsPreparedWithoutRecoveryRequiredAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Store.ThrowOnPrepareClearAuth = true;
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;

        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(null, true, CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        fixture.Store.ThrowOnPrepareClearAuth = false;
        ClaudeAddAccountService.CancelResult cancelled = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(
                started.Message,
                Is.EqualTo("Claude Desktop 的登入資料沒有變動，但無法記錄新增帳號已結束，請重新載入後再按「取消」。")
            );
            Assert.That(started.Message, Does.Not.Contain("清除登入資料沒有完成"));
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Prepared));
            Assert.That(
                fixture.Repository.AddAccountSessionHistory.Select(session => session.CurrentStage),
                Does.Not.Contain(ClaudeAddAccountSession.Stage.RecoveryRequired)
            );
            Assert.That(fixture.Store.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
            Assert.That(cancelled.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
        }
    }

    [Test]
    public async Task StartAsync_ClearFailureRestoredThenCommitFails_CancelsWithCleanupPendingAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        fixture.Store.ThrowOnApplyRestore = true;
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(started.Message, Is.EqualTo("無法清除 Claude Desktop 的登入資料，已還原原本的狀態。"));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "restore-transaction"), Is.EqualTo(1));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(
                fixture.Repository.AddAccountSessionHistory.Select(session => session.CurrentStage),
                Does.Not.Contain(ClaudeAddAccountSession.Stage.RecoveryRequired)
            );
        }
    }

    [Test]
    public async Task StartAsync_PrepareFailsAndCommitFails_CancelsWithCleanupPendingAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Store.ThrowOnPrepareClearAuth = true;
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Failed));
            Assert.That(started.Message, Is.EqualTo("無法清除 Claude Desktop 的登入資料，已還原原本的狀態。"));
            Assert.That(fixture.Store.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        }
    }

    [Test]
    public async Task CancelAsync_ClearedCommitFails_CancelsWithCleanupPendingAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(result.Message, Is.EqualTo("已取消新增帳號，Claude Desktop 已還原為清除前的登入狀態。"));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(
                fixture.Repository.AddAccountSessionHistory.Select(session => session.CurrentStage),
                Does.Not.Contain(ClaudeAddAccountSession.Stage.RecoveryRequired)
            );
        }
    }

    [Test]
    public async Task CancelAsync_InterruptedClearCommitFails_CancelsWithCleanupPendingAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAccountProfile.DesktopSnapshot original = fixture.Store.CurrentSnapshot!;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.ClearApplyStarted);
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(fixture.Store.CurrentSnapshot, Is.SameAs(original));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        }
    }

    [Test]
    public async Task CancelAsync_PreparedCommitFails_CancelsWithCleanupPendingAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        fixture.Store.ThrowOnPrepareClearAuth = true;
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnPrepareClearAuth = false;
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSessionHistory
            .First(session => session.CurrentStage == ClaudeAddAccountSession.Stage.Prepared);
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredOriginal));
            Assert.That(result.Message, Is.EqualTo("已取消新增帳號，Claude Desktop 的登入資料沒有變動。"));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        }
    }

    [Test]
    public async Task CancelAsync_RestoredCommitFails_CancelsWithCleanupPendingAndNextStartRetriesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Cancelled;
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession restored = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        fixture.Store.ThrowOnCommitTransaction = true;

        ClaudeAddAccountService.CancelResult cancelled = await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnCommitTransaction = false;
        int commitsBeforeRetry = fixture.Store.Operations.Count(operation => operation == "commit-transaction");
        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(restored.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Restored));
            Assert.That(cancelled.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(pending.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "restore-transaction"), Is.EqualTo(1));
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(
                fixture.Store.Operations.Count(operation => operation == "commit-transaction"),
                Is.GreaterThan(commitsBeforeRetry)
            );
            Assert.That(fixture.Store.CommittedTransactionIds, Does.Contain(restored.ClearTransactionId));
            Assert.That(fixture.Repository.AddAccountSession!.SessionId, Is.Not.EqualTo(restored.SessionId));
            Assert.That(fixture.Repository.AddAccountSession.PendingCleanups, Is.Null);
        }
    }

    [Test]
    public async Task StartAsync_PreviousCleanupStillFails_StartsAndCarriesTransactionAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession pending = await StartAndCancelWithCommitFailureAsync(fixture);
        int preparesBefore = fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth");

        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        ClaudeAddAccountSession current = fixture.Repository.AddAccountSession!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(pending.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(current.SessionId, Is.Not.EqualTo(pending.SessionId));
            Assert.That(current.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(current.FailureCode, Is.Null);
            Assert.That(current.PendingCleanups, Is.Not.Null);
            Assert.That(current.PendingCleanups!.Select(cleanup => cleanup.TransactionId), Is.EqualTo(new[] { pending.ClearTransactionId }));
            Assert.That(current.PendingCleanups![0].DataRootFingerprint, Is.EqualTo(pending.DataRootFingerprint));
            Assert.That(current.PendingCleanups[0].RootBinding.Source.BindingId, Is.EqualTo(pending.RootBinding.Source.BindingId));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth"), Is.EqualTo(preparesBefore + 1));
        }
    }

    [Test]
    public async Task StartAsync_CarriedTransactionLaterSucceeds_RemovesItFromNewJournalAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = false;
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession cancelled = fixture.Repository.AddAccountSession!;

        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(cancelled.FailureCode, Is.Null);
            Assert.That(cancelled.PendingCleanups!.Select(cleanup => cleanup.TransactionId), Is.EqualTo(new[] { first.ClearTransactionId }));
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(fixture.Store.CommittedTransactionIds, Does.Contain(first.ClearTransactionId));
            Assert.That(fixture.Repository.AddAccountSession!.PendingCleanups, Is.Null);
        }
    }

    [Test]
    public async Task StartAsync_PendingCleanupsAcrossFlows_AccumulatesAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession second = fixture.Repository.AddAccountSession!;

        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(second.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(
                fixture.Repository.AddAccountSession!.PendingCleanups!.Select(cleanup => cleanup.TransactionId),
                Is.EqualTo(new[] { second.ClearTransactionId, first.ClearTransactionId })
            );
        }
    }

    [Test]
    public async Task StartAsync_PendingCleanupsExceedLimit_BlocksAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession pending = await StartAndCancelWithCommitFailureAsync(fixture);
        fixture.Repository.AddAccountSession = pending with {
            PendingCleanups = CreatePendingCleanups(pending, ClaudeAddAccountSession.MaximumPendingCleanups)
        };
        int preparesBefore = fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth");

        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Blocked));
            Assert.That(restarted.Message, Does.Contain("暫存資料過多"));
            Assert.That(fixture.Repository.AddAccountSession!.SessionId, Is.EqualTo(pending.SessionId));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "prepare-clear-auth"), Is.EqualTo(preparesBefore));
        }
    }

    [Test]
    public async Task StartAsync_PendingCleanupsAtLimit_StartsAndKeepsAllAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession pending = await StartAndCancelWithCommitFailureAsync(fixture);
        fixture.Repository.AddAccountSession = pending with {
            FailureCode = null,
            PendingCleanups = CreatePendingCleanups(pending, ClaudeAddAccountSession.MaximumPendingCleanups)
        };

        ClaudeAddAccountService.StartResult restarted = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(restarted.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(
                fixture.Repository.AddAccountSession!.PendingCleanups,
                Has.Count.EqualTo(ClaudeAddAccountSession.MaximumPendingCleanups)
            );
        }
    }

    [Test]
    public async Task CancelAsync_WithCarriedCleanups_KeepsListInTerminalJournalAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);

        await fixture.Service.CancelAsync(CancellationToken.None);

        ClaudeAddAccountSession terminal = fixture.Repository.AddAccountSession!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(terminal.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(
                fixture.Repository.AddAccountSessionHistory
                    .Where(session => session.SessionId == terminal.SessionId)
                    .Select(session => session.PendingCleanups?.Select(cleanup => cleanup.TransactionId).Single()),
                Has.All.EqualTo(first.ClearTransactionId)
            );
        }
    }

    [Test]
    public async Task CompleteAsync_WithCarriedCleanups_KeepsListInTerminalJournalAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync("工作", true, CancellationToken.None);
        SignIn(fixture, "account-b", "org-b", "token-b");

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        ClaudeAddAccountSession terminal = fixture.Repository.AddAccountSession!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(terminal.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(terminal.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(
                terminal.PendingCleanups!.Select(cleanup => cleanup.TransactionId),
                Is.EqualTo(new[] { first.ClearTransactionId })
            );
        }
    }

    [Test]
    public async Task GetPageStateAsync_PendingCleanupList_RetriesAndKeepsOnlyFailuresAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession second = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnCommitTransaction = false;
        fixture.Store.ThrowOnCommitTransactionIds.Add(first.ClearTransactionId);

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);
        ClaudeAddAccountSession afterFirstLoad = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnCommitTransactionIds.Clear();
        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        ClaudeAddAccountSession afterSecondLoad = fixture.Repository.AddAccountSession!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(second.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(afterFirstLoad.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(afterFirstLoad.FailureCode, Is.Null);
            Assert.That(
                afterFirstLoad.PendingCleanups!.Select(cleanup => cleanup.TransactionId),
                Is.EqualTo(new[] { first.ClearTransactionId })
            );
            Assert.That(afterSecondLoad.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(afterSecondLoad.FailureCode, Is.Null);
            Assert.That(afterSecondLoad.PendingCleanups, Is.Null);
            Assert.That(
                fixture.Store.CommittedTransactionIds,
                Is.EqualTo(new[] { second.ClearTransactionId, first.ClearTransactionId })
            );
        }
    }

    [Test]
    public async Task GetPageStateAsync_NonTerminalJournalWithPendingCleanups_DoesNotRetryAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession pending = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = false;
        int commitsBefore = fixture.Store.Operations.Count(operation => operation == "commit-transaction");

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(commitsBefore));
            Assert.That(
                fixture.Repository.AddAccountSession.PendingCleanups!.Select(cleanup => cleanup.TransactionId),
                Is.EqualTo(new[] { pending.ClearTransactionId })
            );
        }
    }

    [Test]
    public async Task GetPageStateAsync_CompletedCleanupPending_RetriesCommitAndKeepsCompletedStageAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.Store.ThrowOnCommitTransaction = true;
        await fixture.Service.CompleteAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnCommitTransaction = false;
        int commitsBefore = fixture.Store.Operations.Count(operation => operation == "commit-transaction");

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(pending.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(fixture.Store.Operations.Count(operation => operation == "commit-transaction"), Is.EqualTo(commitsBefore + 1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.Null);
        }
    }

    [Test]
    public async Task GetPageStateAsync_CancelledCleanupPending_RetriesCommitAndKeepsCancelledStageAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = true;
        await fixture.Service.CancelAsync(CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = false;

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.Null);
        }
    }

    [Test]
    public async Task GetPageStateAsync_OwnCleanupFailsCarriedSucceeds_KeepsMarkerAndClearsListAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountSession first = await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession second = fixture.Repository.AddAccountSession!;
        fixture.Store.ThrowOnCommitTransaction = false;
        fixture.Store.ThrowOnCommitTransactionIds.Add(second.ClearTransactionId);

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Store.CommittedTransactionIds, Does.Contain(first.ClearTransactionId));
            Assert.That(fixture.Repository.AddAccountSession!.SessionId, Is.EqualTo(second.SessionId));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
            Assert.That(fixture.Repository.AddAccountSession.PendingCleanups, Is.Null);
        }
    }

    [Test]
    public async Task GetPageStateAsync_OtherFailureCodeWithCarriedCleanup_KeepsFailureCodeAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await StartAndCancelWithCommitFailureAsync(fixture);
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        await fixture.Service.CancelAsync(CancellationToken.None);
        fixture.Repository.AddAccountSession = fixture.Repository.AddAccountSession! with { FailureCode = "clear_failed" };
        fixture.Store.ThrowOnCommitTransaction = false;

        await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Repository.AddAccountSession!.FailureCode, Is.EqualTo("clear_failed"));
            Assert.That(fixture.Repository.AddAccountSession.PendingCleanups, Is.Null);
        }
    }

    [Test]
    public async Task GetPageStateAsync_CleanupStillFails_DoesNotThrowAndKeepsMarkerAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = true;
        await fixture.Service.CancelAsync(CancellationToken.None);

        ClaudeAccountService.PageState state = await fixture.Accounts.GetPageStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.AddAccountSession, Is.Null);
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        }
    }

    [Test]
    public async Task CompleteAsync_CompletedWriteFails_ReturnsSavedNotRecordedAndRetryCompletesAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.Repository.ThrowOnAddAccountSessionStage = ClaudeAddAccountSession.Stage.Completed;

        ClaudeAddAccountService.CompleteResult first = await fixture.Service.CompleteAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        fixture.Repository.ThrowOnAddAccountSessionStage = null;
        ClaudeAddAccountService.CompleteResult second = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.SavedNotRecorded));
            Assert.That(first.Profile, Is.Not.Null);
            Assert.That(
                first.Message,
                Is.EqualTo("新帳號已保存，但無法記錄新增帳號已結束，請重新載入後再按「完成並保存」。")
            );
            Assert.That(pending.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completing));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(fixture.Repository.Profiles, Has.Count.EqualTo(1));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Repository.AddAccountSession.FailureCode, Is.Null);
        }
    }

    [Test]
    public async Task CancelAsync_ClockMovedBack_KeepsUpdatedAtNotEarlierThanStartedAtAsync() {
        Fixture fixture = CreateUnsavedIdentityFixture();
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddHours(-2);

        ClaudeAddAccountService.CancelResult result = await fixture.Service.CancelAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CancelOutcome.RestoredPrevious));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Cancelled));
            Assert.That(fixture.Repository.AddAccountSessionHistory, Is.Not.Empty);
            Assert.That(
                fixture.Repository.AddAccountSessionHistory.Where(session => session.UpdatedAtUtc < session.StartedAtUtc),
                Is.Empty
            );
        }
    }

    [Test]
    public async Task CompleteAsync_ClockMovedBack_KeepsUpdatedAtNotEarlierThanStartedAtAsync() {
        Fixture fixture = await StartUnsavedAsync("工作");
        SignIn(fixture, "account-b", "org-b", "token-b");
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddHours(-2);

        ClaudeAddAccountService.CompleteResult result = await fixture.Service.CompleteAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.CompleteOutcome.Saved));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Completed));
            Assert.That(fixture.Repository.AddAccountSessionHistory, Is.Not.Empty);
            Assert.That(
                fixture.Repository.AddAccountSessionHistory.Where(session => session.UpdatedAtUtc < session.StartedAtUtc),
                Is.Empty
            );
        }
    }

    [Test]
    public async Task StartAsync_OneSavedSnapshotIsCorrupted_SkipsItWhenBindingSourceAsync() {
        Guid corruptedId = Guid.NewGuid();
        Guid validId = Guid.NewGuid();
        ClaudeTestAccountRepository repository = new(
            ClaudeTestData.CreateProfile(corruptedId, "account-a", "org-a"),
            ClaudeTestData.CreateProfile(validId, "account-b", "org-b")
        );
        repository.AddSnapshot(corruptedId, ClaudeTestData.CreateSnapshot("account-a", "token-a"));
        repository.AddSnapshot(validId, ClaudeTestData.CreateSnapshot("account-b", "token-b"));
        repository.ThrowOnLoadDesktopSnapshotProfileIds.Add(corruptedId);
        Fixture fixture = CreateFixture(repository, Guid.Empty);
        SignIn(fixture, "account-x", "org-x", "token-x");

        ClaudeAddAccountService.StartResult result = await fixture.Service.StartAsync(null, true, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
            Assert.That(fixture.Repository.AddAccountSession!.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(fixture.Locator.ResolveBoundCallCount, Is.GreaterThan(0));
            Assert.That(fixture.Store.Operations, Does.Contain("prepare-clear-auth"));
        }
    }

    private static void AssertNoClearOperations(Fixture fixture) {
        Assert.That(fixture.Store.Operations, Does.Not.Contain("prepare-clear-auth"));
        Assert.That(fixture.Store.Operations, Does.Not.Contain("apply-restore"));
        Assert.That(fixture.Store.Operations, Does.Not.Contain("restore-transaction"));
        Assert.That(fixture.Store.Operations, Does.Not.Contain("commit-transaction"));
        Assert.That(fixture.Repository.AddAccountSession, Is.Null);
        Assert.That(fixture.Repository.SaveAddAccountSessionCallCount, Is.Zero);
    }

    private static void AssertDoesNotUseSessionHistory(Fixture fixture) {
        ClaudeTestHistoryStore history = new();

        using (Assert.EnterMultipleScope()) {
            Assert.That(history.Operations, Is.Empty);
            Assert.That(
                typeof(ClaudeAddAccountService).GetConstructors().Single().GetParameters()
                    .Select(parameter => parameter.ParameterType.Name),
                Has.None.Contain("History").And.None.EqualTo(nameof(ClaudeDesktopSwitchService))
            );
            Assert.That(fixture.Store.Operations, Has.None.Contain("history"));
        }
    }

    private static async Task<ClaudeAddAccountSession> StartAndCancelWithCommitFailureAsync(Fixture fixture) {
        await fixture.Service.StartAsync(null, true, CancellationToken.None);
        fixture.Store.ThrowOnCommitTransaction = true;
        await fixture.Service.CancelAsync(CancellationToken.None);
        ClaudeAddAccountSession pending = fixture.Repository.AddAccountSession!;
        Assert.That(pending.FailureCode, Is.EqualTo("clear_cleanup_pending"));
        return pending;
    }

    private static List<ClaudeAddAccountSession.PendingClearCleanup> CreatePendingCleanups(
        ClaudeAddAccountSession template,
        int count
    ) {
        return Enumerable.Range(0, count)
            .Select(_ => new ClaudeAddAccountSession.PendingClearCleanup(
                Guid.NewGuid(),
                template.DataRootFingerprint,
                template.RootBinding
            ))
            .ToList();
    }

    private static async Task<Fixture> StartUnsavedAsync(string? alias) {
        Fixture fixture = CreateUnsavedIdentityFixture();
        ClaudeAddAccountService.StartResult started = await fixture.Service.StartAsync(alias, true, CancellationToken.None);
        Assert.That(started.Outcome, Is.EqualTo(ClaudeAddAccountService.StartOutcome.Started));
        return fixture;
    }

    private static void SignIn(Fixture fixture, string accountUuid, string organizationUuid, string token) {
        ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot(accountUuid, token);
        fixture.Store.CurrentSnapshot = snapshot;
        fixture.Store.CurrentCandidates = [new(token, "oauth:tokenCacheV2")];
        fixture.Store.SetCandidates(snapshot, token);
        fixture.OAuth.ProfileResults[token] = ClaudeTestData.VerifiedProfile(accountUuid, organizationUuid);
    }

    private static Fixture CreateSavedIdentityFixture() {
        Guid profileId = Guid.NewGuid();
        ClaudeAccountProfile profile = ClaudeTestData.CreateProfile(profileId, "account-a", "org-a", alias: OriginalAlias);
        ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeTestAccountRepository repository = new(profile);
        repository.AddSnapshot(profileId, snapshot);
        Fixture fixture = CreateFixture(repository, profileId);
        fixture.Store.CurrentSnapshot = snapshot;
        fixture.Store.CurrentCandidates = [new("token-a", "oauth:tokenCacheV2")];
        fixture.Store.SetCandidates(snapshot, "token-a");
        fixture.OAuth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        return fixture;
    }

    private static Fixture CreateUnsavedIdentityFixture() {
        Fixture fixture = CreateFixture(new(), Guid.Empty);
        SignIn(fixture, "account-x", "org-x", "token-x");
        return fixture;
    }

    private static Fixture CreateFixture(ClaudeTestAccountRepository repository, Guid profileId) {
        ClaudeTestInstallationLocator locator = new();
        ClaudeTestProfileStore store = new();
        ClaudeTestOAuthClient oauth = new();
        ClaudeTestProcessController process = new() {
            Status = IClaudeDesktopProcessController.ProcessStatus.Running
        };
        ClaudeTestClock clock = new();
        ClaudeTestFingerprinter fingerprinter = new();
        ClaudeOperationGate gate = ClaudeTestData.CreateOperationGate();
        ClaudeAccountService accounts = new(repository, locator, process, store, oauth, fingerprinter, gate, clock);
        ClaudeTestSessionEndingState sessionEnding = new();
        ClaudeAddAccountService service = new(
            repository,
            locator,
            process,
            store,
            oauth,
            fingerprinter,
            accounts,
            gate,
            clock,
            sessionEnding
        );
        return new(service, repository, locator, store, oauth, process, profileId, accounts, clock, sessionEnding);
    }

    private static ClaudeSwitchTransaction CreatePendingTransaction() {
        return new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1,
            1,
            ClaudeTestData.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.Prepared,
            ClaudeTestData.Now.AddMinutes(-1),
            ClaudeTestData.Now,
            null
        );
    }

    private sealed record Fixture(
        ClaudeAddAccountService Service,
        ClaudeTestAccountRepository Repository,
        ClaudeTestInstallationLocator Locator,
        ClaudeTestProfileStore Store,
        ClaudeTestOAuthClient OAuth,
        ClaudeTestProcessController Process,
        Guid ProfileId,
        ClaudeAccountService Accounts,
        ClaudeTestClock Clock,
        ClaudeTestSessionEndingState SessionEnding
    );
}
