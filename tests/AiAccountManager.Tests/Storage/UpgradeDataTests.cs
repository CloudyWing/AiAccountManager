using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.AiAccountManager.Windows.Security;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Storage;

/// <summary>
/// 以 0.6.0 寫出的檔案內容驗證升級後可讀出相同的值，並能無衝突寫回。
/// </summary>
/// <remarks>
/// 檔案內容在此以文字寫死，不由目前的型別序列化產生，才能偵測格式被改動。
/// </remarks>
[TestFixture]
public sealed class UpgradeDataTests {
    private const string FullSettings = """
        {
          "schemaVersion": 1,
          "quotaRefreshIntervalMinutes": 15,
          "updateFeedUrl": "https://updates.example.test/releases",
          "themeMode": "Dark",
          "minimizeToTray": true,
          "startWithWindows": true,
          "lowQuotaNotificationsEnabled": false,
          "lowQuotaThresholdPercent": 35,
          "isCodexResetNewsEnabled": false,
          "autoUseResetCredits": true,
          "autoUseResetCreditsMinutes": 60
        }
        """;

    private const string SettingsWithoutOptionalFields = """
        {
          "schemaVersion": 1,
          "quotaRefreshIntervalMinutes": 30,
          "updateFeedUrl": null
        }
        """;

    private const string Catalog = """
        {
          "schemaVersion": 1,
          "accounts": [
            {
              "accountId": "11111111-2222-3333-4444-555555555555",
              "alias": "Work",
              "maskedIdentity": "u•••@example.test",
              "identityFingerprint": "AABBCC",
              "profileRevision": 3,
              "createdAt": "2026-01-02T03:04:05+00:00",
              "status": "connected",
              "externalAccountId": "external-1",
              "fallbackIdentityFingerprint": "DDEEFF"
            }
          ]
        }
        """;

    private const string QuotaSnapshot = """
        {
          "schemaVersion": 1,
          "snapshot": {
            "accountId": "11111111-2222-3333-4444-555555555555",
            "identityFingerprint": "AABBCC",
            "profileRevision": 3,
            "lastSuccessfulSnapshot": {
              "retrievedAtUtc": "2026-01-02T03:04:05+00:00",
              "fiveHour": { "durationMinutes": 300, "remainingPercent": 40, "resetsAtUtc": "2026-01-02T05:00:00+00:00" },
              "weekly": { "durationMinutes": 10080, "remainingPercent": 70, "resetsAtUtc": null },
              "resetCredits": { "availableCount": 2, "credits": null },
              "freePlanWindow": null
            },
            "lastAttempt": {
              "status": "error",
              "attemptedAtUtc": "2026-01-02T03:10:00+00:00",
              "failureCode": "timeout",
              "failureCount": 2,
              "retryAtUtc": "2026-01-02T03:20:00+00:00",
              "missingWindows": []
            }
          }
        }
        """;

    private static readonly Guid AccountId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private string? dataRoot;
    private UserDataDirectory? dataDirectory;

    private string DataRoot => dataRoot ?? throw new InvalidOperationException("Test data directory is not initialized.");

    private UserDataDirectory DataDirectory
        => dataDirectory ?? throw new InvalidOperationException("Test data directory is not initialized.");

    [SetUp]
    public void SetUp() {
        dataRoot = Path.Combine(Path.GetTempPath(), "AiAccountManager.Tests", Guid.NewGuid().ToString("N"));
        dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(dataRoot);
        dataDirectory.EnsureCreated();
    }

    [TearDown]
    public void TearDown() {
        if (dataRoot is not null && Directory.Exists(dataRoot)) {
            Directory.Delete(dataRoot, recursive: true);
        }
    }

    [Test]
    public async Task Settings_Version060FullFile_LoadsSameValuesAndSavesWithoutConflict() {
        WriteDataFile("settings.json", FullSettings);
        JsonSettingsRepository repository = CreateSettingsRepository();
        AppSettings expected = new(
            1, 15, "https://updates.example.test/releases", AppThemeMode.Dark,
            true, true, false, 35, false, true, 60, true, true
        );

        ISettingsRepository.Snapshot loaded = await repository.LoadAsync(CancellationToken.None);
        ISettingsRepository.SaveResult saved = await repository
            .SaveAsync(loaded.Settings, loaded.Sha256, CancellationToken.None);
        ISettingsRepository.Snapshot reloaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded.Settings, Is.EqualTo(expected));
            Assert.That(saved.Saved, Is.True);
            Assert.That(saved.Conflict, Is.False);
            Assert.That(reloaded.Settings, Is.EqualTo(expected));
            Assert.That(ReadSchemaVersion("settings.json"), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Settings_Version060FileWithoutOptionalFields_UsesDefaultsAndSavesWithoutConflict() {
        WriteDataFile("settings.json", SettingsWithoutOptionalFields);
        JsonSettingsRepository repository = CreateSettingsRepository();
        AppSettings expected = AppSettings.Defaults with { QuotaRefreshIntervalMinutes = 30 };

        ISettingsRepository.Snapshot loaded = await repository.LoadAsync(CancellationToken.None);
        ISettingsRepository.SaveResult saved = await repository
            .SaveAsync(loaded.Settings, loaded.Sha256, CancellationToken.None);
        ISettingsRepository.Snapshot reloaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded.Settings, Is.EqualTo(expected));
            Assert.That(reloaded.Settings, Is.EqualTo(expected));
            Assert.That(loaded.Settings.StartMinimizedWithWindows, Is.True);
            Assert.That(loaded.Settings.AutoCheckUpdates, Is.True);
            Assert.That(saved.Saved, Is.True);
            Assert.That(ReadSchemaVersion("settings.json"), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Catalog_Version060File_LoadsSameValuesAndSavesWithoutConflict() {
        WriteDataFile("catalog.json", Catalog);
        JsonAccountCatalogRepository repository = new(new AtomicFileStore(DataDirectory));
        CodexAccountProfile expected = new(
            AccountId, "Work", "u•••@example.test", "AABBCC", 3,
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "connected", "external-1", "DDEEFF"
        );

        IAccountCatalogRepository.Snapshot loaded = await repository.LoadAsync(CancellationToken.None);
        IAccountCatalogRepository.SaveResult saved = await repository
            .SaveAsync(loaded.Accounts, loaded.Sha256, CancellationToken.None);
        IAccountCatalogRepository.Snapshot reloaded = await repository.LoadAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(loaded.Accounts, Is.EqualTo(new[] { expected }));
            Assert.That(saved.Saved, Is.True);
            Assert.That(saved.Conflict, Is.False);
            Assert.That(reloaded.Accounts, Is.EqualTo(new[] { expected }));
            Assert.That(ReadSchemaVersion("catalog.json"), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task QuotaSnapshot_Version060File_LoadsSameValuesAndSavesWithoutConflict() {
        string relativePath = Path.Combine("quota", "quota-" + AccountId.ToString("N") + ".json");
        WriteDataFile(relativePath, QuotaSnapshot);
        JsonQuotaSnapshotRepository repository = new(new AtomicFileStore(DataDirectory));

        IQuotaSnapshotRepository.Snapshot? loaded = await repository.LoadAsync(AccountId, CancellationToken.None);
        Assert.That(loaded, Is.Not.Null);
        IQuotaSnapshotRepository.SaveResult saved = await repository
            .SaveAsync(loaded!.Data, loaded.Sha256, CancellationToken.None);
        IQuotaSnapshotRepository.Snapshot? reloaded = await repository.LoadAsync(AccountId, CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            AssertQuotaValues(loaded.Data);
            Assert.That(saved.Saved, Is.True);
            Assert.That(saved.Conflict, Is.False);
            AssertQuotaValues(reloaded!.Data);
            Assert.That(ReadSchemaVersion(relativePath), Is.EqualTo(1));
        }
    }

    [Test]
    public void IdentityKey_CreatedByVersion060_ProducesSameFingerprintAndKeepsKeyFile() {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        // 熵在此寫死，才能偵測產品端的熵被改動而使既有金鑰無法解開。
        byte[] protectedKey = ProtectedData.Protect(
            key, "AiAccountManager/identity-key/v1"u8.ToArray(), DataProtectionScope.CurrentUser
        );
        string keyPath = Path.Combine(DataRoot, "secrets", "identity-key.dpapi");
        Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
        File.WriteAllBytes(keyPath, protectedKey);
        using WindowsIdentityFingerprinter fingerprinter = new(
            DataDirectory, WindowsServiceCollectionExtensions.CreateSecretProtector()
        );

        string fingerprint = fingerprinter.CreateFingerprint("external-1", null, "chatgpt");

        using (Assert.EnterMultipleScope()) {
            Assert.That(
                fingerprint,
                Is.EqualTo(Convert.ToHexString(HMACSHA256.HashData(key, "account:external-1"u8.ToArray())))
            );
            Assert.That(File.ReadAllBytes(keyPath), Is.EqualTo(protectedKey));
        }
    }

    private static void AssertQuotaValues(QuotaSnapshotRecord record) {
        DateTimeOffset retrievedAt = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Assert.That(record.AccountId, Is.EqualTo(AccountId));
        Assert.That(record.IdentityFingerprint, Is.EqualTo("AABBCC"));
        Assert.That(record.ProfileRevision, Is.EqualTo(3));
        Assert.That(record.LastSuccessfulSnapshot!.RetrievedAtUtc, Is.EqualTo(retrievedAt));
        Assert.That(
            record.LastSuccessfulSnapshot.FiveHour,
            Is.EqualTo(new QuotaWindow(300, 40, new DateTimeOffset(2026, 1, 2, 5, 0, 0, TimeSpan.Zero)))
        );
        Assert.That(record.LastSuccessfulSnapshot.Weekly, Is.EqualTo(new QuotaWindow(10080, 70, null)));
        Assert.That(record.LastSuccessfulSnapshot.ResetCredits!.AvailableCount, Is.EqualTo(2));
        Assert.That(record.LastSuccessfulSnapshot.FreePlanWindow, Is.Null);
        Assert.That(record.LastAttempt!.Status, Is.EqualTo(QuotaRefreshStatus.Error));
        Assert.That(record.LastAttempt.FailureCode, Is.EqualTo("timeout"));
        Assert.That(record.LastAttempt.FailureCount, Is.EqualTo(2));
        Assert.That(record.LastAttempt.RetryAtUtc, Is.EqualTo(new DateTimeOffset(2026, 1, 2, 3, 20, 0, TimeSpan.Zero)));
        Assert.That(record.LastAttempt.MissingWindows, Is.Empty);
    }

    private JsonSettingsRepository CreateSettingsRepository() {
        return new JsonSettingsRepository(
            new AtomicFileStore(DataDirectory), NullLogger<JsonSettingsStore<AppSettings>>.Instance
        );
    }

    private void WriteDataFile(string relativePath, string content) {
        string path = Path.Combine(DataRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private int ReadSchemaVersion(string relativePath) {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(DataRoot, relativePath)));
        return document.RootElement.GetProperty("schemaVersion").GetInt32();
    }
}
