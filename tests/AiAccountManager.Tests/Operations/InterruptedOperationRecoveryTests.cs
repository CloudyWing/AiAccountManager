using System.IO;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.AiAccountManager.Windows.Claude;
using CloudyWing.AiAccountManager.Windows.Codex;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Security;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Operations;

[TestFixture]
public sealed class InterruptedOperationRecoveryTests {
    private string root = "";

    [SetUp]
    public void SetUp() {
        root = Path.Combine(Path.GetTempPath(), "interrupted-recovery-tests-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(root)) {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task ClaudeSwitchJournalOnDisk_RecreatedServiceRequiresRecovery() {
        ClaudeSwitchTransaction pending = new(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 1,
            ClaudeTestData.Installation.InstallationId, ClaudeSwitchTransaction.Stage.RecoveryRequired,
            ClaudeTestData.Now.AddMinutes(-2), ClaudeTestData.Now, "target_identity_unverified",
            ClaudeSwitchTransaction.Stage.TargetAuthApplyStarted, ProvenanceSchemaVersion: 1,
            RootBinding: ClaudeTestData.Binding
        );
        await CreateClaudeRepository().SaveSwitchTransactionAsync(pending, CancellationToken.None);
        ClaudeDesktopSwitchService service = new(
            CreateClaudeRepository(),
            new ClaudeTestInstallationLocator(),
            new ClaudeTestProfileStore(),
            new ClaudeTestProcessController(),
            new ClaudeTestOAuthClient(),
            new ClaudeTestFingerprinter(),
            null,
            ClaudeTestData.CreateOperationGate(),
            new ClaudeTestClock(),
            new ClaudeTestSessionEndingState()
        );

        ClaudeDesktopSwitchService.SwitchPreview preview = await service
            .PreviewSwitchAsync(pending.TargetProfileId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(preview.Outcome, Is.EqualTo(ClaudeDesktopSwitchService.PreviewOutcome.RecoveryRequired));
            Assert.That(preview.CanProceed, Is.False);
        }
    }

    [Test]
    public async Task CodexSwitchJournalOnDisk_RecreatedServiceRequiresRecoveryAndBlocksSwitch() {
        Guid sourceId = Guid.NewGuid();
        Guid targetId = Guid.NewGuid();
        await CreateCodexRepository().SaveJournalAsync(
            new(Guid.NewGuid(), sourceId, targetId, "original"u8.ToArray(), false, null, ClaudeTestData.Now),
            CancellationToken.None
        );
        UserDataDirectory directory = CreateDirectory();
        CodexDesktopSwitchService service = new(
            new JsonAccountCatalogRepository(new AtomicFileStore(directory)),
            CreateCodexRepository(),
            new UnusedAuthStore(),
            new UnusedProcessController(),
            new ClaudeTestFingerprinter(),
            new ClaudeTestClock(),
            new ClaudeTestSessionEndingState(),
            new BusyCoordinator()
        );

        CodexDesktopSwitchService.SwitchState state = await service.GetStateAsync(CancellationToken.None);
        CodexDesktopSwitchService.OperationResult result = await service
            .SwitchAsync(targetId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(state.RecoveryRequired, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(CodexDesktopSwitchService.Outcome.RecoveryRequired));
        }
    }

    private UserDataDirectory CreateDirectory() => WindowsServiceCollectionExtensions.CreateDataDirectory(root);

    private WindowsClaudeAccountRepository CreateClaudeRepository() {
        UserDataDirectory directory = CreateDirectory();
        return new(directory, new AtomicFileStore(directory));
    }

    private WindowsCodexDesktopSnapshotRepository CreateCodexRepository() {
        UserDataDirectory directory = CreateDirectory();
        return new(directory, new AtomicFileStore(directory));
    }

    // 有未完成紀錄時服務不得讀寫登入檔或操作程序，因此替身的任何呼叫都視為失敗。
    private sealed class UnusedAuthStore : ICodexDesktopAuthStore {
        public Task<ICodexDesktopAuthStore.ReadResult> ReadAsync(CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public CodexLocalAuthReadResult Parse(byte[] content) {
            throw new NotSupportedException();
        }

        public Task ReplaceAsync(byte[] content, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }
    }

    private sealed class UnusedProcessController : ICodexDesktopProcessController {
        public Task<CodexDesktopProcessStatus> GetStatusAsync(CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<ICodexDesktopProcessController.CloseResult> CloseGracefullyAsync(
            TimeSpan timeout,
            CancellationToken cancellationToken
        ) {
            throw new NotSupportedException();
        }

        public Task LaunchAsync(string appUserModelId, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }
    }
}
