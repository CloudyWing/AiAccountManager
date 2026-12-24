using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Claude;

[TestFixture]
public sealed class ClaudeDesktopSwitchServiceTests {
    [TestCase("source-directory-missing")]
    [TestCase("index-path-is-file")]
    [TestCase("source-index-too-large")]
    [TestCase("source-index-entry-unsupported")]
    [TestCase("source-index-json-invalid")]
    [TestCase("source-index-session-id-invalid")]
    [TestCase("source-path-unsafe")]
    [TestCase("source-directory-unreadable")]
    [TestCase("source-unreadable")]
    [TestCase("transcript-root-unavailable")]
    [TestCase("transcript-root-missing")]
    [TestCase("transcript-missing")]
    [TestCase("transcript-not-unique")]
    [TestCase("transcript-unreadable")]
    [TestCase("transcript-root-unreadable")]
    [TestCase("history-source-binding-unknown")]
    [TestCase("unrecognized-code")]
    [TestCase(null)]
    [TestCase(" ")]
    public async Task PreviewSwitchAsync_HistoryFailureCode_ShowsSingleMessageWithoutCode(string? failureCode) {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.HistoryStore!.ValidationOverride = new(
            IClaudeSessionHistoryStore.ValidationStatus.MissingDirectory, 0, failureCode
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.HistoryUnavailable));
        Assert.That(preview.Message, Is.EqualTo("無法讀取來源帳號的 Code Session 資料，未開始切換。"));
        Assert.That(preview.Message, Does.Not.Contain("原因代碼"));
        if (!string.IsNullOrWhiteSpace(failureCode)) {
            Assert.That(preview.Message, Does.Not.Contain(failureCode));
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_AndSwitchAsync_CompleteAuthOnlyTransaction() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.True);
        Assert.That(preview.RequiresHistoryOverwrite, Is.False);
        Assert.That(preview.SourceSessionCount, Is.Null);
        Assert.That(preview.TargetSessionCount, Is.Null);
        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
        Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-b"));
        Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(1));
        Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        Assert.That(fixture.Process.Operations.IndexOf("close"), Is.LessThan(fixture.Process.Operations.IndexOf("launch")));
        Assert.That(fixture.Repository.Profiles.Single(profile => profile.ProfileId == fixture.ProfileA.ProfileId).ProfileRevision,
            Is.EqualTo(2));
    }

    [Test]
    public async Task PreviewAndSwitchAsync_AcceptsVerifiedMsixSourceAfterPackageVersionUpdate() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeDesktopRootBinding.Observation currentObservation = ClaudeTestData.Observation with {
            PackageFullName = "Claude.Package_2.0.0.0_x64__abcd1234wxyz1"
        };
        IClaudeDesktopInstallationLocator.Installation currentInstallation = ClaudeTestData.Installation with {
            Observation = currentObservation,
            Binding = null
        };
        fixture.Locator.Result = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            currentInstallation,
            null
        );
        fixture.Locator.ObservationResult = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            currentObservation,
            null,
            currentInstallation
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-b"));
            Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(1));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
            Assert.That(fixture.Locator.ResolveBoundCallCount, Is.GreaterThan(1));
        });
    }

    [Test]
    public async Task SwitchAsync_StopsBeforeRestoreWhenPackageVersionChangesAfterPreview() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeDesktopRootBinding.Observation versionTwo = ClaudeTestData.Observation with {
            PackageFullName = "Claude.Package_2.0.0.0_x64__abcd1234wxyz1"
        };
        IClaudeDesktopInstallationLocator.Installation currentInstallation = ClaudeTestData.Installation with {
            Observation = versionTwo,
            Binding = null
        };
        fixture.Locator.Result = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            currentInstallation,
            null
        );
        fixture.Locator.ObservationResult = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            versionTwo,
            null,
            currentInstallation
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.Locator.OnResolveBound = () => {
            if (fixture.Locator.ResolveBoundCallCount == 1) {
                ClaudeDesktopRootBinding.Observation versionThree = versionTwo with {
                    PackageFullName = "Claude.Package_3.0.0.0_x64__abcd1234wxyz1"
                };
                fixture.Locator.Result = new(
                    IClaudeDesktopInstallationLocator.LocateStatus.Found,
                    currentInstallation with { Observation = versionThree },
                    null
                );
            }
        };

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("apply"));
            Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task PreviewSwitchAsync_F002_RejectsLegacySnapshotWithoutCookieSidecarExistenceEvidence() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.AddSnapshot(
            fixture.ProfileB.ProfileId,
            fixture.SnapshotB with {
                CookieWriteAheadLog = null,
                CookieSharedMemory = null,
                CookieSidecarSnapshotVersion = 0
            }
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetBindingMismatch));
        Assert.That(preview.Message, Does.Contain("請用「新增帳號」重新登入此帳號"));
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(fixture.HistoryStore!.Operations, Is.Empty);
    }

    [Test]
    public async Task SwitchAsync_T303_PersistsHistoryPreparationStartedBeforeTheHistoryAdapterRuns() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeSwitchTransaction.Stage? stageAtPrepare = null;
        fixture.HistoryStore!.BeforePrepare = () => stageAtPrepare = fixture.Repository.Transaction!.CurrentStage;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(stageAtPrepare, Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryPreparationStarted));
        Assert.That(fixture.Repository.SaveTransactionCallCount, Is.GreaterThan(0));
        Assert.That(fixture.HistoryStore.Operations.IndexOf("prepare"), Is.GreaterThan(0));
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] { ClaudeSessionHistoryCleanupIntent.Committed })
        );
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_F005T303_CleansPartialHistoryPreparationAfterCancellationAndRestart() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        using CancellationTokenSource cancellation = new();
        ClaudeSwitchTransaction.Stage? stageAtPayload = null;
        fixture.HistoryStore!.ThrowOnCommit = true;
        fixture.HistoryStore.AfterPreparationPayload = _ => {
            stageAtPayload = fixture.Repository.Transaction!.CurrentStage;
            cancellation.Cancel();
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult interrupted = await fixture.Switches
            .SwitchAsync(preview, cancellation.Token);

        Assert.That(interrupted.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(stageAtPayload, Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryPreparationStarted));
        Assert.That(interrupted.Transaction!.RecoveryFromStage,
            Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryPreparationStarted));
        Assert.That(fixture.HistoryStore.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "old-b-session" }));
        Assert.That(fixture.HistoryStore.Operations, Does.Not.Contain("apply"));
        Assert.That(fixture.HistoryStore.Operations, Does.Not.Contain("restore-history"));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);

        fixture.HistoryStore.ThrowOnCommit = false;
        ClaudeDesktopSwitchService restartedService = CreateSwitchService(fixture);
        ClaudeDesktopSwitchService.SwitchResult recovered = await restartedService
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(recovered.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(recovered.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
        Assert.That(fixture.HistoryStore.CommitCallCount, Is.EqualTo(2));
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] {
                ClaudeSessionHistoryCleanupIntent.Preparation,
                ClaudeSessionHistoryCleanupIntent.Preparation
            })
        );
        Assert.That(fixture.HistoryStore.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "old-b-session" }));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task PreviewSwitchAsync_BlocksWhenRecoveryJournalIsPending() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = new(
            Guid.NewGuid(),
            fixture.ProfileA.ProfileId,
            fixture.ProfileB.ProfileId,
            fixture.ProfileA.ProfileRevision,
            fixture.ProfileB.ProfileRevision,
            ClaudeTestData.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired,
            ClaudeTestData.Now.AddMinutes(-2),
            ClaudeTestData.Now,
            "synthetic_failure",
            ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.RecoveryRequired));
        Assert.That(fixture.ProfileStore.ReadCurrentCallCount, Is.Zero);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
    }

    [Test]
    public async Task PreviewSwitchAsync_PendingAddAccountSession_ReturnsAddAccountInProgress() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.AddAccountSession = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            ClaudeTestData.Installation.InstallationId,
            ClaudeTestData.Installation.DataRootFingerprint,
            ClaudeTestData.Binding,
            null,
            null,
            null,
            ClaudeAddAccountSession.Stage.AwaitingSignIn,
            null,
            ClaudeTestData.Now.AddMinutes(-1),
            ClaudeTestData.Now,
            null
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.AddAccountInProgress));
        Assert.That(preview.Message, Is.EqualTo("新增帳號進行中，完成或取消後才能切換帳號。"));
        Assert.That(fixture.ProfileStore.ReadCurrentCallCount, Is.Zero);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
    }

    [Test]
    public async Task PreviewSwitchAsync_AddAccountSessionLoadFails_ReturnsBlockedWithoutClosingDesktop() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.ThrowOnLoadAddAccountSession = true;

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.Blocked));
        Assert.That(preview.Message, Is.EqualTo("無法確認是否有進行中的新增帳號流程。"));
        Assert.That(fixture.ProfileStore.ReadCurrentCallCount, Is.Zero);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
    }

    [Test]
    public async Task PreviewSwitchAsync_DoesNotPrepareHistoryWhenCurrentOrganizationCandidatesAreAmbiguous() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.ProfileStore.CurrentCandidates = [
            new("token-org-a", "oauth:tokenCache"),
            new("token-org-b", "oauth:tokenCacheV2")
        ];
        fixture.OAuth.ProfileResults["token-org-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        fixture.OAuth.ProfileResults["token-org-b"] = ClaudeTestData.VerifiedProfile("account-a", "org-b");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(preview.CanProceed, Is.False);
        Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.IdentityUnavailable));
        Assert.That(fixture.HistoryStore!.Operations, Is.Empty);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
    }

    [Test]
    public async Task SwitchAsync_RejectsPreviewAfterProfileRevisionChanges() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        ClaudeAccountProfile updatedTarget = fixture.Repository.Profiles.Single(
            profile => profile.ProfileId == fixture.ProfileB.ProfileId
        ) with { Alias = "Updated", ProfileRevision = fixture.ProfileB.ProfileRevision + 1 };
        fixture.Repository.Profiles[fixture.Repository.Profiles.FindIndex(
            profile => profile.ProfileId == fixture.ProfileB.ProfileId
        )] = updatedTarget;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Rejected));
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
    }

    [Test]
    public async Task SwitchAsync_DoesNotWriteTargetWhenDesktopCannotCloseGracefully() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.Process.CloseResult = false;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.ProfileStore.CurrentSnapshot, Is.SameAs(fixture.SnapshotA));
        Assert.That(fixture.HistoryStore!.Operations, Does.Not.Contain("prepare"));
    }

    [Test]
    public async Task SwitchAsync_RechecksProcessAfterCloseAndClosesUnexpectedNewProcessBeforeRollback() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.Process.SetStatusSequence(
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.Running
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(2));
        Assert.That(fixture.HistoryStore!.Operations, Does.Not.Contain("apply"));
        Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        Assert.That(fixture.Process.Operations.Count(operation => operation == "process-status"), Is.GreaterThanOrEqualTo(6));
    }

    [Test]
    public async Task SwitchAsync_StopsBeforeHistoryWriteWhenProcessStatusBecomesUnknown() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.Process.SetStatusSequence(
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.Unknown
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(result.Transaction!.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryApplyStarted));
        Assert.That(fixture.HistoryStore!.Operations, Does.Not.Contain("apply"));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
    }

    [Test]
    public async Task SwitchAsync_DoesNotWriteRollbackDataWhenUnexpectedProcessCannotClose() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.Process.SetStatusSequence(
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.Running
        );
        fixture.Process.SetCloseResultSequence(true, false);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(result.Transaction!.FailureCode, Is.EqualTo("rollback:rollback_close_timeout"));
        Assert.That(result.Message, Is.EqualTo("復原未完成：Claude Desktop 仍在執行或無法確認已結束，請先正常結束 Claude Desktop 後按「重試復原」。"));
        Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(2));
        Assert.That(fixture.HistoryStore!.Operations, Does.Not.Contain("restore-history"));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
    }

    [Test]
    public async Task SwitchAsync_RestoresTargetHistoryWhenApplyFailsAfterWrite() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.HistoryStore!.ThrowOnApplyAfterWrite = true;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
        Assert.That(fixture.HistoryStore.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "old-b-session" }));
        Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        Assert.That(fixture.HistoryStore.Operations, Does.Contain("restore-history"));
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] { ClaudeSessionHistoryCleanupIntent.RestoreVerified })
        );
    }

    [Test]
    public async Task SwitchAsync_PreservesRecoveryJournalWhenHistoryRollbackFails() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        fixture.HistoryStore!.ThrowOnApplyAfterWrite = true;
        fixture.HistoryStore.ThrowOnRestore = true;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(result.Transaction.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryApplyStarted));
        Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
    }

    [Test]
    public async Task SwitchAsync_RollsBackSourceWhenTargetIdentityCannotBeVerifiedAfterLaunch() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.SetProfileSequence(
            "token-b",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-other", "org-other")
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
        Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(2));
        Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(2));
    }

    [Test]
    public async Task SwitchAsync_PersistsRecoveryJournalWhenSourceRestoreFails() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.ThrowOnRestore = true;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);
        ClaudeAccountService accountService = CreateAccountService(fixture);
        ClaudeAccountService.PageState pageState = await accountService.GetPageStateAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(result.Transaction.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted));
        Assert.That(pageState.RecoveryRequired, Is.True);
        Assert.That(pageState.CurrentIdentity.Status, Is.EqualTo(ClaudeAccountService.IdentityStatus.RecoveryRequired));
    }

    [TestCase("desktop-not-stopped", "Claude Desktop 尚未完全結束，請先正常結束 Claude Desktop 後按「重試復原」。")]
    [TestCase("running-installation-mismatch", "Claude Desktop 尚未完全結束，請先正常結束 Claude Desktop 後按「重試復原」。")]
    [TestCase("source-changed", "Claude Desktop 尚未完全結束，請先正常結束 Claude Desktop 後按「重試復原」。")]
    [TestCase("multiple-data-roots", "找到多份 Claude Desktop 安裝或資料，請確認只保留一份後按「重試復原」。")]
    [TestCase("installation-id-mismatch", "找到多份 Claude Desktop 安裝或資料，請確認只保留一份後按「重試復原」。")]
    [TestCase("data-layout-unknown", "Claude Desktop 的資料已變動，無法自動復原，原資料已保留。")]
    [TestCase("local-state-changed", "Claude Desktop 的資料已變動，無法自動復原，原資料已保留。")]
    [TestCase("data-root-changed", "Claude Desktop 的資料已變動，無法自動復原，原資料已保留。")]
    [TestCase("binding-invalid", "Claude Desktop 的資料已變動，無法自動復原，原資料已保留。")]
    [TestCase(
        "source-identity-unknown",
        "無法確認原 Claude Desktop 的來源，請確認使用切換時的 Windows 使用者登入，稍後按「重試復原」。"
    )]
    [TestCase("unrecognized-code", "無法確認原 Claude Desktop 安裝，請稍後按「重試復原」。")]
    [TestCase(null, "無法確認原 Claude Desktop 安裝，請稍後按「重試復原」。")]
    public async Task RecoverPendingSwitchAsync_LocatorFails_PreservesFailureCodeAndShowsActionableMessage(
        string? locatorCode, string expectedMessage
    ) {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture);
        fixture.Locator.Result = new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, locatorCode);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(result.Transaction.FailureCode, Is.EqualTo($"installation_unavailable:{locatorCode ?? "unknown"}"));
        Assert.That(result.Message, Is.EqualTo(expectedMessage));
        if (locatorCode is not null) {
            Assert.That(result.Message, Does.Not.Contain(locatorCode));
        }
    }

    [TestCase("close-timeout", "rollback_close_timeout")]
    [TestCase("still-running", "rollback_process_still_running")]
    [TestCase("status-unknown", "process_status_unknown")]
    public async Task RecoverPendingSwitchAsync_DesktopCannotBeStopped_ShowsCloseDesktopMessage(
        string scenario, string expectedFailureCode
    ) {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture);
        switch (scenario) {
            case "close-timeout":
                fixture.Process.SetStatusSequence(IClaudeDesktopProcessController.ProcessStatus.Running);
                fixture.Process.CloseResult = false;
                break;
            case "still-running":
                fixture.Process.SetStatusSequence(
                    IClaudeDesktopProcessController.ProcessStatus.Running,
                    IClaudeDesktopProcessController.ProcessStatus.Running
                );
                break;
            default:
                fixture.Process.SetStatusSequence(IClaudeDesktopProcessController.ProcessStatus.Unknown);
                break;
        }

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
        Assert.That(result.Transaction!.FailureCode, Is.EqualTo(expectedFailureCode));
        Assert.That(result.Message, Is.EqualTo("復原未完成：Claude Desktop 仍在執行或無法確認已結束，請先正常結束 Claude Desktop 後按「重試復原」。"));
        Assert.That(result.Message, Does.Not.Contain(expectedFailureCode));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_AcceptsUpdatedPackageVersionForSameBoundFamily() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture);
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        ClaudeDesktopRootBinding.Observation currentObservation = ClaudeTestData.Observation with {
            PackageFullName = "Claude.Package_2.0.0.0_x64__abcd1234wxyz1"
        };
        fixture.Locator.Result = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            ClaudeTestData.Installation with { Observation = currentObservation, Binding = null },
            null
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_SameInstallationRunning_ClosesBeforeResolvingAndRestores() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture);
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        int closeCountAtResolve = -1;
        fixture.Locator.OnResolveBound = () => closeCountAtResolve = fixture.Process.CloseCallCount;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(closeCountAtResolve, Is.EqualTo(1));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_DifferentInstallationRunning_DoesNotCloseOrRestore() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture);
        ClaudeDesktopRootBinding.Observation other = ClaudeTestData.Observation with { InstallationId = "other" };
        fixture.Locator.ObservationResult = new(
            IClaudeDesktopInstallationLocator.LocateStatus.Found,
            other,
            null,
            ClaudeTestData.Installation with { InstallationId = "other", Observation = other }
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(result.Transaction.FailureCode, Is.EqualTo("installation_unavailable:running-installation-mismatch"));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RestoresSourceAndTerminatesJournal() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = new(
            Guid.NewGuid(),
            fixture.ProfileA.ProfileId,
            fixture.ProfileB.ProfileId,
            fixture.ProfileA.ProfileRevision,
            fixture.ProfileB.ProfileRevision,
            ClaudeTestData.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired,
            ClaudeTestData.Now.AddMinutes(-2),
            ClaudeTestData.Now,
            "target_identity_unverified",
            ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted,
            ProvenanceSchemaVersion: 1,
            RootBinding: ClaudeTestData.Binding
        );
        fixture.Repository.Transaction = pending;
        // 前一個程序已準備的逐檔交易證據保存在磁碟上，重啟後仍可用來回復來源帳號。
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
        Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_CommittedCleanupWhileRunning_CommitsMatchingInstallation() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreateCommittedCleanupPendingTransaction(fixture);
        fixture.Locator.Result = new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, "desktop-not-stopped");
        fixture.Locator.ObservationResult = new(IClaudeDesktopInstallationLocator.LocateStatus.Found,
            ClaudeTestData.Observation, null, ClaudeTestData.Installation with { Binding = null });

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_CommittedCleanupWhileRunning_RejectsDifferentInstallation() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreateCommittedCleanupPendingTransaction(fixture);
        fixture.Locator.Result = new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, "desktop-not-stopped");
        fixture.Locator.ObservationResult = new(IClaudeDesktopInstallationLocator.LocateStatus.Found,
            ClaudeTestData.Observation with { InstallationId = "different" }, null, ClaudeTestData.Installation);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.CleanupPending));
        Assert.That(result.Message, Does.Contain("無法確認原 Claude Desktop 安裝"));
        Assert.That(result.Message, Does.Not.Contain("cleanup:"));
    }

    [Test]
    public async Task SwitchAsync_CommittedCleanupWhileRunning_CommitsAfterLaunch() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches.PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.SwitchAsync(preview, CancellationToken.None);

        Assert.That(fixture.Process.Status, Is.EqualTo(IClaudeDesktopProcessController.ProcessStatus.Running));
        Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
    }

    [Test]
    public async Task PreviewSwitchAsync_RetriesCommittedCleanupBeforeAllowingNewSwitch() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreateCommittedCleanupPendingTransaction(fixture);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        fixture.HistoryStore!.ThrowOnCommit = true;

        ClaudeDesktopSwitchService.SwitchPreview blockedPreview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileA.ProfileId, CancellationToken.None);

        Assert.That(blockedPreview.CanProceed, Is.False);
        Assert.That(blockedPreview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.CleanupPending));
        Assert.That(fixture.Repository.Transaction!.CurrentStage,
            Is.EqualTo(ClaudeSwitchTransaction.Stage.CommittedCleanupPending));
        Assert.That(fixture.ProfileStore.CurrentSnapshot, Is.SameAs(fixture.SnapshotB));
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);

        fixture.HistoryStore.ThrowOnCommit = false;
        ClaudeDesktopSwitchService.SwitchPreview readyPreview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileA.ProfileId, CancellationToken.None);

        Assert.That(readyPreview.CanProceed, Is.True);
        Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
        Assert.That(fixture.HistoryStore.Operations.Count(operation => operation == "commit-history"), Is.EqualTo(2));
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] {
                ClaudeSessionHistoryCleanupIntent.Committed,
                ClaudeSessionHistoryCleanupIntent.Committed
            })
        );
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RetriesCleanupWithoutRollingBackCommittedTarget() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreateCommittedCleanupPendingTransaction(fixture);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        fixture.HistoryStore!.ThrowOnCommit = true;

        ClaudeDesktopSwitchService.SwitchResult pendingResult = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(pendingResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.CleanupPending));
        Assert.That(fixture.Repository.Transaction!.CurrentStage,
            Is.EqualTo(ClaudeSwitchTransaction.Stage.CommittedCleanupPending));
        Assert.That(fixture.ProfileStore.CurrentSnapshot, Is.SameAs(fixture.SnapshotB));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] { ClaudeSessionHistoryCleanupIntent.Committed })
        );

        fixture.HistoryStore.ThrowOnCommit = false;
        ClaudeDesktopSwitchService.SwitchResult committedResult = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(committedResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(committedResult.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
        Assert.That(fixture.ProfileStore.CurrentSnapshot, Is.SameAs(fixture.SnapshotB));
        Assert.That(fixture.ProfileStore.RestoreCallCount, Is.Zero);
        Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] {
                ClaudeSessionHistoryCleanupIntent.Committed,
                ClaudeSessionHistoryCleanupIntent.Committed
            })
        );
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RetriesHistoryCleanupWhenTerminalJournalSaveFailed() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreateCommittedCleanupPendingTransaction(fixture);
        fixture.Repository.ThrowOnCommittedTransactionSave = true;

        ClaudeDesktopSwitchService.SwitchResult firstResult = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(firstResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.CleanupPending));
        Assert.That(fixture.Repository.Transaction!.CurrentStage,
            Is.EqualTo(ClaudeSwitchTransaction.Stage.CommittedCleanupPending));
        Assert.That(fixture.HistoryStore!.CommitCallCount, Is.EqualTo(1));

        fixture.Repository.ThrowOnCommittedTransactionSave = false;
        ClaudeDesktopSwitchService.SwitchResult retryResult = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(retryResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(retryResult.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.Committed));
        Assert.That(fixture.HistoryStore.CommitCallCount, Is.EqualTo(2));
        Assert.That(
            fixture.HistoryStore.CommitIntents,
            Is.EqualTo(new[] {
                ClaudeSessionHistoryCleanupIntent.Committed,
                ClaudeSessionHistoryCleanupIntent.Committed
            })
        );
    }

    [Test]
    public async Task SwitchAsync_OverwritesHistoryAndPreservesSharedTranscriptForA10B20A20() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        ClaudeDesktopSwitchService.SwitchPreview toB = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        Assert.That(toB.RequiresHistoryOverwrite, Is.True);
        Assert.That(toB.SourceSessionCount, Is.EqualTo(1));
        Assert.That(toB.TargetSessionCount, Is.EqualTo(1));
        ClaudeDesktopSwitchService.SwitchResult firstResult = await fixture.Switches
            .SwitchAsync(toB, CancellationToken.None);

        Assert.That(firstResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(fixture.HistoryStore!.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "shared-session" }));
        Assert.That(fixture.HistoryStore.TranscriptTurns["shared-session"], Is.EqualTo(10));
        Assert.That(fixture.HistoryStore.TranscriptBytes["shared-session"], Is.EqualTo(fixture.TranscriptAtTenTurns));

        fixture.HistoryStore.ContinueTranscript("shared-session", 20);
        byte[] transcriptAtTwentyTurns = fixture.HistoryStore.TranscriptBytes["shared-session"].ToArray();
        ClaudeDesktopSwitchService.SwitchPreview toA = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileA.ProfileId, CancellationToken.None);
        ClaudeDesktopSwitchService.SwitchResult secondResult = await fixture.Switches
            .SwitchAsync(toA, CancellationToken.None);

        Assert.That(secondResult.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(fixture.HistoryStore.GetIndex("account-a", "org-a"), Is.EqualTo(new[] { "shared-session" }));
        Assert.That(fixture.HistoryStore.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "shared-session" }));
        Assert.That(fixture.HistoryStore.TranscriptTurns["shared-session"], Is.EqualTo(20));
        Assert.That(fixture.HistoryStore.TranscriptBytes["shared-session"], Is.EqualTo(transcriptAtTwentyTurns));

        fixture.HistoryStore.ContinueTranscript("shared-session", 21);
        Assert.That(fixture.HistoryStore.TranscriptTurns["shared-session"], Is.EqualTo(21));
        Assert.That(fixture.HistoryStore.GetIndex("account-a", "org-a"), Is.EqualTo(new[] { "shared-session" }));
        Assert.That(fixture.HistoryStore.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "shared-session" }));
        Assert.That(fixture.HistoryStore.TranscriptBytes["old-b-session"], Is.EqualTo(fixture.OldTargetTranscript));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RollbackStepCode_RecordsBindingRevalidationFailure() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture) with { FailureCode = "installation_unavailable" };
        int resolveCount = 0;
        fixture.Locator.OnResolveBound = () => {
            if (++resolveCount == 2) {
                fixture.Locator.Result = new(IClaudeDesktopInstallationLocator.LocateStatus.Unknown, null, null);
            }
        };

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Transaction!.FailureCode, Is.EqualTo("rollback:rollback_binding_revalidation_failed"));
        Assert.That(fixture.Repository.Transaction!.FailureCode, Is.EqualTo(result.Transaction.FailureCode));
        Assert.That(result.Message, Is.EqualTo("復原未完成，請稍後重試；仍失敗時請保留 Claude Desktop 資料。"));
        Assert.That(result.Message, Does.Not.Contain("rollback"));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RollbackStepCode_RecordsExceptionTypeWithoutMessage() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture) with {
            FailureCode = "installation_unavailable",
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.HistoryPreparationStarted
        };
        fixture.HistoryStore!.ThrowOnCommit = true;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Transaction!.FailureCode, Is.EqualTo("rollback:IOException"));
        Assert.That(result.Transaction.FailureCode, Does.Not.Contain("Synthetic"));
        Assert.That(fixture.Repository.Transaction!.FailureCode, Is.EqualTo(result.Transaction.FailureCode));
        Assert.That(result.Message, Does.Not.Contain("IOException"));
        Assert.That(result.Message, Is.EqualTo("復原未完成，請稍後重試；仍失敗時請保留 Claude Desktop 資料。"));
    }

    [TestCase("source-revision", "rollback:source_profile_revision_changed")]
    [TestCase("target-revision", "rollback:target_profile_revision_changed")]
    [TestCase("source-binding", "rollback:source_profile_binding_changed")]
    [TestCase("target-binding", "rollback:target_profile_binding_changed")]
    public async Task RollbackProfileCheck_ChangedProfile_RecordsSpecificFailure(string change, string expected) {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture);
        bool source = change.StartsWith("source", StringComparison.Ordinal);
        int index = fixture.Repository.Profiles.FindIndex(profile => profile.ProfileId ==
            (source ? fixture.ProfileA.ProfileId : fixture.ProfileB.ProfileId));
        ClaudeAccountProfile profile = fixture.Repository.Profiles[index];
        fixture.Repository.Profiles[index] = change.EndsWith("revision", StringComparison.Ordinal)
            ? profile with { ProfileRevision = profile.ProfileRevision + 1 }
            : profile with { BindingId = Guid.NewGuid() };

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Transaction!.FailureCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task SwitchAsync_SourceCaptureRevision_PersistsCapturedVersion() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.SwitchAsync(preview, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.Succeeded));
        Assert.That(result.Transaction!.SourceProfileRevision, Is.EqualTo(fixture.ProfileA.ProfileRevision + 1));
        Assert.That(fixture.Repository.Profiles.Single(p => p.ProfileId == fixture.ProfileA.ProfileId).ProfileRevision,
            Is.EqualTo(result.Transaction.SourceProfileRevision));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_SourceCaptureRevision_UnchangedVersionRollsBack() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.DesktopClosed
        };

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
    }

    [TestCase(ClaudeSwitchTransaction.Stage.DesktopClosed, 1, true)]
    [TestCase(ClaudeSwitchTransaction.Stage.DesktopClosed, 2, false)]
    [TestCase(ClaudeSwitchTransaction.Stage.SourceCaptured, 1, false)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted, 1, false)]
    public async Task RecoverPendingSwitchAsync_SourceCaptureRevision_RestrictsRecovery(
        ClaudeSwitchTransaction.Stage recoveryStage, int increment, bool allowed
    ) {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.Transaction = CreatePendingRecoveryTransaction(fixture) with { RecoveryFromStage = recoveryStage };
        int index = fixture.Repository.Profiles.FindIndex(p => p.ProfileId == fixture.ProfileA.ProfileId);
        fixture.Repository.Profiles[index] = fixture.ProfileA with { ProfileRevision = fixture.ProfileA.ProfileRevision + increment };

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        if (allowed) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        } else {
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("rollback:source_profile_revision_changed"));
        }
    }

    [Test]
    public async Task SwitchAsync_TargetIdentityFailsAndRestoreFails_KeepsSwitchFailureCodeAcrossRetries() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.SetProfileSequence(
            "token-b",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-other", "org-other")
        );
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult first = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);
        ClaudeDesktopSwitchService.SwitchResult second = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(first.Transaction!.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.TargetLaunched));
            Assert.That(first.Transaction.FailureCode, Is.EqualTo("rollback:IOException"));
            Assert.That(first.Transaction.SwitchFailureCode, Is.EqualTo("target_identity_unverified:mismatch"));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(second.Transaction!.FailureCode, Is.EqualTo("rollback:IOException"));
            Assert.That(second.Transaction.SwitchFailureCode, Is.EqualTo("target_identity_unverified:mismatch"));
            Assert.That(fixture.Repository.Transaction!.SwitchFailureCode, Is.EqualTo("target_identity_unverified:mismatch"));
            Assert.That(fixture.ProfileStore.ReplaceExternalLiveChangesRequests, Is.All.True);
            Assert.That(fixture.ProfileStore.ReplaceExternalLiveChangesRequests, Has.Count.EqualTo(2));
        }

        fixture.ProfileStore.ThrowOnRestoreTransaction = false;
        ClaudeDesktopSwitchService.SwitchResult third = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(third.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(third.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:mismatch"));
    }

    [Test]
    public async Task SwitchAsync_TargetCandidateRejectedAndRestoreFails_RetryRollsBackWithRejectedMessage() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-revoked");
        fixture.OAuth.SetProfileSequence(
            "token-b-revoked",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.Unauthorized, null, null, null, null, null)
        );
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        ClaudeDesktopSwitchService.SwitchResult first = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);
        fixture.ProfileStore.ThrowOnRestoreTransaction = false;

        ClaudeDesktopSwitchService.SwitchResult retried = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(first.Transaction!.SwitchFailureCode, Is.EqualTo("target_identity_unverified:rejected"));
            Assert.That(retried.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(retried.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:rejected"));
            Assert.That(retried.Message, Is.EqualTo(
                "目標帳號保存的登入資料已失效，已還原原帳號。請用「新增帳號」重新登入目標帳號。"
            ));
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasRejectedCandidate_BlocksWithoutClosingDesktop() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-revoked");
        fixture.OAuth.ProfileResults["token-b-revoked"] = new(
            IClaudeOAuthClient.Outcome.Unauthorized, null, null, null, null, null
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.ReauthenticationRequired));
            Assert.That(preview.Message, Is.EqualTo(
                "目標帳號保存的登入資料已失效，請用「新增帳號」重新登入此帳號。"
            ));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasRateLimitedCandidate_ReportsIdentityUnavailable() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-limited");
        fixture.OAuth.ProfileResults["token-b-limited"] = new(
            IClaudeOAuthClient.Outcome.RateLimited, null, null, null, null, null
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityUnavailable));
            Assert.That(preview.Message, Is.EqualTo("目前無法確認目標帳號的身分，請稍後再試。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_AllTargetCandidatesVerifiedAndMatching_IsReady() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-second");
        fixture.OAuth.ProfileResults["token-b-second"] = ClaudeTestData.VerifiedProfile("account-b", "org-b");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.Ready));
        }
    }

    [Test]
    public async Task SwitchAsync_TargetCandidateRejectedAfterLaunch_RollsBackWithRejectedCodeAndMessage() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-revoked");
        fixture.OAuth.SetProfileSequence(
            "token-b-revoked",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.Unauthorized, null, null, null, null, null)
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:rejected"));
            Assert.That(result.Message, Is.EqualTo(
                "目標帳號保存的登入資料已失效，已還原原帳號。請用「新增帳號」重新登入目標帳號。"
            ));
        }
    }

    [Test]
    public async Task SwitchAsync_TargetCandidateForbiddenAfterLaunch_RollsBackWithRejectedCodeAndMessage() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-forbidden");
        fixture.OAuth.SetProfileSequence(
            "token-b-forbidden",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.Forbidden, null, null, null, null, null)
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:rejected"));
            Assert.That(result.Message, Is.EqualTo(
                "目標帳號保存的登入資料已失效，已還原原帳號。請用「新增帳號」重新登入目標帳號。"
            ));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        }
    }

    [Test]
    public async Task SwitchAsync_TargetCandidateRateLimitedAfterLaunch_RollsBackWithApiErrorCodeAndDefaultMessage() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-limited");
        fixture.OAuth.SetProfileSequence(
            "token-b-limited",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.RateLimited, null, null, null, null, null)
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:api_error"));
            Assert.That(result.Message, Is.EqualTo("Claude 帳號切換失敗，原來源帳號已還原並重新驗證。"));
        }
    }

    [Test]
    public async Task SwitchAsync_TargetOrganizationDiffersAfterLaunch_RollsBackWithOtherAccountCode() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.SetProfileSequence(
            "token-b",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-other")
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:other_account"));
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasForbiddenCandidate_RequiresReauthentication() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-forbidden");
        fixture.OAuth.ProfileResults["token-b-forbidden"] = new(
            IClaudeOAuthClient.Outcome.Forbidden, null, null, null, null, null
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.ReauthenticationRequired));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasNoCandidates_RequiresReauthentication() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB);

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.ReauthenticationRequired));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasMultipleIdentities_ReportsIdentityMismatch() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-other-org");
        fixture.OAuth.ProfileResults["token-b-other-org"] = ClaudeTestData.VerifiedProfile("account-b", "org-other");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityMismatch));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotVerifiesAsOtherAccount_ReportsIdentityMismatch() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.ProfileResults["token-b"] = ClaudeTestData.VerifiedProfile("account-b", "org-other");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityMismatch));
            Assert.That(preview.Message, Is.EqualTo(
                "目標帳號與保存時的身分不一致，請用「新增帳號」重新登入此帳號。"
            ));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_ProfileAccountDiffersFromSnapshotAccount_ReportsIdentityMismatch() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.ProfileResults["token-b"] = ClaudeTestData.VerifiedProfile("account-other", "org-b");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityMismatch));
            Assert.That(preview.Message, Is.EqualTo(
                "目標帳號與保存時的身分不一致，請用「新增帳號」重新登入此帳號。"
            ));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_TargetSnapshotHasNoAccountUuid_ReportsIdentityMismatch() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        int index = fixture.Repository.Profiles.FindIndex(p => p.ProfileId == fixture.ProfileB.ProfileId);
        fixture.Repository.Profiles[index] = fixture.ProfileB with { AccountUuid = "" };
        fixture.Repository.AddSnapshot(
            fixture.ProfileB.ProfileId,
            fixture.SnapshotB with { LastKnownAccountUuid = "" }
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityMismatch));
            Assert.That(preview.Message, Is.EqualTo(
                "目標帳號與保存時的身分不一致，請用「新增帳號」重新登入此帳號。"
            ));
            Assert.That(fixture.OAuth.ProfileTokens, Does.Not.Contain("token-b"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task PreviewSwitchAsync_ProfileRequestThrows_ReportsIdentityUnavailable() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.OAuth.ThrowOnProfile.Add("token-b");

        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.False);
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.TargetIdentityUnavailable));
            Assert.That(preview.Message, Is.EqualTo("目前無法確認目標帳號的身分，請稍後再試。"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task SwitchAsync_LiveConfigHasNoAccountUuidAfterLaunch_RollsBackWithNoAccountUuidCode() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Process.OnLaunch = () => {
            fixture.Process.OnLaunch = null;
            fixture.ProfileStore.CurrentSnapshot = fixture.ProfileStore.CurrentSnapshot! with { LastKnownAccountUuid = "" };
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:no_account_uuid"));
        }
    }

    [Test]
    public async Task SwitchAsync_LiveConfigHasNoTokenCandidatesAfterLaunch_RollsBackWithNoTokenCode() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Process.OnLaunch = () => {
            fixture.Process.OnLaunch = null;
            fixture.ProfileStore.CurrentCandidates = [];
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:no_token"));
            Assert.That(result.Message, Is.EqualTo(
                "目標帳號保存的登入資料已失效，已還原原帳號。請用「新增帳號」重新登入目標帳號。"
            ));
        }
    }

    [Test]
    public async Task SwitchAsync_LiveCandidatesHaveMultipleIdentitiesAfterLaunch_RollsBackWithMultipleIdentitiesCode() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.ProfileStore.SetCandidates(fixture.SnapshotB, "token-b", "token-b-other-org");
        fixture.OAuth.SetProfileSequence(
            "token-b-other-org",
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-b"),
            ClaudeTestData.VerifiedProfile("account-b", "org-other")
        );
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.CanProceed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("target_identity_unverified:multiple_identities"));
            Assert.That(result.Message, Is.EqualTo("Claude 帳號切換失敗，原來源帳號已還原並重新驗證。"));
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityAlreadySource_KeepsConfigAndRestoresOnlyCookies() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetLaunched
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        // 使用者手動登入回來源帳號後，live config 是較新的來源 token，不可被切換開始時的備份覆蓋；
        // Cookie 仍是目標帳號的內容，必須還原為切換前的來源備份。
        ClaudeAccountProfile.DesktopSnapshot refreshedSource = ClaudeTestData.CreateSnapshot("account-a", "token-a-refreshed") with {
            Cookies = [90, 91], CookieJournal = [92], CookieWriteAheadLog = [93], CookieSharedMemory = [94]
        };
        fixture.ProfileStore.CurrentSnapshot = refreshedSource;
        fixture.ProfileStore.CurrentCandidates = [new("token-a-refreshed", "oauth:tokenCacheV2")];
        fixture.OAuth.ProfileResults["token-a-refreshed"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        ClaudeAccountProfile.DesktopSnapshot live = fixture.ProfileStore.CurrentSnapshot!;
        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.Operations, Does.Contain("restore-transaction-cookies"));
            Assert.That(fixture.ProfileStore.Operations, Does.Contain("commit-transaction"));
            Assert.That(live.TokenCacheJson, Is.EqualTo(refreshedSource.TokenCacheJson));
            Assert.That(live.LastKnownAccountUuid, Is.EqualTo(refreshedSource.LastKnownAccountUuid));
            Assert.That(live.Cookies, Is.EqualTo(fixture.SnapshotA.Cookies));
            Assert.That(live.CookieJournal, Is.EqualTo(fixture.SnapshotA.CookieJournal));
            Assert.That(live.CookieWriteAheadLog, Is.EqualTo(fixture.SnapshotA.CookieWriteAheadLog));
            Assert.That(live.CookieSharedMemory, Is.EqualTo(fixture.SnapshotA.CookieSharedMemory));
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityAlreadySource_DesktopCannotStop_DoesNotRestoreCookies() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetLaunched
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        ClaudeAccountProfile.DesktopSnapshot refreshedSource = ClaudeTestData.CreateSnapshot("account-a", "token-a-refreshed");
        fixture.ProfileStore.CurrentSnapshot = refreshedSource;
        fixture.ProfileStore.CurrentCandidates = [new("token-a-refreshed", "oauth:tokenCacheV2")];
        fixture.OAuth.ProfileResults["token-a-refreshed"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        // 復原開始時 Desktop 已結束，寫入 auth 前的重查卻無法確認 Desktop 狀態。
        fixture.Process.SetStatusSequence(
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.Unknown
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("rollback:rollback_process_not_stopped_before_auth_restore"));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction-cookies"));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.CurrentSnapshot, Is.SameAs(refreshedSource));
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityAlreadySource_CookieRestoreFails_RetryRestoresOnlyCookies() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetLaunched
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        ClaudeAccountProfile.DesktopSnapshot refreshedSource = ClaudeTestData.CreateSnapshot("account-a", "token-a-refreshed") with {
            Cookies = [90, 91]
        };
        fixture.ProfileStore.CurrentSnapshot = refreshedSource;
        fixture.ProfileStore.CurrentCandidates = [new("token-a-refreshed", "oauth:tokenCacheV2")];
        fixture.OAuth.ProfileResults["token-a-refreshed"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;

        ClaudeDesktopSwitchService.SwitchResult first = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);
        fixture.ProfileStore.ThrowOnRestoreTransaction = false;
        ClaudeDesktopSwitchService.SwitchResult second = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(second.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.Operations.Count(operation => operation == "restore-transaction-cookies"), Is.EqualTo(2));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.TokenCacheJson, Is.EqualTo(refreshedSource.TokenCacheJson));
            Assert.That(fixture.ProfileStore.CurrentSnapshot.Cookies, Is.EqualTo(fixture.SnapshotA.Cookies));
            Assert.That(second.Transaction!.AuthRestoreCookiesOnly, Is.False);
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityAlreadySource_RecordsCookiesOnlyScopeBeforeRestoring() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        SeedAlreadySourceRecovery(fixture);
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(fixture.Repository.Transaction!.AuthRestoreCookiesOnly, Is.True);
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_CookiesOnlyRecorded_IdentityUnverified_KeepsCookiesOnly() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeAccountProfile.DesktopSnapshot refreshedSource = SeedAlreadySourceRecovery(fixture);
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;
        await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);
        // 重試時線上身分查詢暫時失敗，無法證明目前身分；config 仍是已確認過的來源內容，不可被整批覆蓋。
        fixture.ProfileStore.ThrowOnRestoreTransaction = false;
        fixture.OAuth.ProfileResults["token-a-refreshed"] =
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.Error, null, null, null, null, "synthetic_timeout");

        await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.Operations.Count(operation => operation == "restore-transaction-cookies"), Is.EqualTo(2));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.TokenCacheJson, Is.EqualTo(refreshedSource.TokenCacheJson));
            Assert.That(fixture.Repository.Transaction!.AuthRestoreCookiesOnly, Is.True);
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_CookiesOnlyRecorded_IdentityOtherAccount_RestoresAllAndClearsScope() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        SeedAlreadySourceRecovery(fixture);
        fixture.ProfileStore.ThrowOnRestoreTransaction = true;
        await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);
        // 重試前使用者登入了其他帳號：身分已驗證但不是來源，必須整批還原。整批還原再失敗時，範圍記錄須已清除。
        fixture.ProfileStore.CurrentSnapshot = ClaudeTestData.CreateSnapshot("account-other", "token-other");
        fixture.ProfileStore.CurrentCandidates = [new("token-other", "oauth:tokenCacheV2")];
        fixture.OAuth.ProfileResults["token-other"] = ClaudeTestData.VerifiedProfile("account-other", "org-other");

        await fixture.Switches.RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.ProfileStore.Operations.Count(operation => operation == "restore-transaction-cookies"), Is.EqualTo(1));
            Assert.That(fixture.ProfileStore.Operations, Does.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
            Assert.That(fixture.Repository.Transaction!.AuthRestoreCookiesOnly, Is.False);
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityChangesWhileClosingDesktop_RestoresAllUsingIdentityAfterGuard() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        SeedAlreadySourceRecovery(fixture);
        // 復原開始時 Desktop 已結束，寫入前的重查發現它又在執行；正常關閉的期間 config 被更新成其他帳號。
        fixture.Process.SetStatusSequence(
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.NotRunning,
            IClaudeDesktopProcessController.ProcessStatus.Running
        );
        fixture.Process.OnClose = () => {
            fixture.ProfileStore.CurrentSnapshot = ClaudeTestData.CreateSnapshot("account-other", "token-other");
            fixture.ProfileStore.CurrentCandidates = [new("token-other", "oauth:tokenCacheV2")];
        };
        fixture.OAuth.ProfileResults["token-other"] = ClaudeTestData.VerifiedProfile("account-other", "org-other");

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("restore-transaction-cookies"));
            Assert.That(fixture.ProfileStore.Operations, Does.Contain("restore-transaction"));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        }
    }

    private static ClaudeAccountProfile.DesktopSnapshot SeedAlreadySourceRecovery(SwitchFixture fixture) {
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetLaunched
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        ClaudeAccountProfile.DesktopSnapshot refreshedSource = ClaudeTestData.CreateSnapshot("account-a", "token-a-refreshed") with {
            Cookies = [90, 91]
        };
        fixture.ProfileStore.CurrentSnapshot = refreshedSource;
        fixture.ProfileStore.CurrentCandidates = [new("token-a-refreshed", "oauth:tokenCacheV2")];
        fixture.OAuth.ProfileResults["token-a-refreshed"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        return refreshedSource;
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_LiveIdentityUnreadable_OverwritesAuthWithExternalReplacement() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetLaunched
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);
        fixture.ProfileStore.CurrentSnapshot = fixture.SnapshotB;
        fixture.ProfileStore.CurrentCandidates = [new("token-b", "oauth:tokenCacheV2")];
        // 第一次讀取（還原前的身分預檢）失敗，其後讀取恢復正常；預檢失敗須走覆蓋路徑。
        fixture.OAuth.SetProfileSequence(
            "token-b",
            new IClaudeOAuthClient.ProfileResult(IClaudeOAuthClient.Outcome.Error, null, null, null, null, "synthetic_timeout")
        );

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.ProfileStore.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
            Assert.That(result.Transaction!.AuthRestoreCookiesOnly, Is.False);
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_ApplyMayBePartial_RestoresEvenWhenIdentityLooksLikeSource() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(fixture.ProfileStore.ReplaceExternalLiveChangesRequests, Is.EqualTo(new[] { true }));
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_CleanupDoneButRolledBackNotSaved_RetryFinishesWithoutRestoringAgain() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.HistoryStore!.RequireRollbackEvidence = true;
        fixture.HistoryStore.ThrowOnApplyAfterWrite = true;
        fixture.Repository.ThrowOnRolledBackTransactionSave = true;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        // 復原與清理都完成，寫入 RolledBack 時失敗：交易目錄已不存在。
        ClaudeDesktopSwitchService.SwitchResult first = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);
        int launchCountAfterFirst = fixture.Process.LaunchCallCount;
        fixture.Repository.ThrowOnRolledBackTransactionSave = false;
        ClaudeDesktopSwitchService.SwitchResult second = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(first.Transaction!.RestoreVerified, Is.True);
            Assert.That(second.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(second.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
            Assert.That(second.Transaction.RestoreVerified, Is.False);
            Assert.That(fixture.HistoryStore.Operations.Count(operation => operation == "restore-history"), Is.EqualTo(1));
            // 重試仍會重新啟動 Desktop 並驗證目前身分，結束時 Desktop 在執行中。
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(launchCountAfterFirst + 1));
            Assert.That(fixture.Process.Status, Is.EqualTo(IClaudeDesktopProcessController.ProcessStatus.Running));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
        }
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_RestoreVerifiedButCurrentIdentityNotSource_StaysRecoveryRequired() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.HistoryStore!.RequireRollbackEvidence = true;
        fixture.HistoryStore.ThrowOnApplyAfterWrite = true;
        fixture.Repository.ThrowOnRolledBackTransactionSave = true;
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);
        await fixture.Switches.SwitchAsync(preview, CancellationToken.None);
        fixture.Repository.ThrowOnRolledBackTransactionSave = false;
        // 首次復原驗證後，使用者在待復原期間登入了其他帳號。
        fixture.OAuth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-other", "org-other");

        ClaudeDesktopSwitchService.SwitchResult second = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(second.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(second.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
            Assert.That(second.Transaction.FailureCode, Is.EqualTo("rollback:source_restore_unverified"));
            Assert.That(second.Transaction.RestoreVerified, Is.True);
        }

        // 身分回到來源帳號後可再次重試並結案。
        fixture.OAuth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        ClaudeDesktopSwitchService.SwitchResult third = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        Assert.That(third.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
        Assert.That(third.Transaction!.RestoreVerified, Is.False);
    }

    [Test]
    public async Task RecoverPendingSwitchAsync_HistoryEvidenceMissingWithoutVerifiedRestore_StaysRecoveryRequired() {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        fixture.HistoryStore!.RequireRollbackEvidence = true;
        ClaudeSwitchTransaction pending = CreatePendingRecoveryTransaction(fixture) with {
            RecoveryFromStage = ClaudeSwitchTransaction.Stage.HistoryApplyStarted
        };
        fixture.Repository.Transaction = pending;
        fixture.ProfileStore.SeedTransaction(pending.TransactionId, fixture.SnapshotA, fixture.SnapshotB);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(result.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
            Assert.That(result.Transaction.FailureCode, Is.EqualTo("rollback:IOException"));
            Assert.That(result.Transaction.RestoreVerified, Is.False);
        }
    }

    [TestCase(ClaudeSwitchTransaction.Stage.Prepared, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.DesktopClosed, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.SourceCaptured, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetBackedUp, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.HistoryPreparationStarted, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.HistoryPrepared, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.HistoryApplyStarted, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.HistoryApplied, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetAuthApplied, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetLaunchStarted, 0)]
    [TestCase(ClaudeSwitchTransaction.Stage.TargetLaunched, 1)]
    public async Task SwitchAsync_SessionEndingCancelsAtStage_RestoresSourceWithoutRelaunchAsync(
        ClaudeSwitchTransaction.Stage stage,
        int expectedLaunchCount
    ) {
        SwitchFixture fixture = CreateFixture(includeHistory: true);
        using CancellationTokenSource cancellation = new();
        fixture.Repository.AfterSaveTransaction = saved => {
            if (saved.CurrentStage == stage) {
                fixture.SessionEnding.IsSessionEnding = true;
                cancellation.Cancel();
            }
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, cancellation.Token);

        using (Assert.EnterMultipleScope()) {
            Assert.That(cancellation.IsCancellationRequested, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.Repository.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
            Assert.That(fixture.HistoryStore!.GetIndex("account-b", "org-b"), Is.EqualTo(new[] { "old-b-session" }));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(expectedLaunchCount));
        }
    }

    [Test]
    public async Task SwitchAsync_SessionEndingBeforeTargetLaunch_DoesNotLaunchAndRestoresSourceAsync() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        fixture.Repository.AfterSaveTransaction = saved => {
            if (saved.CurrentStage == ClaudeSwitchTransaction.Stage.TargetLaunchStarted) {
                fixture.SessionEnding.IsSessionEnding = true;
            }
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(result.Transaction!.FailureCode, Is.EqualTo("operation_cancelled"));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }
    }

    [Test]
    public async Task SwitchAsync_SessionEndingAndSourceUnverified_KeepsBackupForLaterRecoveryAsync() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        using CancellationTokenSource cancellation = new();
        fixture.Repository.AfterSaveTransaction = saved => {
            if (saved.CurrentStage == ClaudeSwitchTransaction.Stage.TargetAuthApplied) {
                fixture.SessionEnding.IsSessionEnding = true;
                fixture.OAuth.ThrowOnProfile.Add("token-a");
                cancellation.Cancel();
            }
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult interrupted = await fixture.Switches
            .SwitchAsync(preview, cancellation.Token);

        using (Assert.EnterMultipleScope()) {
            Assert.That(interrupted.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.RecoveryRequired));
            Assert.That(
                fixture.Repository.Transaction!.CurrentStage,
                Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired)
            );
            Assert.That(fixture.ProfileStore.Operations, Does.Not.Contain("commit-transaction"));
            Assert.That(fixture.ProfileStore.CurrentSnapshot!.LastKnownAccountUuid, Is.EqualTo("account-a"));
            Assert.That(fixture.Process.LaunchCallCount, Is.Zero);
        }

        fixture.Repository.AfterSaveTransaction = null;
        fixture.OAuth.ThrowOnProfile.Remove("token-a");
        fixture.SessionEnding.IsSessionEnding = false;
        ClaudeDesktopSwitchService.SwitchResult recovered = await CreateSwitchService(fixture)
            .RecoverPendingSwitchAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(recovered.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(recovered.Transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RolledBack));
            Assert.That(fixture.ProfileStore.Operations, Does.Contain("commit-transaction"));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task SwitchAsync_OrdinaryCancellationAfterAuthApply_RelaunchesDesktopAsync() {
        SwitchFixture fixture = CreateFixture(includeHistory: false);
        using CancellationTokenSource cancellation = new();
        fixture.Repository.AfterSaveTransaction = saved => {
            if (saved.CurrentStage == ClaudeSwitchTransaction.Stage.TargetAuthApplied) {
                cancellation.Cancel();
            }
        };
        ClaudeDesktopSwitchService.SwitchPreview preview = await fixture.Switches
            .PreviewSwitchAsync(fixture.ProfileB.ProfileId, CancellationToken.None);

        ClaudeDesktopSwitchService.SwitchResult result = await fixture.Switches
            .SwitchAsync(preview, cancellation.Token);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.SwitchOutcome.FailedRolledBack));
            Assert.That(fixture.Process.LaunchCallCount, Is.EqualTo(1));
        }
    }

    private static ClaudeSwitchTransaction CreatePendingRecoveryTransaction(SwitchFixture fixture) {
        return new(
            Guid.NewGuid(), fixture.ProfileA.ProfileId, fixture.ProfileB.ProfileId,
            fixture.ProfileA.ProfileRevision, fixture.ProfileB.ProfileRevision,
            ClaudeTestData.Installation.InstallationId, ClaudeSwitchTransaction.Stage.RecoveryRequired,
            ClaudeTestData.Now.AddMinutes(-2), ClaudeTestData.Now, "target_identity_unverified",
            ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted, ProvenanceSchemaVersion: 1,
            RootBinding: ClaudeTestData.Binding
        );
    }

    private static SwitchFixture CreateFixture(bool includeHistory) {
        Guid profileAId = Guid.NewGuid();
        Guid profileBId = Guid.NewGuid();
        ClaudeAccountProfile profileA = ClaudeTestData.CreateProfile(profileAId, "account-a", "org-a");
        ClaudeAccountProfile profileB = ClaudeTestData.CreateProfile(profileBId, "account-b", "org-b");
        ClaudeAccountProfile.DesktopSnapshot snapshotA = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeAccountProfile.DesktopSnapshot snapshotB = ClaudeTestData.CreateSnapshot("account-b", "token-b");
        ClaudeTestAccountRepository repository = new(profileA, profileB);
        repository.AddSnapshot(profileAId, snapshotA);
        repository.AddSnapshot(profileBId, snapshotB);
        ClaudeTestInstallationLocator locator = new();
        ClaudeTestProfileStore profileStore = new() {
            CurrentSnapshot = snapshotA,
            CurrentCandidates = [new("token-a", "oauth:tokenCacheV2")]
        };
        profileStore.SetCandidates(snapshotA, "token-a");
        profileStore.SetCandidates(snapshotB, "token-b");
        ClaudeTestOAuthClient oauth = new();
        oauth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        oauth.ProfileResults["token-b"] = ClaudeTestData.VerifiedProfile("account-b", "org-b");
        ClaudeTestProcessController process = new();
        ClaudeTestHistoryStore? historyStore = null;
        ClaudeSessionHistorySyncService? historyService = null;
        byte[] transcriptAtTenTurns = "synthetic shared transcript at turn 10"u8.ToArray();
        byte[] oldTargetTranscript = "synthetic old target transcript"u8.ToArray();
        if (includeHistory) {
            historyStore = new();
            historyStore.SetIndex("account-a", "org-a", ["shared-session"]);
            historyStore.SetIndex("account-b", "org-b", ["old-b-session"]);
            historyStore.SetTranscript("shared-session", 10, transcriptAtTenTurns);
            historyStore.SetTranscript("old-b-session", 20, oldTargetTranscript);
            historyService = new(historyStore);
        }

        ClaudeTestSessionEndingState sessionEnding = new();
        ClaudeDesktopSwitchService switchService = new(
            repository,
            locator,
            profileStore,
            process,
            oauth,
            new ClaudeTestFingerprinter(),
            historyService,
            ClaudeTestData.CreateOperationGate(),
            new ClaudeTestClock(),
            sessionEnding
        );
        return new(
            profileA,
            profileB,
            snapshotA,
            snapshotB,
            repository,
            locator,
            profileStore,
            oauth,
            process,
            historyStore,
            switchService,
            transcriptAtTenTurns,
            oldTargetTranscript,
            sessionEnding
        );
    }

    private static ClaudeAccountService CreateAccountService(SwitchFixture fixture) {
        return new(
            fixture.Repository,
            fixture.Locator,
            fixture.Process,
            fixture.ProfileStore,
            fixture.OAuth,
            new ClaudeTestFingerprinter(),
            ClaudeTestData.CreateOperationGate(),
            new ClaudeTestClock()
        );
    }

    private static ClaudeDesktopSwitchService CreateSwitchService(SwitchFixture fixture) {
        return new(
            fixture.Repository,
            fixture.Locator,
            fixture.ProfileStore,
            fixture.Process,
            fixture.OAuth,
            new ClaudeTestFingerprinter(),
            fixture.HistoryStore is null ? null : new ClaudeSessionHistorySyncService(fixture.HistoryStore),
            ClaudeTestData.CreateOperationGate(),
            new ClaudeTestClock(),
            fixture.SessionEnding
        );
    }

    private static ClaudeSwitchTransaction CreateCommittedCleanupPendingTransaction(SwitchFixture fixture) {
        return new(
            Guid.NewGuid(),
            fixture.ProfileA.ProfileId,
            fixture.ProfileB.ProfileId,
            fixture.ProfileA.ProfileRevision,
            fixture.ProfileB.ProfileRevision,
            ClaudeTestData.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.CommittedCleanupPending,
            ClaudeTestData.Now.AddMinutes(-2),
            ClaudeTestData.Now,
            null,
            ProvenanceSchemaVersion: 1,
            RootBinding: ClaudeTestData.Binding
        );
    }

    private sealed record SwitchFixture(
        ClaudeAccountProfile ProfileA,
        ClaudeAccountProfile ProfileB,
        ClaudeAccountProfile.DesktopSnapshot SnapshotA,
        ClaudeAccountProfile.DesktopSnapshot SnapshotB,
        ClaudeTestAccountRepository Repository,
        ClaudeTestInstallationLocator Locator,
        ClaudeTestProfileStore ProfileStore,
        ClaudeTestOAuthClient OAuth,
        ClaudeTestProcessController Process,
        ClaudeTestHistoryStore? HistoryStore,
        ClaudeDesktopSwitchService Switches,
        byte[] TranscriptAtTenTurns,
        byte[] OldTargetTranscript,
        ClaudeTestSessionEndingState SessionEnding
    );
}
