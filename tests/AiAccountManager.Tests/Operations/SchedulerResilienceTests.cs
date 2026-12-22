using System.Reflection;
using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Tests.Agy;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Operations;

[TestFixture]
public sealed class SchedulerResilienceTests {
    [Test]
    public async Task Schedulers_CoordinatorStoppedThenResumed_RefreshInNextRoundUntilStoppingTokenIsCancelled() {
        BusyCoordinator coordinator = new();
        CountingCoordinator claudeCoordinator = new(coordinator);
        CountingCoordinator agyCoordinator = new(coordinator);
        CountingCoordinator codexCoordinator = new(coordinator);
        CountingCoordinator autoUseCoordinator = new(coordinator);
        SettingsService settings = await CreateSettingsAsync(AppSettings.Defaults with {
            QuotaRefreshIntervalMinutes = 1
        });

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
            new ClaudeOperationGate(claudeCoordinator), new ClaudeTestClock()
        );

        AgyTestUsageClient agyClient = new();
        AgyQuotaService agy = new(agyClient, new AgyTestQuotaRepository(), agyCoordinator, new AgyTestClock());

        QuotaTestContext codex = new();
        CodexQuotaService codexQuota = CreateCodexQuotaService(codex, codexCoordinator);

        // 自動使用重置券的排程只在啟用當下與用券時呼叫伺服器，先備妥一張已到使用時間的券。
        QuotaTestContext autoUse = new();
        SeedDueResetCredit(autoUse);
        CodexQuotaService autoUseQuota = CreateCodexQuotaService(autoUse, autoUseCoordinator);
        await autoUseQuota.RefreshAsync(autoUse.Account.AccountId, CancellationToken.None);
        int seedAttempts = autoUseCoordinator.Attempts;
        SettingsService autoUseSettings = new(autoUse.SettingsRepository, autoUse.Catalog);
        await autoUseSettings.InitializeAsync(CancellationToken.None);
        await autoUseSettings.SaveAsync(
            autoUseSettings.Settings! with { AutoUseResetCredits = true }, CancellationToken.None
        );
        ReleasableDelay delay = new();

        using ClaudeQuotaScheduler claudeScheduler = new(settings, claudeAccounts, claude);
        using AgyQuotaScheduler agyScheduler = new(settings, agy);
        using CodexQuotaScheduler codexScheduler = new(settings, codex.Catalog, codexQuota);
        using CodexResetCreditAutoUseService autoUseService = new(
            autoUseSettings, autoUseQuota,
            new AcceptingAttemptRepository(), delay, autoUse.Clock
        );

        coordinator.StopAccepting();
        await claudeScheduler.StartAsync();
        await agyScheduler.StartAsync();
        await codexScheduler.StartAsync();
        await autoUseService.StartAsync();
        await WaitUntilAsync(
            () => claudeCoordinator.Attempts > 0 && agyCoordinator.Attempts > 0
                && codexCoordinator.Attempts > 0 && autoUseCoordinator.Attempts > seedAttempts,
            TimeSpan.FromSeconds(5)
        );
        await delay.WaitForTimerAsync();
        int firstRoundRefreshes = oauth.UsageTokens.Count + agyClient.CallCount
            + codex.Factory.CreateCount + autoUse.Session.ConsumeCount;

        coordinator.ResumeAccepting();
        await WaitUntilAsync(
            () => {
                // 排程可能因狀態變更提前結束前一次等待，持續放行到下一輪確實執行。
                delay.Release();
                return oauth.UsageTokens.Count > 0 && agyClient.CallCount > 0
                    && codex.Factory.CreateCount > 0 && autoUse.Session.ConsumeCount > 0;
            },
            TimeSpan.FromSeconds(90),
            () => $"claude={oauth.UsageTokens.Count} agy={agyClient.CallCount} "
                + $"codex={codex.Factory.CreateCount} autoUse={autoUse.Session.ConsumeCount}"
        );
        bool[] completedAfterSecondRound = [
            GetLoop(claudeScheduler, "loopTask").IsCompleted,
            GetLoop(agyScheduler, "loopTask").IsCompleted,
            GetLoop(codexScheduler, "loopTask").IsCompleted,
            GetLoop(autoUseService, "loop").IsCompleted
        ];

        await claudeScheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await agyScheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await codexScheduler.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await autoUseService.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope()) {
            Assert.That(firstRoundRefreshes, Is.Zero);
            Assert.That(completedAfterSecondRound, Is.All.False);
            Assert.That(GetLoop(claudeScheduler, "loopTask").IsCompleted, Is.True);
            Assert.That(GetLoop(agyScheduler, "loopTask").IsCompleted, Is.True);
            Assert.That(GetLoop(codexScheduler, "loopTask").IsCompleted, Is.True);
            Assert.That(GetLoop(autoUseService, "loop").IsCompleted, Is.True);
        }
    }

    private static async Task<SettingsService> CreateSettingsAsync(AppSettings value) {
        SettingsService settings = new(new FakeSettingsRepository(value), new FakeAccountCatalogRepository());
        await settings.InitializeAsync(CancellationToken.None);
        return settings;
    }

    private static CodexQuotaService CreateCodexQuotaService(QuotaTestContext context, IBusyCoordinator coordinator) {
        return new(
            context.Catalog, context.SnapshotRepository, context.SettingsRepository, context.Factory,
            new QuotaResponseParser(), context.Fingerprinter, context.Clock, coordinator
        );
    }

    private static void SeedDueResetCredit(QuotaTestContext context) {
        context.Session.RateLimits = JsonSerializer.SerializeToElement(new {
            accountId = "chatgpt-account-123",
            rateLimits = new {
                primary = new { usedPercent = 20, windowDurationMins = 300 },
                secondary = new { usedPercent = 35, windowDurationMins = 10080 }
            },
            rateLimitResetCredits = new {
                availableCount = 1,
                credits = new[] {
                    new {
                        id = "credit-1",
                        resetType = "codexRateLimits",
                        status = "available",
                        grantedAt = context.Clock.UtcNow.ToUnixTimeSeconds(),
                        expiresAt = context.Clock.UtcNow.AddMinutes(30).ToUnixTimeSeconds(),
                        title = "券",
                        description = (string?)null
                    }
                }
            }
        });
    }

    private static Task GetLoop(object owner, string fieldName) {
        FieldInfo field = owner.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task)field.GetValue(owner)!;
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout,
        Func<string>? describe = null
    ) {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (!condition()) {
            if (DateTimeOffset.UtcNow >= deadline) {
                throw new AssertionException(
                    $"The background services did not reach the expected state. {describe?.Invoke()}"
                );
            }

            await Task.Delay(20);
        }
    }

    private sealed class CountingCoordinator(IBusyCoordinator inner) : IBusyCoordinator {
        private int attempts;

        public int Attempts => Volatile.Read(ref attempts);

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
            Interlocked.Increment(ref attempts);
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

    private sealed class ReleasableDelay : ICodexResetCreditDelay {
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken) {
            Task current = Volatile.Read(ref release).Task;
            waiting.TrySetResult();
            await current.WaitAsync(cancellationToken);
        }

        public Task WaitForTimerAsync() => waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void Release() {
            Interlocked.Exchange(
                ref release, new(TaskCreationOptions.RunContinuationsAsynchronously)
            ).TrySetResult();
        }
    }

    private sealed class AcceptingAttemptRepository : ICodexResetCreditAttemptRepository {
        public Task<IReadOnlyList<CodexResetCreditAttempt>> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<CodexResetCreditAttempt>>([]);

        public Task<bool> TryBeginAsync(CodexResetCreditAttempt attempt, CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task CompleteAsync(CodexResetCreditAttempt attempt, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
