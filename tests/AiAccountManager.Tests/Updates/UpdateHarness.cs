using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 以 App 實際的服務註冊組裝更新功能，引擎、時間、套件身分與啟動項目改用測試替身。
/// </summary>
internal sealed class UpdateHarness : IAsyncDisposable {
    public const string FeedA = "https://updates.example.test/a";
    public const string FeedB = "https://updates.example.test/b";

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    private readonly string root;
    private readonly ServiceProvider provider;

    private UpdateHarness(string root, ServiceProvider provider, FakeUpdateEngine engine, ManualTimeProvider time) {
        this.root = root;
        this.provider = provider;
        Engine = engine;
        Time = time;
    }

    public FakeUpdateEngine Engine { get; }

    public ManualTimeProvider Time { get; }

    public IServiceProvider Services => provider;

    public SettingsService Settings => provider.GetRequiredService<SettingsService>();

    public ControlledSettingsRepository Repository
        => (ControlledSettingsRepository)provider.GetRequiredService<ISettingsRepository>();

    public IUpdateService Updates => provider.GetRequiredService<IUpdateService>();

    public BusyCoordinator Coordinator => (BusyCoordinator)provider.GetRequiredService<IBusyCoordinator>();

    public CodexQuotaScheduler Scheduler => provider.GetRequiredService<CodexQuotaScheduler>();

    public CountingCatalogRepository Catalog
        => (CountingCatalogRepository)provider.GetRequiredService<IAccountCatalogRepository>();

    public int StartupReadCount
        => ((CountingStartupRegistration)provider.GetRequiredService<SettingsService.IStartupRegistration>()).ReadCount;

    public string SettingsPath => Path.Combine(root, "settings.json");

    public static async Task<UpdateHarness> CreateAsync(
        string? feedUrl = null,
        bool autoCheck = true,
        bool initialize = true,
        Action<IServiceCollection>? configureServices = null
    ) {
        string root = Path.Combine(Path.GetTempPath(), "AiAccountManager.UpdateTests", Guid.NewGuid().ToString("N"));
        FakeUpdateEngine engine = new();
        ManualTimeProvider time = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root }
        ));
        // 實際啟動時由套件宿主註冊，測試須自行補上。
        services.AddSingleton<AtomicFileStore>();
        services.AddAiAccountManagerDesktop(true);
        services.AddSingleton<IUpdateEngine>(engine);
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IPackageIdentity>(NoPackageIdentity.Instance);
        services.AddSingleton<SettingsService.IStartupRegistration, CountingStartupRegistration>();
        services.AddSingleton<IAccountCatalogRepository>(provider => new CountingCatalogRepository(
            ActivatorUtilities.CreateInstance<JsonAccountCatalogRepository>(provider)
        ));
        services.AddSingleton<ISettingsRepository>(provider => new ControlledSettingsRepository(
            ActivatorUtilities.CreateInstance<JsonSettingsRepository>(provider)
        ));
        configureServices?.Invoke(services);
        UpdateHarness harness = new(root, services.BuildServiceProvider(), engine, time);

        ISettingsRepository repository = harness.Repository;
        ISettingsRepository.Snapshot initial = await repository.LoadAsync(CancellationToken.None);
        await repository.SaveAsync(
            initial.Settings with { UpdateFeedUrl = feedUrl, AutoCheckUpdates = autoCheck },
            initial.Sha256,
            CancellationToken.None
        );
        harness.Repository.ResetSaveStarted();
        if (initialize) {
            await harness.Settings.InitializeAsync(CancellationToken.None);
        }

        return harness;
    }

    public static async Task WaitUntilAsync(Func<bool> condition, string description) {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
        while (!condition()) {
            if (DateTimeOffset.UtcNow >= deadline) {
                Assert.Fail("逾時仍未達成：" + description);
            }

            await Task.Delay(10);
        }
    }

    public async Task DownloadUpdateAsync() {
        await Updates.CheckAsync();
        UpdateState state = await Updates.DownloadAsync();
        Assert.That(state.Phase, Is.EqualTo(UpdatePhase.Ready));
    }

    public Task<bool> SaveFeedAsync(string? feedUrl)
        => Settings.UpdateAsync(current => current with { UpdateFeedUrl = feedUrl }, CancellationToken.None);

    /// <summary>
    /// 繞過設定服務直接改寫檔案，模擬其他寫入者。
    /// </summary>
    public async Task WriteStoredSettingsAsync(Func<AppSettings, AppSettings> change) {
        ISettingsRepository.Snapshot stored = await Repository.LoadAsync(CancellationToken.None);
        await Repository.SaveAsync(change(stored.Settings), stored.Sha256, CancellationToken.None);
    }

    public ValueTask DisposeProviderAsync() => provider.DisposeAsync();

    public async ValueTask DisposeAsync() {
        await provider.DisposeAsync();
        if (Directory.Exists(root)) {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CountingStartupRegistration : SettingsService.IStartupRegistration {
        public int ReadCount { get; private set; }

        public string? Read() {
            ReadCount++;
            return null;
        }

        public void SetEnabled(bool enabled, bool startMinimized) { }

        public void Restore(string? value) { }
    }
}
