using System.Text;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Security;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Codex;

[TestFixture]
public sealed class CodexDesktopSwitchServiceTests {
    private static readonly CodexAccountProfile AccountA = CreateAccount("acct-a", "Alpha");
    private static readonly CodexAccountProfile AccountB = CreateAccount("acct-b", "Beta");
    private static readonly CodexAccountProfile AccountC = CreateAccount("acct-c", "Gamma");

    internal static CodexDesktopSwitchService CreateRenderingService(IBusyCoordinator? coordinator = null)
        => new Fixture(CodexDesktopProcessStatus.NotRunning, coordinator).Service;

    internal static CodexDesktopSwitchService CreateBlockingRenderingService(
        TaskCompletionSource<bool> started, TaskCompletionSource<bool> release
    ) {
        FakeAccountCatalogRepository catalog = new() {
            BeforeLoadAsync = async _ => {
                started.TrySetResult(true);
                await release.Task;
            }
        };
        return new CodexDesktopSwitchService(
            catalog, new FakeSnapshots(), new FakeAuthStore(),
            new FakeProcessController { Status = CodexDesktopProcessStatus.NotRunning },
            new FakeFingerprinter(), new FakeClock(), new ClaudeTestSessionEndingState(), new BusyCoordinator()
        );
    }

    [Test]
    public async Task SwitchAsync_RunningDesktop_SavesSourceWritesTargetAndRelaunches() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-a", "refreshed-a");
        fixture.Snapshots.Saved[AccountA.AccountId] = Auth("acct-a", "stale-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-b|token-b"));
            Assert.That(Text(fixture.Snapshots.Saved[AccountA.AccountId]), Is.EqualTo("acct-a|refreshed-a"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
            Assert.That(fixture.Process.CloseCallCount, Is.EqualTo(1));
            Assert.That(fixture.Process.Launches, Is.EqualTo(new[] { Fixture.AppUserModelId }));
        });
    }

    [Test]
    public async Task SwitchAsync_SessionEnding_SwitchesWithoutLaunchAsync() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");
        fixture.SessionEnding.IsSessionEnding = true;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(result.Message, Does.EndWith("無法自動重新開啟 Codex Desktop，請手動開啟。"));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-b|token-b"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
            Assert.That(fixture.Process.Launches, Is.Empty);
        }
    }

    [Test]
    public async Task SwitchAsync_StoppedDesktop_SwitchesWithoutClosingOrLaunching() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-b|token-b"));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Process.Launches, Is.Empty);
        });
    }

    [Test]
    public async Task SwitchAsync_DesktopDoesNotCloseInTime_LeavesLoginUnchanged() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.Process.CloseSucceeds = false;
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.DesktopNotClosed));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|token-a"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        });
    }

    [Test]
    public async Task SwitchAsync_UnknownProcessStatus_DoesNotCloseOrWrite() {
        Fixture fixture = new(CodexDesktopProcessStatus.Unknown);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.DesktopNotClosed));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task SwitchAsync_CurrentLoginNotSaved_RefusesToOverwriteIt() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.AuthStore.Current = Auth("acct-unknown", "token-x");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.CurrentLoginNotSaved));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-unknown|token-x"));
        });
    }

    [Test]
    public async Task SwitchAsync_TargetWithoutSnapshot_DoesNotTouchDesktop() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.TargetUnavailable));
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task SwitchAsync_WrittenIdentityMismatch_RestoresOriginalLogin() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.AuthStore.CorruptNextWrite = true;
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.RolledBack));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|token-a"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
            Assert.That(fixture.Process.Launches, Is.EqualTo(new[] { Fixture.AppUserModelId }));
        });
    }

    [Test]
    public async Task SwitchAsync_DesktopRestartsDuringWrite_KeepsJournalForRecovery() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.AuthStore.AfterReplace = () => fixture.Process.Status = CodexDesktopProcessStatus.Running;
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.RecoveryRequired));
            Assert.That(fixture.Snapshots.Journal, Is.Not.Null);
            Assert.That(Text(fixture.Snapshots.Journal!.OriginalAuthContent), Is.EqualTo("acct-a|token-a"));
            Assert.That(fixture.Process.Launches, Is.Empty);
        });
    }

    [Test]
    public async Task RecoverAsync_StoppedDesktop_RestoresOriginalAndClearsJournal() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.AuthStore.Current = Auth("acct-b", "token-b");
        fixture.Snapshots.Journal = new(
            Guid.NewGuid(),
            AccountA.AccountId,
            AccountB.AccountId,
            Auth("acct-a", "token-a"),
            true,
            Fixture.AppUserModelId,
            DateTimeOffset.Parse("2026-10-28T00:00:00Z")
        );

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|token-a"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        });
    }

    [Test]
    public async Task RecoverAsync_RunningDesktop_KeepsJournal() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-b", "token-b");
        fixture.Snapshots.Journal = new(
            Guid.NewGuid(),
            AccountA.AccountId,
            AccountB.AccountId,
            Auth("acct-a", "token-a"),
            false,
            null,
            DateTimeOffset.Parse("2026-10-28T00:00:00Z")
        );

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.DesktopNotClosed));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-b|token-b"));
            Assert.That(fixture.Snapshots.Journal, Is.Not.Null);
        });
    }

    [Test]
    public async Task SwitchAsync_PendingJournal_RequiresRecoveryFirst() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");
        fixture.Snapshots.Journal = new(
            Guid.NewGuid(),
            AccountA.AccountId,
            AccountB.AccountId,
            Auth("acct-a", "token-a"),
            false,
            null,
            DateTimeOffset.Parse("2026-10-28T00:00:00Z")
        );

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId,
            CancellationToken.None
        );

        Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.RecoveryRequired));
        Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
    }

    [Test]
    public async Task CaptureCurrentAsync_MatchedLogin_SavesSnapshotForThatAccount() {
        Fixture fixture = new(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.Current = Auth("acct-b", "token-b");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.CaptureCurrentAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(result.AccountId, Is.EqualTo(AccountB.AccountId));
            Assert.That(Text(fixture.Snapshots.Saved[AccountB.AccountId]), Is.EqualTo("acct-b|token-b"));
        });
    }

    [Test]
    public async Task CaptureCurrentAsync_UnmatchedLogin_DoesNotSave() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.AuthStore.Current = Auth("acct-unknown", "token-x");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.CaptureCurrentAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.CurrentLoginNotSaved));
            Assert.That(fixture.Snapshots.Saved, Is.Empty);
        });
    }

    [Test]
    public async Task GetStateAsync_RemovesSnapshotsOfAccountsNoLongerInCatalog() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        Guid removedAccountId = Guid.NewGuid();
        fixture.Snapshots.Saved[AccountA.AccountId] = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[removedAccountId] = Auth("acct-removed", "token-r");

        CodexDesktopSwitchService.SwitchState state = await fixture.Service.GetStateAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(state.AccountsWithSnapshot, Is.EquivalentTo(new[] { AccountA.AccountId }));
            Assert.That(state.RecoveryRequired, Is.False);
            Assert.That(fixture.Snapshots.Saved.ContainsKey(removedAccountId), Is.False);
        });
    }

    private static CodexAccountProfile CreateAccount(string externalAccountId, string alias) {
        return new(
            Guid.NewGuid(),
            alias,
            alias.ToLowerInvariant() + "@example.test",
            "id:" + externalAccountId,
            1,
            DateTimeOffset.Parse("2026-10-20T00:00:00Z"),
            "active",
            externalAccountId
        );
    }

    private static byte[] Auth(string accountId, string token) {
        return Encoding.UTF8.GetBytes(accountId + "|" + token);
    }

    private static string? Text(byte[]? content) {
        return content is null ? null : Encoding.UTF8.GetString(content);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SwitchAsync_InProgress_CoordinatorStaysBusyUntilFinishedAsync(bool sessionEnding) {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.WhileClosingAsync = _ => release.Task;
        Task<CodexDesktopSwitchService.OperationResult> pending = fixture.Service.SwitchAsync(
            AccountB.AccountId, CancellationToken.None
        );

        fixture.RequestClose(sessionEnding);
        Task idle = fixture.Coordinator.WaitForIdleAsync(CancellationToken.None);
        bool idleWhileSwitching = idle.IsCompleted;
        release.TrySetResult();
        await pending;
        await idle.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(idleWhileSwitching, Is.False);
    }

    [Test]
    public async Task SwitchAsync_CancelledBeforeCloseRequest_DoesNotCloseOrWriteAsync() {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        fixture.Process.OnGetStatus = _ => fixture.RequestClose(sessionEnding: false);

        await Assert.CatchAsync<OperationCanceledException>(
            async () => await fixture.Service.SwitchAsync(AccountB.AccountId, CancellationToken.None)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Process.CloseCallCount, Is.Zero);
            Assert.That(fixture.Process.Launches, Is.Empty);
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [Test]
    public async Task SwitchAsync_StoppedDesktopCancelledBeforeJournal_ThrowsWithoutLaunchAsync() {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.NotRunning);
        fixture.Snapshots.AfterSave = () => fixture.RequestClose(sessionEnding: false);

        await Assert.CatchAsync<OperationCanceledException>(
            async () => await fixture.Service.SwitchAsync(AccountB.AccountId, CancellationToken.None)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.Process.Launches, Is.Empty);
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SwitchAsync_CancelledWhileClosing_KeepsLoginAndReopensOnlyWithoutSessionEndingAsync(
        bool sessionEnding
    ) {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.WhileClosingAsync = token => release.Task.WaitAsync(token);
        Task<CodexDesktopSwitchService.OperationResult> pending = fixture.Service.SwitchAsync(
            AccountB.AccountId, CancellationToken.None
        );

        fixture.RequestClose(sessionEnding);
        if (!sessionEnding) {
            release.TrySetResult();
        }

        CodexDesktopSwitchService.OperationResult result = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        AssertCancelledBeforeJournal(fixture, result, sessionEnding);
    }

    [Test]
    public async Task SwitchAsync_SessionEndsAfterCancelledWhileClosing_KeepsLoginWithoutLaunchAsync() {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.WhileClosingAsync = token => release.Task.WaitAsync(token);
        Task<CodexDesktopSwitchService.OperationResult> pending = fixture.Service.SwitchAsync(
            AccountB.AccountId, CancellationToken.None
        );
        fixture.RequestClose(sessionEnding: false);

        fixture.SessionEnding.IsSessionEnding = true;
        release.TrySetResult();
        CodexDesktopSwitchService.OperationResult result = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        AssertCancelledBeforeJournal(fixture, result, sessionEnding: true);
    }

    [TestCase("read", false)]
    [TestCase("read", true)]
    [TestCase("snapshot", false)]
    [TestCase("snapshot", true)]
    public async Task SwitchAsync_CancelledAfterCloseBeforeJournal_KeepsLoginAsync(string stage, bool sessionEnding) {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        if (stage == "read") {
            fixture.AuthStore.OnRead = count => {
                if (count == 2) {
                    fixture.RequestClose(sessionEnding);
                }
            };
        } else {
            fixture.Snapshots.AfterSave = () => fixture.RequestClose(sessionEnding);
        }

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId, CancellationToken.None
        );

        AssertCancelledBeforeJournal(fixture, result, sessionEnding);
    }

    [TestCase("journal", false, false)]
    [TestCase("journal", true, false)]
    [TestCase("journal", false, true)]
    [TestCase("journal", true, true)]
    [TestCase("replace", false, false)]
    [TestCase("replace", true, false)]
    [TestCase("replace", false, true)]
    [TestCase("replace", true, true)]
    public async Task SwitchAsync_CancelledAfterJournal_CompletesOrRestoresAsync(
        string stage, bool sessionEnding, bool writeFails
    ) {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.Running);
        fixture.AuthStore.CorruptNextWrite = writeFails;
        if (stage == "journal") {
            fixture.Snapshots.AfterSaveJournal = () => fixture.RequestClose(sessionEnding);
        } else {
            fixture.AuthStore.AfterReplace = () => fixture.RequestClose(sessionEnding);
        }

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.SwitchAsync(
            AccountB.AccountId, CancellationToken.None
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(writeFails
                ? CodexDesktopSwitchService.Outcome.RolledBack
                : CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo(writeFails ? "acct-a|token-a" : "acct-b|token-b"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
            Assert.That(fixture.Process.Launches, Has.Count.EqualTo(sessionEnding ? 0 : 1));
        }
    }

    [TestCase("switch")]
    [TestCase("capture")]
    [TestCase("recover")]
    [TestCase("forget")]
    public async Task Operation_StoppedAccepting_DoesNotStartAsync(string operation) {
        Fixture fixture = CreateSwitchFixture(CodexDesktopProcessStatus.NotRunning);
        if (operation == "recover") {
            fixture.Snapshots.Journal = new(
                Guid.NewGuid(), AccountA.AccountId, AccountB.AccountId, Auth("acct-a", "original"), false, null,
                new FakeClock().UtcNow
            );
        }

        fixture.RequestClose(sessionEnding: false);

        await Assert.CatchAsync<OperationCanceledException>(async () => {
            switch (operation) {
                case "switch":
                    await fixture.Service.SwitchAsync(AccountB.AccountId, CancellationToken.None);
                    break;
                case "capture":
                    await fixture.Service.CaptureCurrentAsync(CancellationToken.None);
                    break;
                case "recover":
                    await fixture.Service.RecoverAsync(CancellationToken.None);
                    break;
                default:
                    await fixture.Service.ForgetAsync(AccountB.AccountId, CancellationToken.None);
                    break;
            }
        });

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Saved.Keys, Is.EqualTo(new[] { AccountB.AccountId }));
            Assert.That(fixture.Snapshots.Journal is not null, Is.EqualTo(operation == "recover"));
        }
    }

    [Test]
    public async Task GetStateAsync_StoppedAccepting_StillRemovesOrphanSnapshotAsync() {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning);
        fixture.Snapshots.Saved[Guid.NewGuid()] = Auth("acct-removed", "token");
        fixture.RequestClose(sessionEnding: false);

        CodexDesktopSwitchService.SwitchState state = await fixture.Service.GetStateAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.AccountsWithSnapshot, Is.Empty);
            Assert.That(fixture.Snapshots.Saved, Is.Empty);
        }
    }

    [Test]
    public async Task RecoverAsync_LoginFileMissing_WritesOriginalAndClearsJournalAsync() {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = null;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|original"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [Test]
    public async Task RecoverAsync_LoginEqualsOriginal_ClearsJournalWithoutWritingAsync() {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth("acct-a", "original");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [Test]
    public async Task RecoverAsync_LoginIsTarget_SavesTargetThenWritesOriginalAsync() {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth("acct-b", "newer");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.Snapshots.Saved[AccountB.AccountId]), Is.EqualTo("acct-b|newer"));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|original"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [Test]
    public async Task RecoverAsync_TargetIdentitySavedTwice_WritesOriginalAsync() {
        CodexAccountProfile duplicate = AccountB with { AccountId = Guid.NewGuid() };
        Fixture fixture = CreateRecoveryFixture(accounts: [AccountA, AccountB, duplicate]);
        fixture.AuthStore.Current = Auth("acct-b", "newer");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|original"));
            Assert.That(Text(fixture.Snapshots.Saved[AccountB.AccountId]), Is.EqualTo("acct-b|newer"));
            Assert.That(fixture.Snapshots.Saved.Keys, Does.Not.Contain(duplicate.AccountId));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [Test]
    public async Task RecoverAsync_SourceAndTargetShareIdentity_KeepsLoginAsync() {
        CodexAccountProfile source = AccountB with { AccountId = Guid.NewGuid() };
        Fixture fixture = CreateRecoveryFixture(source.AccountId, [source, AccountB]);
        fixture.AuthStore.Current = Auth("acct-b", "newer");

        await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-b|newer"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
        }
    }

    [TestCase("acct-a")]
    [TestCase("acct-c")]
    public async Task RecoverAsync_LoginIsOtherSavedAccount_KeepsItAndSavesSnapshotAsync(string current) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth(current, "newer");
        CodexAccountProfile account = current == "acct-a" ? AccountA : AccountC;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(result.Message, Does.Contain("已保留 Codex Desktop 目前的登入"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(Text(fixture.Snapshots.Saved[account.AccountId]), Is.EqualTo(current + "|newer"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [TestCase(null)]
    [TestCase(CodexLocalAuthReadStatus.UnsupportedAuth)]
    public async Task RecoverAsync_LoginNotSavedAccount_KeepsItAndSourceSnapshotAsync(
        CodexLocalAuthReadStatus? status
    ) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth("acct-unknown", "newer");
        fixture.AuthStore.ReadStatus = status;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(result.Message, Does.Contain("已保留 Codex Desktop 目前的登入"));
            Assert.That(result.Message, Does.Contain("仍保存在本工具"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(Text(fixture.Snapshots.Saved[AccountA.AccountId]), Is.EqualTo("acct-a|original"));
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    [TestCase(CodexLocalAuthReadStatus.SharingViolation)]
    [TestCase(CodexLocalAuthReadStatus.ChangedDuringRead)]
    [TestCase(CodexLocalAuthReadStatus.InvalidFormat)]
    [TestCase(CodexLocalAuthReadStatus.IdentityUnavailable)]
    [TestCase(CodexLocalAuthReadStatus.ConflictingClaims)]
    [TestCase(CodexLocalAuthReadStatus.FileTooLarge)]
    [TestCase(CodexLocalAuthReadStatus.UnsafePath)]
    [TestCase(CodexLocalAuthReadStatus.AccessDenied)]
    [TestCase(CodexLocalAuthReadStatus.Unavailable)]
    public async Task RecoverAsync_LoginUnreadable_KeepsLoginAndJournalAsync(CodexLocalAuthReadStatus status) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth("acct-b", "newer");
        fixture.AuthStore.ReadStatus = status;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.CurrentLoginUnavailable));
            Assert.That(result.Message, Does.Contain("重新登入或登出"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(Text(fixture.Snapshots.Journal?.OriginalAuthContent), Is.EqualTo("acct-a|original"));
        }
    }

    [TestCase("acct-b")]
    [TestCase("acct-c")]
    [TestCase("acct-unknown")]
    public async Task RecoverAsync_SnapshotSaveFails_KeepsLoginAndJournalAsync(string current) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Auth(current, "newer");
        fixture.Snapshots.ThrowOnSave = true;

        await Assert.CatchAsync<IOException>(
            async () => await fixture.Service.RecoverAsync(CancellationToken.None)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(Text(fixture.Snapshots.Journal?.OriginalAuthContent), Is.EqualTo("acct-a|original"));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RecoverAsync_DesktopStartsBeforeWrite_KeepsLoginAndJournalAsync(bool hasLogin) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = hasLogin ? Auth("acct-b", "newer") : null;
        fixture.AuthStore.OnRead = _ => fixture.Process.Status = CodexDesktopProcessStatus.Running;

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.DesktopNotClosed));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(Text(fixture.Snapshots.Journal?.OriginalAuthContent), Is.EqualTo("acct-a|original"));
        }
    }

    [TestCase("acct-a|original")]
    [TestCase("acct-c|newer")]
    [TestCase("acct-unknown|newer")]
    public async Task RecoverAsync_KeepingLoginWithoutSourceSnapshot_BackfillsOriginalAsync(string current) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Encoding.UTF8.GetBytes(current);

        await fixture.Service.RecoverAsync(CancellationToken.None);

        Assert.That(Text(fixture.Snapshots.Saved.GetValueOrDefault(AccountA.AccountId)), Is.EqualTo("acct-a|original"));
    }

    [TestCase("acct-a|original")]
    [TestCase("acct-c|newer")]
    [TestCase("acct-unknown|newer")]
    public async Task RecoverAsync_KeepingLoginWithSourceSnapshot_DoesNotOverwriteItAsync(string current) {
        Fixture fixture = CreateRecoveryFixture();
        fixture.AuthStore.Current = Encoding.UTF8.GetBytes(current);
        fixture.Snapshots.Saved[AccountA.AccountId] = Auth("acct-a", "existing");

        await fixture.Service.RecoverAsync(CancellationToken.None);

        Assert.That(Text(fixture.Snapshots.Saved[AccountA.AccountId]), Is.EqualTo("acct-a|existing"));
    }

    [Test]
    public async Task RecoverAsync_SourceNoLongerInCatalog_DoesNotBackfillAsync() {
        Fixture fixture = CreateRecoveryFixture(Guid.NewGuid());
        fixture.AuthStore.Current = Auth("acct-unknown", "newer");

        CodexDesktopSwitchService.OperationResult result = await fixture.Service.RecoverAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Succeeded));
            Assert.That(result.Message, Does.Not.Contain("仍保存在本工具"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Saved, Is.Empty);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
        }
    }

    private static Fixture CreateRecoveryFixture(
        Guid? sourceAccountId = null,
        CodexAccountProfile[]? accounts = null
    ) {
        Fixture fixture = new(CodexDesktopProcessStatus.NotRunning, accounts: accounts);
        fixture.Snapshots.Journal = new(
            Guid.NewGuid(), sourceAccountId ?? AccountA.AccountId, AccountB.AccountId,
            Auth("acct-a", "original"), false, null, new FakeClock().UtcNow
        );
        return fixture;
    }

    private static Fixture CreateSwitchFixture(CodexDesktopProcessStatus status) {
        Fixture fixture = new(status);
        fixture.AuthStore.Current = Auth("acct-a", "token-a");
        fixture.Snapshots.Saved[AccountB.AccountId] = Auth("acct-b", "token-b");
        return fixture;
    }

    private static void AssertCancelledBeforeJournal(
        Fixture fixture, CodexDesktopSwitchService.OperationResult result, bool sessionEnding
    ) {
        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.Cancelled));
            Assert.That(Text(fixture.AuthStore.Current), Is.EqualTo("acct-a|token-a"));
            Assert.That(fixture.AuthStore.ReplaceCallCount, Is.Zero);
            Assert.That(fixture.Snapshots.Journal, Is.Null);
            Assert.That(fixture.Process.Launches, Has.Count.EqualTo(sessionEnding ? 0 : 1));
            Assert.That(result.Message.Contains("請手動開啟", StringComparison.Ordinal), Is.EqualTo(sessionEnding));
        }
    }

    private sealed class Fixture {
        public const string AppUserModelId = "OpenAI.Codex_fixture!App";

        public Fixture(
            CodexDesktopProcessStatus status,
            IBusyCoordinator? coordinator = null,
            CodexAccountProfile[]? accounts = null
        ) {
            Coordinator = coordinator ?? new BusyCoordinator();
            Process = new() { Status = status };
            Service = new(
                new FakeCatalog(accounts ?? [AccountA, AccountB, AccountC]),
                Snapshots,
                AuthStore,
                Process,
                new FakeFingerprinter(),
                new FakeClock(),
                SessionEnding,
                Coordinator
            );
        }

        public ClaudeTestSessionEndingState SessionEnding { get; } = new();

        public IBusyCoordinator Coordinator { get; }

        public void RequestClose(bool sessionEnding) {
            SessionEnding.IsSessionEnding = sessionEnding;
            Coordinator.StopAccepting(new StopAcceptingOptions { CancelActiveOperations = true });
        }

        public FakeSnapshots Snapshots { get; } = new();

        public FakeAuthStore AuthStore { get; } = new();

        public FakeProcessController Process { get; }

        public CodexDesktopSwitchService Service { get; }
    }

    private sealed class FakeCatalog(params CodexAccountProfile[] accounts) : IAccountCatalogRepository {
        public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken) {
            return Task.FromResult(new IAccountCatalogRepository.Snapshot(accounts, new string('a', 64)));
        }

        public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
            IReadOnlyList<CodexAccountProfile> updatedAccounts,
            string expectedSha256,
            CancellationToken cancellationToken
        ) {
            throw new NotSupportedException("The switch service does not modify the Codex catalog.");
        }
    }

    private sealed class FakeSnapshots : ICodexDesktopSnapshotRepository {
        public Dictionary<Guid, byte[]> Saved { get; } = [];

        public ICodexDesktopSnapshotRepository.SwitchJournal? Journal { get; set; }

        public Action? AfterSave { get; set; }

        public Action? AfterSaveJournal { get; set; }

        public bool ThrowOnSave { get; set; }

        public Task<IReadOnlySet<Guid>> ListAsync(CancellationToken cancellationToken) {
            return Task.FromResult<IReadOnlySet<Guid>>(Saved.Keys.ToHashSet());
        }

        public Task<byte[]?> LoadAsync(Guid accountId, CancellationToken cancellationToken) {
            return Task.FromResult(Saved.TryGetValue(accountId, out byte[]? content) ? content.ToArray() : null);
        }

        public Task SaveAsync(Guid accountId, byte[] content, CancellationToken cancellationToken) {
            if (ThrowOnSave) {
                throw new IOException("snapshot save failed");
            }

            Saved[accountId] = content.ToArray();
            AfterSave?.Invoke();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid accountId, CancellationToken cancellationToken) {
            Saved.Remove(accountId);
            return Task.CompletedTask;
        }

        public Task<ICodexDesktopSnapshotRepository.SwitchJournal?> LoadJournalAsync(CancellationToken cancellationToken) {
            return Task.FromResult(Journal is null ? null : Journal with {
                OriginalAuthContent = Journal.OriginalAuthContent.ToArray()
            });
        }

        public Task SaveJournalAsync(ICodexDesktopSnapshotRepository.SwitchJournal journal, CancellationToken cancellationToken) {
            Journal = journal with { OriginalAuthContent = journal.OriginalAuthContent.ToArray() };
            AfterSaveJournal?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task DeleteJournalAsync(CancellationToken cancellationToken) {
            Journal = null;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAuthStore : ICodexDesktopAuthStore {
        public byte[]? Current { get; set; }

        public bool CorruptNextWrite { get; set; }

        public Action? AfterReplace { get; set; }

        public Action<int>? OnRead { get; set; }

        public CodexLocalAuthReadStatus? ReadStatus { get; set; }

        private int readCount;

        public int ReplaceCallCount { get; private set; }

        public Task<ICodexDesktopAuthStore.ReadResult> ReadAsync(CancellationToken cancellationToken) {
            OnRead?.Invoke(++readCount);
            if (ReadStatus is CodexLocalAuthReadStatus status) {
                return Task.FromResult(new ICodexDesktopAuthStore.ReadResult(status, null, null));
            }

            if (Current is null) {
                return Task.FromResult(new ICodexDesktopAuthStore.ReadResult(CodexLocalAuthReadStatus.FileMissing, null, null));
            }

            CodexLocalAuthReadResult parsed = Parse(Current);
            return Task.FromResult(new ICodexDesktopAuthStore.ReadResult(parsed.Status, Current.ToArray(), parsed.Identity));
        }

        public CodexLocalAuthReadResult Parse(byte[] content) {
            string[] parts = Encoding.UTF8.GetString(content).Split('|');
            return parts.Length == 2
                ? new(CodexLocalAuthReadStatus.Success, new CodexLocalAuthIdentity(parts[0], null))
                : new(CodexLocalAuthReadStatus.InvalidFormat, null);
        }

        public Task ReplaceAsync(byte[] content, CancellationToken cancellationToken) {
            ReplaceCallCount++;
            Current = CorruptNextWrite ? Auth("acct-other", "token-o") : content.ToArray();
            CorruptNextWrite = false;
            Action? afterReplace = AfterReplace;
            AfterReplace = null;
            afterReplace?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProcessController : ICodexDesktopProcessController {
        public CodexDesktopProcessStatus Status { get; set; }

        public bool CloseSucceeds { get; set; } = true;

        public int CloseCallCount { get; private set; }

        public List<string> Launches { get; } = [];

        public Action<int>? OnGetStatus { get; set; }

        public Func<CancellationToken, Task>? WhileClosingAsync { get; set; }

        private int statusCount;

        public Task<CodexDesktopProcessStatus> GetStatusAsync(CancellationToken cancellationToken) {
            OnGetStatus?.Invoke(++statusCount);
            return Task.FromResult(Status);
        }

        public async Task<ICodexDesktopProcessController.CloseResult> CloseGracefullyAsync(
            TimeSpan timeout,
            CancellationToken cancellationToken
        ) {
            CloseCallCount++;
            if (WhileClosingAsync is not null) {
                await WhileClosingAsync(cancellationToken);
            }

            if (CloseSucceeds) {
                Status = CodexDesktopProcessStatus.NotRunning;
            }

            return new ICodexDesktopProcessController.CloseResult(CloseSucceeds, Fixture.AppUserModelId);
        }

        public Task LaunchAsync(string appUserModelId, CancellationToken cancellationToken) {
            Launches.Add(appUserModelId);
            Status = CodexDesktopProcessStatus.Running;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFingerprinter : IIdentityFingerprinter {
        public string CreateFingerprint(string? accountId, string? email, string authMode) {
            return !string.IsNullOrWhiteSpace(accountId)
                ? "id:" + accountId.Trim()
                : "email:" + (email ?? "").Trim().ToLowerInvariant();
        }

        public string MaskEmail(string? email) {
            return "masked@example.test";
        }
    }

    private sealed class FakeClock : IClock {
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.Parse("2026-10-28T00:00:00Z");

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) {
            return Task.Delay(delay, cancellationToken);
        }
    }
}
