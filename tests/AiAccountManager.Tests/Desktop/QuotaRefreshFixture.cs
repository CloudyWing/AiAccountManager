using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Tests.Agy;
using CloudyWing.AiAccountManager.Tests.Claude;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 以實際的排程器與額度服務組裝重新整理服務，只替換外部查詢與儲存。
/// </summary>
internal sealed class QuotaRefreshFixture : IDisposable {
    private readonly ClaudeQuotaScheduler claudeScheduler;
    private readonly AgyQuotaScheduler agyScheduler;

    public QuotaRefreshFixture() {
        ClaudeProfiles = [
            ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-a", "org-a"),
            ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-b", "org-b")
        ];
        ClaudeAccounts = new ClaudeTestAccountRepository(ClaudeProfiles);
        ClaudeTestProfileStore profileStore = new();
        for (int index = 0; index < ClaudeProfiles.Length; index++) {
            string suffix = index == 0 ? "a" : "b";
            ClaudeAccountProfile.DesktopSnapshot snapshot = ClaudeTestData.CreateSnapshot("account-" + suffix, "token-" + suffix);
            ClaudeAccounts.AddSnapshot(ClaudeProfiles[index].ProfileId, snapshot);
            profileStore.SetCandidates(snapshot, "token-" + suffix);
            ClaudeClient.ProfileResults["token-" + suffix] = ClaudeTestData.VerifiedProfile("account-" + suffix, "org-" + suffix);
            ClaudeClient.UsageResults["token-" + suffix] = new(
                IClaudeOAuthClient.Outcome.Success,
                ClaudeTestData.ReadFixture("usage-new-limits.json"),
                null,
                null
            );
        }

        SettingsService settings = new(new FakeSettingsRepository(AppSettings.Defaults), new FakeAccountCatalogRepository());
        claudeScheduler = new ClaudeQuotaScheduler(settings, ClaudeAccounts, new ClaudeQuotaService(
            ClaudeAccounts,
            profileStore,
            ClaudeClient,
            new ClaudeTestQuotaRepository(),
            ClaudeTestData.CreateOperationGate(),
            new ClaudeTestClock()
        ));
        CodexScheduler = new CodexQuotaScheduler(settings, Codex.Catalog, Codex.Service);
        agyScheduler = new AgyQuotaScheduler(settings, new AgyQuotaService(
            AgyClient,
            new AgyTestQuotaRepository(),
            new BusyCoordinator(),
            new AgyTestClock()
        ));
        Service = new QuotaRefreshService(claudeScheduler, CodexScheduler, agyScheduler);
    }

    public ClaudeAccountProfile[] ClaudeProfiles { get; }

    public ClaudeTestAccountRepository ClaudeAccounts { get; }

    public ClaudeTestOAuthClient ClaudeClient { get; } = new();

    public QuotaTestContext Codex { get; } = new();

    public CodexQuotaScheduler CodexScheduler { get; }

    public AgyTestUsageClient AgyClient { get; } = new();

    public QuotaRefreshService Service { get; }

    public void Dispose() {
        Service.Dispose();
        claudeScheduler.Dispose();
        CodexScheduler.Dispose();
        agyScheduler.Dispose();
    }

    public static async Task WaitUntilAsync(Func<bool> condition) {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition()) {
            await Task.Delay(10, timeout.Token);
        }
    }
}
