using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Storage;

[TestFixture]
public sealed class SettingsServiceUpdateTests {
    [Test]
    public async Task UpdateAsync_TwoConcurrentCalls_KeepsBothChanges() {
        BlockingSettingsRepository repository = new(AppSettings.Defaults);
        SettingsService service = new(repository, new EmptyCatalogRepository());
        await service.InitializeAsync(CancellationToken.None);

        Task<bool> first = service.UpdateAsync(current => current with { ThemeMode = AppThemeMode.Dark }, CancellationToken.None);
        await repository.FirstSaveStarted;
        Task<bool> second = service.UpdateAsync(current => current with { MinimizeToTray = true }, CancellationToken.None);
        repository.ReleaseSaves();

        Assert.Multiple(async () => {
            Assert.That(await first, Is.True);
            Assert.That(await second, Is.True);
        });
        Assert.Multiple(() => {
            Assert.That(repository.Current.ThemeMode, Is.EqualTo(AppThemeMode.Dark));
            Assert.That(repository.Current.MinimizeToTray, Is.True);
            Assert.That(service.Settings, Is.EqualTo(repository.Current));
        });
    }

    [Test]
    public async Task UpdateAsync_InvalidResult_ReturnsFalseAndDoesNotSave() {
        BlockingSettingsRepository repository = new(AppSettings.Defaults);
        repository.ReleaseSaves();
        SettingsService service = new(repository, new EmptyCatalogRepository());
        await service.InitializeAsync(CancellationToken.None);

        bool saved = await service.UpdateAsync(
            current => current with { QuotaRefreshIntervalMinutes = 0 },
            CancellationToken.None
        );

        Assert.Multiple(() => {
            Assert.That(saved, Is.False);
            Assert.That(service.SettingsError, Is.Not.Null);
            Assert.That(repository.Current, Is.EqualTo(AppSettings.Defaults));
        });
    }

    private sealed class BlockingSettingsRepository(AppSettings settings) : ISettingsRepository {
        private readonly TaskCompletionSource firstSaveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int version;

        public AppSettings Current { get; private set; } = settings;

        public Task FirstSaveStarted => firstSaveStarted.Task;

        public void ReleaseSaves() => release.TrySetResult();

        public Task<ISettingsRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new ISettingsRepository.Snapshot(Current, $"hash-{version}"));

        public async Task<ISettingsRepository.SaveResult> SaveAsync(
            AppSettings newSettings,
            string expectedSha256,
            CancellationToken cancellationToken
        ) {
            firstSaveStarted.TrySetResult();
            await release.Task;
            if (expectedSha256 != $"hash-{version}") {
                return new ISettingsRepository.SaveResult(false, null, true);
            }

            version++;
            Current = newSettings;
            return new ISettingsRepository.SaveResult(
                true,
                new ISettingsRepository.Snapshot(newSettings, $"hash-{version}"),
                false
            );
        }
    }

    private sealed class EmptyCatalogRepository : IAccountCatalogRepository {
        public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken)
            => Task.FromResult(new IAccountCatalogRepository.Snapshot([], "catalog-hash"));

        public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
            IReadOnlyList<CodexAccountProfile> accounts,
            string expectedSha256,
            CancellationToken cancellationToken
        ) => Task.FromResult(new IAccountCatalogRepository.SaveResult(false, null, false));
    }
}
