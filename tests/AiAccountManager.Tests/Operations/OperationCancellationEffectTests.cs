using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Components.Dashboard;
using CloudyWing.AiAccountManager.Tests.Agy;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Operations;

[TestFixture]
public sealed class OperationCancellationEffectTests {
    private const int NormalThreshold = 20;

    [Test]
    public async Task ClaudeRefresh_CoordinatorStopped_KeepsViewAndSendsNoNotification() {
        BusyCoordinator coordinator = new();
        ClaudeAccountProfile profile = ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-a", "org-a");
        ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeTestAccountRepository accounts = new(profile);
        accounts.AddSnapshot(profile.ProfileId, snapshot);
        ClaudeTestProfileStore profiles = new() { CurrentSnapshot = snapshot };
        profiles.CurrentCandidates = [
            new IClaudeDesktopProfileStore.TokenCandidate("token-a", "oauth:tokenCacheV2")
        ];
        profiles.SetCandidates(snapshot, "token-a");
        ClaudeTestOAuthClient oauth = new();
        oauth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        oauth.UsageResults["token-a"] = new(
            IClaudeOAuthClient.Outcome.Success, ClaudeTestData.ReadFixture("usage-new-limits.json"), null, null
        );
        StoppingOAuthClient stoppingOAuth = new(oauth, coordinator);
        ClaudeTestClock clock = new() { UtcNow = DateTimeOffset.UtcNow };
        ClaudeOperationGate gate = new(coordinator);
        ClaudeAccountService accountService = new(
            accounts, new ClaudeTestInstallationLocator(), new ClaudeTestProcessController(), profiles,
            oauth, new ClaudeTestFingerprinter(), gate, clock
        );
        ClaudeTestQuotaRepository quotas = new();
        ClaudeQuotaService service = new(accounts, profiles, stoppingOAuth, quotas, gate, clock);
        ClaudeQuotaSnapshot.View before = await service.RefreshAsync(profile.ProfileId, CancellationToken.None);
        int saveCountBefore = quotas.SaveCallCount;

        stoppingOAuth.StopOnUsage = true;
        ClaudeQuotaSnapshot.View returned = await service.RefreshAsync(profile.ProfileId, CancellationToken.None);
        coordinator.ResumeAccepting();
        ClaudeQuotaSnapshot.View after = await service.GetViewAsync(profile.ProfileId, CancellationToken.None);
        DashboardOverviewReader reader = new(null!, null!, accountService, service, null!);
        NotificationSnapshot? notification = await reader.ReadClaudeNotificationAsync(CancellationToken.None);

        Assert.That(before.Status, Is.EqualTo(ClaudeQuotaSnapshot.RefreshStatus.Fresh));
        Assert.That(returned, Is.EqualTo(before));
        Assert.That(after, Is.EqualTo(before));
        Assert.That(stoppingOAuth.StopCount, Is.EqualTo(1));
        Assert.That(quotas.SaveCallCount, Is.EqualTo(saveCountBefore));
        await AssertNoLowQuotaNotificationAsync(notification is null ? [] : [notification]);
    }

    [Test]
    public async Task ClaudeRefresh_CallerCancelled_ShowsNotSavedMessage() {
        BusyCoordinator coordinator = new();
        ClaudeAccountProfile profile = ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-a", "org-a");
        ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeTestAccountRepository accounts = new(profile);
        accounts.AddSnapshot(profile.ProfileId, snapshot);
        ClaudeTestProfileStore profiles = new();
        profiles.SetCandidates(snapshot, "token-a");
        ClaudeTestOAuthClient oauth = new();
        oauth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        using CancellationTokenSource caller = new();
        CancellingOAuthClient cancellingOAuth = new(oauth, caller);
        ClaudeQuotaService service = new(
            accounts, profiles, cancellingOAuth, new ClaudeTestQuotaRepository(),
            new ClaudeOperationGate(coordinator), new ClaudeTestClock()
        );

        ClaudeQuotaSnapshot.View view = await service.RefreshAsync(profile.ProfileId, caller.Token);

        Assert.That(view.Message, Is.EqualTo("額度查詢結果尚未保存，顯示的是上次成功的結果。"));
    }

    [Test]
    public async Task AgyRefresh_CoordinatorStopped_KeepsViewAndSendsNoNotification() {
        BusyCoordinator coordinator = new();
        AgyTestUsageClient client = new();
        AgyTestQuotaRepository quotas = new();
        AgyQuotaService service = new(
            client, quotas, coordinator, new AgyTestClock { UtcNow = DateTimeOffset.UtcNow }
        );
        AgyQuotaSnapshot.View before = await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None);
        int saveCountBefore = quotas.SaveCallCount;
        client.Handler = token => {
            coordinator.StopAccepting();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The operation lease was not cancelled.");
        };

        await Assert.CatchAsync<OperationCanceledException>(
            async () => await service.RefreshAsync(AgyRefreshTrigger.Manual, CancellationToken.None)
        );
        coordinator.ResumeAccepting();
        AgyQuotaSnapshot.View after = await service.GetViewAsync(CancellationToken.None);
        DashboardOverviewReader reader = new(null!, null!, null!, null!, service);
        IReadOnlyList<NotificationSnapshot> notifications = await reader
            .ReadAgyNotificationsAsync(CancellationToken.None);

        Assert.That(before.Status, Is.EqualTo(AgyQuotaSnapshot.RefreshStatus.Fresh));
        Assert.That(after, Is.EqualTo(before));
        Assert.That(client.CallCount, Is.EqualTo(2));
        Assert.That(quotas.SaveCallCount, Is.EqualTo(saveCountBefore));
        await AssertNoLowQuotaNotificationAsync(notifications);
    }

    [Test]
    public async Task CodexRefresh_CoordinatorStopped_KeepsFailureCountWithoutErrorAndSendsNoNotification() {
        BusyCoordinator coordinator = new();
        QuotaTestContext context = new();
        CodexQuotaService service = CreateCodexQuotaService(context, coordinator);
        Guid accountId = context.Account.AccountId;
        await context.SeedQuotaAsync(context.CreateSnapshot(context.Clock.UtcNow));
        QuotaSnapshotView before = await service.GetViewAsync(accountId, CancellationToken.None);
        int failureCountBefore = (await context.SnapshotRepository.LoadAsync(accountId, CancellationToken.None))!
            .Data!.LastAttempt!.FailureCount;
        context.Session.AccountReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> readCancelled = context.Session.AccountReadCanceledSignal;

        Task<QuotaSnapshotView> refresh = service.RefreshAsync(accountId, CancellationToken.None);
        await context.Session.AccountReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.StopAccepting();
        await readCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        QuotaSnapshotView returned = await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        coordinator.ResumeAccepting();
        QuotaRefreshAttempt attempt = (await context.SnapshotRepository.LoadAsync(accountId, CancellationToken.None))!
            .Data!.LastAttempt!;
        DashboardOverviewReader reader = new(
            new CodexLocalIdentityService(
                context.Catalog, new MatchedAuthReader(), new IdleNotifier(), new IdleProcessSource(),
                context.Fingerprinter, context.Clock
            ),
            service, null!, null!, null!
        );
        NotificationSnapshot? notification = await reader.ReadCodexNotificationAsync(CancellationToken.None);

        Assert.That(before.Status, Is.EqualTo(QuotaDisplayStatus.Fresh));
        Assert.That(attempt.FailureCount, Is.EqualTo(failureCountBefore));
        Assert.That(returned.Status, Is.Not.EqualTo(QuotaDisplayStatus.Error));
        Assert.That(returned.Message, Is.Null.Or.Empty);
        await AssertNoLowQuotaNotificationAsync(notification is null ? [] : [notification]);
    }

    [Test]
    public async Task AutoUse_CancelledBeforeAttemptIsRecorded_RecordsNothingAndSendsNoNotification() {
        AutoUseFixture fixture = await AutoUseFixture.CreateAsync();
        fixture.Repository.BeforeBegin = token => {
            fixture.Coordinator.StopAccepting();
            token.ThrowIfCancellationRequested();
        };
        using CodexResetCreditAutoUseService service = fixture.CreateService();

        await service.StartAsync();
        await fixture.Repository.BeginCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Delay.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        Assert.That(fixture.Repository.Items, Is.Empty);
        Assert.That(fixture.Context.Session.ConsumeCount, Is.Zero);
        Assert.That(fixture.Notifications.Requests, Is.Empty);
    }

    [Test]
    public async Task AutoUse_CancelledAfterRequestIsSent_RecordsUnconfirmed() {
        AutoUseFixture fixture = await AutoUseFixture.CreateAsync();
        fixture.Context.Session.ConsumeInProgress = async token => {
            fixture.Coordinator.StopAccepting();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        using CodexResetCreditAutoUseService service = fixture.CreateService();

        await service.StartAsync();
        await fixture.Repository.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync(CancellationToken.None);

        Assert.That(fixture.Repository.Items.Single().Result, Is.EqualTo("unconfirmed"));
        Assert.That(fixture.Context.Session.ConsumeCount, Is.EqualTo(1));
    }

    private static CodexQuotaService CreateCodexQuotaService(QuotaTestContext context, IBusyCoordinator coordinator) {
        return new(
            context.Catalog, context.SnapshotRepository, context.SettingsRepository, context.Factory,
            new QuotaResponseParser(), context.Fingerprinter, context.Clock, coordinator
        );
    }

    private static async Task AssertNoLowQuotaNotificationAsync(IReadOnlyList<NotificationSnapshot> snapshots) {
        RecordingSink sink = new();
        await new LowQuotaNotificationEvaluator(sink, new MemoryNotificationStore())
            .EvaluateAsync(snapshots, true, NormalThreshold, CancellationToken.None);

        // 對照組：同一份快照的剩餘量改為零時會發出通知，確認上面的零次不是因為沒有快照可評估。
        NotificationSnapshot[] depleted = snapshots
            .Select(snapshot => snapshot with {
                Windows = snapshot.Windows.Select(window => window with { RemainingPercent = 0m }).ToArray()
            })
            .ToArray();
        RecordingSink control = new();
        await new LowQuotaNotificationEvaluator(control, new MemoryNotificationStore())
            .EvaluateAsync(depleted, true, NormalThreshold, CancellationToken.None);

        Assert.That(control.Requests, Is.Not.Empty);
        Assert.That(sink.Requests, Is.Empty);
    }

    private sealed class StoppingOAuthClient(IClaudeOAuthClient inner, IBusyCoordinator coordinator)
        : IClaudeOAuthClient {
        public bool StopOnUsage { get; set; }

        public int StopCount { get; private set; }

        public Task<IClaudeOAuthClient.ProfileResult> GetProfileAsync(
            string bearerToken,
            CancellationToken cancellationToken
        ) {
            return inner.GetProfileAsync(bearerToken, cancellationToken);
        }

        public Task<IClaudeOAuthClient.UsageResult> GetUsageAsync(
            string bearerToken,
            CancellationToken cancellationToken
        ) {
            if (StopOnUsage) {
                StopCount++;
                coordinator.StopAccepting();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return inner.GetUsageAsync(bearerToken, cancellationToken);
        }
    }

    private sealed class CancellingOAuthClient(IClaudeOAuthClient inner, CancellationTokenSource caller)
        : IClaudeOAuthClient {
        public Task<IClaudeOAuthClient.ProfileResult> GetProfileAsync(
            string bearerToken,
            CancellationToken cancellationToken
        ) {
            return inner.GetProfileAsync(bearerToken, cancellationToken);
        }

        public async Task<IClaudeOAuthClient.UsageResult> GetUsageAsync(
            string bearerToken,
            CancellationToken cancellationToken
        ) {
            await caller.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return await inner.GetUsageAsync(bearerToken, cancellationToken);
        }
    }

    private sealed class AutoUseFixture {
        private AutoUseFixture(QuotaTestContext context, SettingsService settings) {
            Context = context;
            Settings = settings;
        }

        public QuotaTestContext Context { get; }

        public SettingsService Settings { get; }

        public BusyCoordinator Coordinator { get; } = new();

        public RecordingAttemptRepository Repository { get; } = new();

        public RecordingDelay Delay { get; } = new();

        public RecordingSink Notifications { get; } = new();

        public static async Task<AutoUseFixture> CreateAsync() {
            QuotaTestContext context = new();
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
            SettingsService settings = new(context.SettingsRepository, context.Catalog);
            await settings.InitializeAsync(CancellationToken.None);
            await settings.SaveAsync(
                settings.Settings! with { AutoUseResetCredits = true, QuotaRefreshIntervalMinutes = 30 },
                CancellationToken.None
            );
            return new(context, settings);
        }

        public CodexResetCreditAutoUseService CreateService() {
            return new(
                Settings, CreateCodexQuotaService(Context, Coordinator), Repository, Delay, Context.Clock,
                Notifications
            );
        }
    }

    private sealed class RecordingAttemptRepository : ICodexResetCreditAttemptRepository {
        public List<CodexResetCreditAttempt> Items { get; } = [];

        public Action<CancellationToken>? BeforeBegin { get; set; }

        public TaskCompletionSource BeginCalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<CodexResetCreditAttempt>> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<CodexResetCreditAttempt>>(Items.ToArray());

        public Task<bool> TryBeginAsync(CodexResetCreditAttempt attempt, CancellationToken cancellationToken) {
            BeginCalled.TrySetResult();
            BeforeBegin?.Invoke(cancellationToken);
            Items.Add(attempt);
            return Task.FromResult(true);
        }

        public Task CompleteAsync(CodexResetCreditAttempt attempt, CancellationToken cancellationToken) {
            Items[0] = attempt;
            Completed.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingDelay : ICodexResetCreditDelay {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken) {
            Waiting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class RecordingSink : INotificationSink {
        public List<NotificationRequest> Requests { get; } = [];

        public event Action<string>? Activated {
            add { }
            remove { }
        }

        public Task<bool> SendAsync(NotificationRequest request, CancellationToken cancellationToken) {
            Requests.Add(request);
            return Task.FromResult(true);
        }
    }

    private sealed class MemoryNotificationStore : INotificationDedupStore {
        private IReadOnlyCollection<string> keys = [];

        public Task<IReadOnlyCollection<string>> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(keys);

        public Task SaveAsync(IReadOnlyCollection<string> value, CancellationToken cancellationToken) {
            keys = value;
            return Task.CompletedTask;
        }
    }

    private sealed class MatchedAuthReader : ICodexLocalAuthIdentityReader {
        public Task<CodexLocalAuthReadResult> ReadCurrentAsync(CancellationToken cancellationToken) {
            return Task.FromResult(new CodexLocalAuthReadResult(
                CodexLocalAuthReadStatus.Success,
                new CodexLocalAuthIdentity("chatgpt-account-123", "person@example.test")
            ));
        }
    }

    private sealed class IdleNotifier : ICodexLocalAuthFileChangeNotifier {
        public event Action? FileChanged {
            add { }
            remove { }
        }

        public event Action<bool>? MonitoringAvailabilityChanged {
            add { }
            remove { }
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class IdleProcessSource : ICodexDesktopProcessStatusSource {
        public Task<CodexDesktopProcessStatusSnapshot> ReadStatusAsync(CancellationToken cancellationToken) {
            return Task.FromResult(new CodexDesktopProcessStatusSnapshot(
                CodexDesktopProcessStatus.Unknown, DateTimeOffset.UtcNow
            ));
        }
    }
}
