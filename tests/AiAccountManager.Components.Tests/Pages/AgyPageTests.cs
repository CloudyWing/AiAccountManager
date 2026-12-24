using AngleSharp.Dom;
using Bunit;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.DesktopKit.Core;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Pages;

[TestFixture]
public sealed class AgyPageTests : ComponentTestBase {
    private FakeUsageClient usageClient = null!;
    private FakeQuotaRepository repository = null!;
    private IRenderedComponent<MudSnackbarProvider> snackbars = null!;

    [SetUp]
    public void SetUpFakes() {
        usageClient = new FakeUsageClient();
        repository = new FakeQuotaRepository();
    }

    [Test]
    public async Task Render_NotInstalled_ShowsUnknownWithReasonAndNoQuotaBars() {
        usageClient.Result = new AgyUsageResult(AgyUsageOutcome.NotInstalled, null);

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.Markup, Does.Contain("找不到 agy CLI，請先安裝並登入後再刷新。"));
                Assert.That(cut.Markup, Does.Contain("未知"));
                Assert.That(cut.Markup, Does.Contain("尚未取得額度。"));
                Assert.That(cut.FindAll(".quota-bar"), Is.Empty);
                Assert.That(cut.Markup, Does.Not.Contain("0%"));
                Assert.That(cut.Markup, Does.Not.Contain("已對應已保存帳號"));
                Assert.That(cut.Markup, Does.Not.Contain("1970"));
            });
        });
    }

    [Test]
    public async Task Render_ErrorWithoutSnapshot_ShowsUnknownLabelWithReasonMessage() {
        usageClient.Result = new AgyUsageResult(AgyUsageOutcome.Failed, null);

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.Find(".mud-chip").TextContent.Trim(), Is.EqualTo("未知"));
                Assert.That(cut.Markup, Does.Contain("目前無法查詢額度，請確認 agy 已登入後再刷新。"));
                Assert.That(cut.Markup, Does.Not.Contain("查詢失敗"));
                Assert.That(cut.FindAll(".quota-bar"), Is.Empty);
            });
        });
    }

    [Test]
    public async Task Render_IncompleteWithoutSnapshot_ShowsUnknownLabelWithReasonMessage() {
        usageClient.Result = new AgyUsageResult(AgyUsageOutcome.Success, "not json");

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.Find(".mud-chip").TextContent.Trim(), Is.EqualTo("未知"));
                Assert.That(cut.Markup, Does.Contain("額度資料格式無法辨識，請稍後再試。"));
                Assert.That(cut.Markup, Does.Not.Contain("資料不完整"));
            });
        });
    }

    [Test]
    public async Task Render_IncompleteWithSnapshot_ShowsIncompleteLabelAndPreviousQuota() {
        repository.Seed(CreateView(
            AgyQuotaSnapshot.RefreshStatus.Incomplete,
            "額度資料格式無法辨識，請稍後再試。顯示的是上次成功的結果。",
            retryAt: DateTimeOffset.UtcNow.AddMinutes(10)
        ));

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.Find(".mud-chip").TextContent.Trim(), Is.EqualTo("資料不完整"));
                Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(4));
            });
        });
    }

    [Test]
    public async Task Render_NoStoredData_RunsEntryRefreshOnceAndShowsQuota() {
        usageClient.Result = new AgyUsageResult(AgyUsageOutcome.Success, SampleOutput);

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(4)));
        Assert.That(usageClient.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Render_BelowFullWithEpochResetTime_ShowsUnknownResetTime() {
        usageClient.Result = new AgyUsageResult(
            AgyUsageOutcome.Success,
            """
            {"status":"SUCCESS","command":{"data":{"groups":[
              {"name":"Gemini Models","buckets":[
                {"window":"weekly","remaining_fraction":0.42,"reset_time":"1970-01-01T00:00:00Z"},
                {"window":"5h","remaining_fraction":0.9,"reset_time":"1970-01-01T00:00:00Z"}]}]}}}
            """
        );

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(2)));
        using (Assert.EnterMultipleScope()) {
            Assert.That(
                cut.FindAll(".quota-bar").Select(bar => bar.TextContent),
                Has.All.Contains("重設：未知")
            );
            Assert.That(cut.Markup, Does.Not.Contain("額度充足"));
            Assert.That(cut.Markup, Does.Not.Contain("1970"));
        }
    }

    [Test]
    public async Task Render_RecentFreshData_DoesNotQueryOnEntry() {
        repository.Seed(CreateView(AgyQuotaSnapshot.RefreshStatus.Fresh, null));

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(4)));
        Assert.Multiple(() => {
            Assert.That(usageClient.CallCount, Is.Zero);
            Assert.That(cut.Markup, Does.Contain("資料有效"));
            Assert.That(cut.Markup, Does.Contain("更新於"));
        });
    }

    [Test]
    public async Task Render_StaleData_ShowsPreviousQuotaBarsWithWarning() {
        repository.Seed(CreateView(
            AgyQuotaSnapshot.RefreshStatus.Stale,
            "目前無法查詢額度，請確認 agy 已登入後再刷新。顯示的是上次成功的結果。",
            retryAt: DateTimeOffset.UtcNow.AddMinutes(10)
        ));

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(4));
                Assert.That(cut.Markup, Does.Contain("資料已過期"));
                Assert.That(cut.Markup, Does.Contain("顯示的是上次成功的結果。"));
                Assert.That(cut.FindAll(".mud-alert-outlined-warning"), Has.Count.EqualTo(1));
            });
        });
    }

    [Test]
    public async Task ManualRefresh_Click_QueriesOnceAndDisablesButtonWhileRefreshing() {
        repository.Seed(CreateView(AgyQuotaSnapshot.RefreshStatus.Fresh, null));
        TaskCompletionSource<AgyUsageResult> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        usageClient.Handler = _ => gate.Task;
        IRenderedComponent<AgyPage> cut = await RenderPageAsync();
        cut.WaitForAssertion(() => Assert.That(cut.FindButton("刷新額度").IsDisabled(), Is.False));

        Task click = cut.FindButton("刷新額度").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.That(cut.FindButton("正在刷新…").IsDisabled(), Is.True));
        Assert.That(usageClient.CallCount, Is.EqualTo(1));
        gate.SetResult(new AgyUsageResult(AgyUsageOutcome.Success, SampleOutput));
        await click;
        cut.WaitForAssertion(() => Assert.That(cut.FindButton("刷新額度").IsDisabled(), Is.False));
        snackbars.WaitForAssertion(() => Assert.That(snackbars.Markup, Does.Contain("Antigravity 額度已更新。")));
        Assert.That(usageClient.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ManualRefresh_Failure_DoesNotShowSnackbarAndKeepsOldQuota() {
        repository.Seed(CreateView(AgyQuotaSnapshot.RefreshStatus.Fresh, null));
        usageClient.Result = new AgyUsageResult(AgyUsageOutcome.Failed, null);
        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        await cut.FindButton("刷新額度").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.Markup, Does.Contain("目前無法查詢額度，請確認 agy 已登入後再刷新。"));
                Assert.That(cut.FindAll(".quota-bar"), Has.Count.EqualTo(4));
                Assert.That(snackbars.Markup, Does.Not.Contain("Antigravity 額度已更新。"));
            });
        });
    }

    [Test]
    public async Task Render_UnknownWithoutMessage_ShowsOnlyEmptyStateText() {
        usageClient.Handler = async token => {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        };

        IRenderedComponent<AgyPage> cut = await RenderPageAsync();

        cut.WaitForAssertion(() => {
            Assert.Multiple(() => {
                Assert.That(cut.FindAll(".quota-bar"), Is.Empty);
                Assert.That(cut.Markup, Does.Contain("尚未取得額度。"));
            });
        });
    }

    private static string SampleOutput => """
        {"status":"SUCCESS","command":{"data":{"groups":[
          {"name":"Gemini Models","buckets":[
            {"window":"weekly","remaining_fraction":0.8616,"reset_time":"2026-12-08T14:39:08Z"},
            {"window":"5h","remaining_fraction":1,"reset_time":"2026-12-05T20:35:58Z"}]},
          {"name":"Claude and GPT models","buckets":[
            {"window":"weekly","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"},
            {"window":"5h","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"}]}]}}}
        """;

    private static AgyQuotaSnapshot.View CreateView(
        AgyQuotaSnapshot.RefreshStatus status,
        string? message,
        DateTimeOffset? retryAt = null
    ) {
        return new AgyQuotaSnapshot.View(
            Components.Tests.Agy.AgyQuotaCardTests.CreateSampleSnapshot(),
            status,
            DateTimeOffset.UtcNow,
            message,
            retryAt is null ? 0 : 1,
            retryAt
        );
    }

    private async Task<IRenderedComponent<AgyPage>> RenderPageAsync() {
        SettingsService settings = new(new FakeSettingsRepository(), new FakeCatalogRepository());
        await settings.InitializeAsync(CancellationToken.None);
        AgyQuotaService quotaService = new(
            usageClient,
            repository,
            new BusyCoordinator(),
            new FakeClock()
        );
        Context.Services.AddSingleton(settings);
        Context.Services.AddSingleton(quotaService);
        Context.Render<MudPopoverProvider>();
        snackbars = Context.Render<MudSnackbarProvider>();
        return Context.Render<AgyPage>();
    }

    private sealed class FakeClock : IClock {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
    }

    private sealed class FakeUsageClient : IAgyUsageClient {
        private int callCount;

        public int CallCount => Volatile.Read(ref callCount);

        public AgyUsageResult Result { get; set; } = new(AgyUsageOutcome.Failed, null);

        public Func<CancellationToken, Task<AgyUsageResult>>? Handler { get; set; }

        public Task<AgyUsageResult> QueryAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref callCount);
            return Handler?.Invoke(cancellationToken) ?? Task.FromResult(Result);
        }
    }

    private sealed class FakeQuotaRepository : IAgyQuotaRepository {
        private IAgyQuotaRepository.Snapshot? stored;
        private int version;

        public void Seed(AgyQuotaSnapshot.View view) {
            stored = new IAgyQuotaRepository.Snapshot(view, $"quota-{++version}");
        }

        public Task<IAgyQuotaRepository.Snapshot?> LoadAsync(CancellationToken cancellationToken) {
            return Task.FromResult(stored);
        }

        public Task<IAgyQuotaRepository.SaveResult> SaveAsync(
            AgyQuotaSnapshot.View view,
            string? expectedSha256,
            CancellationToken cancellationToken
        ) {
            stored = new IAgyQuotaRepository.Snapshot(view, $"quota-{++version}");
            return Task.FromResult(new IAgyQuotaRepository.SaveResult(true, stored, false));
        }
    }

    private sealed class FakeSettingsRepository : ISettingsRepository {
        public Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new ISettingsRepository.Snapshot(AppSettings.Defaults, "settings-hash"));

        public Task<ISettingsRepository.SaveResult> SaveAsync(
            AppSettings newSettings,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new ISettingsRepository.SaveResult(false, null, false));
    }

    private sealed class FakeCatalogRepository : IAccountCatalogRepository {
        public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new IAccountCatalogRepository.Snapshot([], "catalog-hash"));

        public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
            IReadOnlyList<CodexAccountProfile> accounts,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new IAccountCatalogRepository.SaveResult(false, null, false));
    }
}
