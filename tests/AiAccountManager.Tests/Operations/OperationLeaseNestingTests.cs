using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Tests.Agy;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Operations;

[TestFixture]
public sealed class OperationLeaseNestingTests {
    private static readonly TimeSpan timeout = TimeSpan.FromSeconds(5);

    [Test]
    public async Task QuotaResetCreditAndAddAccountPaths_SharedCoordinator_CompleteAndLeaveCoordinatorIdle() {
        BusyCoordinator inner = new();
        NestingRecorder coordinator = new(inner);

        ClaudeAccountProfile profile = ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-a", "org-a");
        ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeTestAccountRepository claudeAccounts = new(profile);
        claudeAccounts.AddSnapshot(profile.ProfileId, snapshot);
        ClaudeTestProfileStore claudeProfiles = new();
        claudeProfiles.SetCandidates(snapshot, "token-a");
        ClaudeTestOAuthClient oauth = new();
        oauth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        oauth.UsageResults["token-a"] = new(
            IClaudeOAuthClient.Outcome.Success, ClaudeTestData.ReadFixture("usage-new-limits.json"), null, null
        );
        ClaudeQuotaService claude = new(
            claudeAccounts, claudeProfiles, oauth, new ClaudeTestQuotaRepository(),
            new ClaudeOperationGate(coordinator), new ClaudeTestClock()
        );
        AgyTestUsageClient agyClient = new();
        AgyQuotaService agy = new(agyClient, new AgyTestQuotaRepository(), coordinator, new AgyTestClock());
        QuotaTestContext codex = new();
        CodexQuotaService codexQuota = new(
            codex.Catalog, codex.SnapshotRepository, codex.SettingsRepository, codex.Factory,
            new QuotaResponseParser(), codex.Fingerprinter, codex.Clock, coordinator
        );

        await claude.RefreshAsync(profile.ProfileId, CancellationToken.None).WaitAsync(timeout);
        await agy.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None).WaitAsync(timeout);
        await codexQuota.RefreshAsync(codex.Account.AccountId, CancellationToken.None).WaitAsync(timeout);
        string outcome = await codexQuota.ConsumeResetCreditAsync(
            codex.Account.AccountId, codex.Account.ProfileRevision, "credit-1", CancellationToken.None
        ).WaitAsync(timeout);
        CodexAccountProfile added = await CodexProfileServiceTests
            .AddAccountAsync(coordinator, CancellationToken.None)
            .WaitAsync(timeout);

        Assert.That(oauth.UsageTokens, Is.Not.Empty);
        Assert.That(agyClient.CallCount, Is.EqualTo(1));
        Assert.That(outcome, Is.EqualTo("reset"));
        Assert.That(codex.Session.ConsumeCount, Is.EqualTo(1));
        Assert.That(added, Is.Not.Null);
        // 每次取得租約時都沒有其他租約在持有中，獨占保留期間才不會互等。
        Assert.That(coordinator.HeldCountsOnBegin, Is.Not.Empty);
        Assert.That(coordinator.HeldCountsOnBegin, Is.All.Zero);
        Assert.That(coordinator.IsBusy, Is.False);
        Assert.That(coordinator.ActiveOperationCount, Is.Zero);
    }

    private sealed class NestingRecorder(IBusyCoordinator inner) : IBusyCoordinator {
        public List<int> HeldCountsOnBegin { get; } = [];

        public bool IsBusy => inner.IsBusy;

        public int ActiveOperationCount => inner.ActiveOperationCount;

        public bool IsAccepting => inner.IsAccepting;

        public event EventHandler? BusyChanged {
            add => inner.BusyChanged += value;
            remove => inner.BusyChanged -= value;
        }

        public ValueTask<IOperationLease> BeginOperationAsync(
            BusyOperationOptions? options = null,
            CancellationToken cancellationToken = default
        ) {
            HeldCountsOnBegin.Add(inner.ActiveOperationCount);
            return inner.BeginOperationAsync(options, cancellationToken);
        }

        public ValueTask<IAsyncDisposable> AcquireExclusiveAsync(CancellationToken cancellationToken = default) {
            return inner.AcquireExclusiveAsync(cancellationToken);
        }

        public void StopAccepting(StopAcceptingOptions? options = null) {
            inner.StopAccepting(options);
        }

        public void ResumeAccepting() {
            inner.ResumeAccepting();
        }

        public Task WaitForIdleAsync(CancellationToken cancellationToken = default) {
            return inner.WaitForIdleAsync(cancellationToken);
        }
    }
}
