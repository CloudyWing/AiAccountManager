using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Windows.Claude;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.AiAccountManager.Windows.Security;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Security;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Claude;

[TestFixture]
public sealed class WindowsClaudeAccountRepositoryTests {
    private static readonly Guid ProfileId = new("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid AccountId = new("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid OrganizationId = new("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    [Test]
    public async Task SaveProfileAsync_F002_PersistsWalAndShmBeforeLeaseBufferCleanup() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        IClaudeDesktopInstallationLocator.Installation installation = workspace.Installation;
        SecurityIdentifier currentSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The test process has no Windows user SID.");
        ClaudeAccountProfile profile = new(
            ProfileId,
            "Fixture account",
            "fixture@example.test",
            AccountId.ToString("D"),
            OrganizationId.ToString("D"),
            installation.InstallationId,
            installation.DataRootFingerprint,
            currentSid.Value,
            new string('a', 64),
            1,
            ClaudeTestData.Now.AddDays(-1),
            ClaudeTestData.Now,
            ClaudeAccountProfile.VerificationStatus.Verified,
            CreateBinding(installation, currentSid.Value).Source.BindingId,
            1
        );
        const string fixtureToken = "fixture-token-not-valid-for-anthropic";
        ClaudeAccountProfile.DesktopSnapshot desktopSnapshot = new(
            $"{{\"accessToken\":\"{fixtureToken}\"}}",
            null,
            AccountId.ToString("D"),
            [1, 2, 3, 4],
            [5, 6],
            "Network/Cookies",
            currentSid.Value,
            installation.InstallationId,
            installation.DataRootFingerprint,
            new string('a', 64),
            ClaudeTestData.Now,
            [7, 8, 9],
            [10, 11],
            1,
            1,
            CreateBinding(installation, currentSid.Value)
        );

        IClaudeAccountRepository.Snapshot catalog = await repository.LoadProfilesAsync(CancellationToken.None);
        IClaudeAccountRepository.SaveResult save = await repository.SaveProfileAsync(
            profile,
            desktopSnapshot,
            catalog.Sha256,
            CancellationToken.None
        );
        CryptographicOperations.ZeroMemory(desktopSnapshot.Cookies);
        CryptographicOperations.ZeroMemory(desktopSnapshot.CookieJournal!);
        CryptographicOperations.ZeroMemory(desktopSnapshot.CookieWriteAheadLog!);
        CryptographicOperations.ZeroMemory(desktopSnapshot.CookieSharedMemory!);
        ClaudeAccountProfile.DesktopSnapshot? restored = await repository.LoadDesktopSnapshotAsync(
            ProfileId,
            CancellationToken.None
        );

        Assert.That(save.Saved, Is.True);
        Assert.That(save.Conflict, Is.False);
        Assert.That(save.Snapshot!.Profiles, Has.Count.EqualTo(1));
        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.TokenCacheJson, Is.EqualTo(desktopSnapshot.TokenCacheJson));
        Assert.That(restored.Cookies, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
        Assert.That(restored.CookieJournal, Is.EqualTo(new byte[] { 5, 6 }));
        Assert.That(restored.CookieWriteAheadLog, Is.EqualTo(new byte[] { 7, 8, 9 }));
        Assert.That(restored.CookieSharedMemory, Is.EqualTo(new byte[] { 10, 11 }));
        Assert.That(restored.CookieSidecarSnapshotVersion, Is.EqualTo(1));
        Assert.That(restored.DataRootFingerprint, Is.EqualTo(installation.DataRootFingerprint));

        string encryptedSnapshotPath = Path.Combine(
            appDataPath,
            "claude-profiles",
            "snapshots",
            ProfileId.ToString("N") + "-1.json"
        );
        string persistedSnapshot = await File.ReadAllTextAsync(encryptedSnapshotPath);
        Assert.That(persistedSnapshot, Does.Not.Contain(fixtureToken));
        Assert.That(desktopSnapshot.ToString(), Does.Not.Contain(fixtureToken));
        CryptographicOperations.ZeroMemory(restored.Cookies);
        CryptographicOperations.ZeroMemory(restored.CookieJournal!);
        CryptographicOperations.ZeroMemory(restored.CookieWriteAheadLog!);
        CryptographicOperations.ZeroMemory(restored.CookieSharedMemory!);
    }

    [Test]
    public async Task LoadDesktopSnapshotAsync_F002_MapsLegacyMissingSidecarFieldsToVersionZero() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        IClaudeDesktopInstallationLocator.Installation installation = workspace.Installation;
        SecurityIdentifier currentSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The test process has no Windows user SID.");
        // 舊版 profile 沒有來源 binding，快照為 schema 1 文件且不含 sidecar 欄位。
        ClaudeAccountProfile profile = CreateProfile(installation, currentSid.Value, revision: 1) with {
            BindingId = null,
            ProvenanceSchemaVersion = 0
        };
        WriteCatalog(appDataPath, profile);
        DpapiSecretProtector protector = WindowsServiceCollectionExtensions.CreateSecretProtector();
        string snapshotPath = Path.Combine(
            appDataPath,
            "claude-profiles",
            "snapshots",
            ProfileId.ToString("N") + "-1.json"
        );
        Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
        await File.WriteAllTextAsync(snapshotPath, JsonSerializer.Serialize(new {
            schemaVersion = 1,
            profileId = ProfileId,
            profileRevision = 1,
            protectedTokenCacheBase64 = Convert.ToBase64String(
                protector.Protect(System.Text.Encoding.UTF8.GetBytes("{\"accessToken\":\"fixture-token\"}"))
            ),
            protectedTokenCacheV2Base64 = (string?)null,
            lastKnownAccountUuid = AccountId.ToString("D"),
            cookiesBase64 = Convert.ToBase64String([1, 2, 3, 4]),
            cookieJournalBase64 = Convert.ToBase64String([5, 6]),
            cookieRelativePath = "Network/Cookies",
            windowsUserSid = currentSid.Value,
            installationId = installation.InstallationId,
            dataRootFingerprint = installation.DataRootFingerprint,
            localStateEncryptedKeySha256 = new string('a', 64),
            capturedAtUtc = ClaudeTestData.Now
        }));

        ClaudeAccountProfile.DesktopSnapshot? restored = await repository.LoadDesktopSnapshotAsync(
            ProfileId,
            CancellationToken.None
        );

        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.CookieSidecarSnapshotVersion, Is.Zero);
        Assert.That(restored.CookieWriteAheadLog, Is.Null);
        Assert.That(restored.CookieSharedMemory, Is.Null);
        CryptographicOperations.ZeroMemory(restored.Cookies);
        CryptographicOperations.ZeroMemory(restored.CookieJournal!);
    }

    [Test]
    public async Task SaveProfileAsync_F002_RejectsLegacySnapshotWithoutSidecarExistenceEvidence() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        IClaudeDesktopInstallationLocator.Installation installation = workspace.Installation;
        SecurityIdentifier currentSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The test process has no Windows user SID.");
        ClaudeAccountProfile profile = CreateProfile(installation, currentSid.Value, revision: 1);
        ClaudeAccountProfile.DesktopSnapshot legacySnapshot = CreateSnapshot(installation, currentSid.Value, version: 0);
        IClaudeAccountRepository.Snapshot catalog = await repository.LoadProfilesAsync(CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentException>(async () => {
            await repository.SaveProfileAsync(profile, legacySnapshot, catalog.Sha256, CancellationToken.None);
        });
    }

    [Test]
    public async Task SaveProfileAsync_F002_PreservesExplicitlyAbsentSidecarsInVersionOneSnapshot() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        SecurityIdentifier currentSid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("The test process has no Windows user SID.");
        ClaudeAccountProfile profile = CreateProfile(workspace.Installation, currentSid.Value, revision: 1);
        ClaudeAccountProfile.DesktopSnapshot snapshot = CreateSnapshot(
            workspace.Installation,
            currentSid.Value,
            version: 1
        ) with {
            CookieJournal = null,
            CookieWriteAheadLog = null,
            CookieSharedMemory = null
        };
        IClaudeAccountRepository.Snapshot catalog = await repository.LoadProfilesAsync(CancellationToken.None);

        IClaudeAccountRepository.SaveResult saved = await repository.SaveProfileAsync(
            profile,
            snapshot,
            catalog.Sha256,
            CancellationToken.None
        );
        ClaudeAccountProfile.DesktopSnapshot? restored = await repository.LoadDesktopSnapshotAsync(
            profile.ProfileId,
            CancellationToken.None
        );

        Assert.That(saved.Saved, Is.True);
        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.CookieSidecarSnapshotVersion, Is.EqualTo(1));
        Assert.That(restored.CookieJournal, Is.Null);
        Assert.That(restored.CookieWriteAheadLog, Is.Null);
        Assert.That(restored.CookieSharedMemory, Is.Null);
        CryptographicOperations.ZeroMemory(snapshot.Cookies);
        CryptographicOperations.ZeroMemory(restored.Cookies);
    }

    [Test]
    public async Task LoadSwitchTransactionAsync_MapsUnknownStagesToRecoverableRollbackState() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        string journalPath = Path.Combine(appDataPath, "claude-profiles", "switch-transaction.json");
        Directory.CreateDirectory(Path.GetDirectoryName(journalPath)!);

        await File.WriteAllTextAsync(journalPath, CreateJournalJson("futureStage", "futureRecoveryStage"));
        ClaudeSwitchTransaction? transaction = await repository.LoadSwitchTransactionAsync(CancellationToken.None);

        Assert.That(transaction, Is.Not.Null);
        Assert.That(transaction!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(transaction.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.TargetVerified));
        Assert.That(transaction.FailureCode, Is.EqualTo("unknown-journal-stage"));

        // 舊版 journal 沒有來源 binding；未完成的 journal 不可被重新綁定或取代。
        Assert.That(transaction.ProvenanceSchemaVersion, Is.Zero);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await repository.SaveSwitchTransactionAsync(transaction with {
            InstallationId = workspace.Installation.InstallationId,
            ProvenanceSchemaVersion = 1,
            RootBinding = workspace.Installation.Binding
        }, CancellationToken.None));

        await File.WriteAllTextAsync(journalPath, CreateJournalJson("recoveryRequired", "futureRecoveryStage"));
        ClaudeSwitchTransaction? invalidRecoveryStage = await repository.LoadSwitchTransactionAsync(CancellationToken.None);
        Assert.That(invalidRecoveryStage!.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        Assert.That(invalidRecoveryStage.RecoveryFromStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.TargetVerified));
    }

    [Test]
    public async Task SaveSwitchTransactionAsync_T303_RoundTripsHistoryPreparationStartedStage() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeSwitchTransaction transaction = new ClaudeSwitchTransaction(
            Guid.NewGuid(),
            ProfileId,
            AccountId,
            2,
            1,
            workspace.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.HistoryPreparationStarted,
            ClaudeTestData.Now.AddMinutes(-1),
            ClaudeTestData.Now,
            null
        ) with {
            ProvenanceSchemaVersion = 1,
            RootBinding = workspace.Installation.Binding
        };

        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);
        ClaudeSwitchTransaction? restored = await repository.LoadSwitchTransactionAsync(CancellationToken.None);

        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.TransactionId, Is.EqualTo(transaction.TransactionId));
        Assert.That(restored.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.HistoryPreparationStarted));
    }

    [Test]
    public async Task SaveSwitchTransactionAsync_SwitchFailureCode_RoundTripsAndRejectsOverlongValue() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeSwitchTransaction transaction = new(
            Guid.NewGuid(), ProfileId, AccountId, 2, 1, workspace.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired, ClaudeTestData.Now.AddMinutes(-1), ClaudeTestData.Now,
            "rollback:IOException", ClaudeSwitchTransaction.Stage.TargetLaunched,
            ProvenanceSchemaVersion: 1, RootBinding: workspace.Installation.Binding,
            SwitchFailureCode: "target_identity_unverified"
        );

        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);
        ClaudeSwitchTransaction? restored = await repository.LoadSwitchTransactionAsync(CancellationToken.None);

        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.SwitchFailureCode, Is.EqualTo("target_identity_unverified"));
        Assert.That(restored.FailureCode, Is.EqualTo("rollback:IOException"));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SaveSwitchTransactionAsync(
            transaction with { SwitchFailureCode = new string('x', 121) }, CancellationToken.None));
    }

    [Test]
    public async Task SaveSwitchTransactionAsync_NullSwitchFailureCode_RemainsReadableByPublishedStrictReader() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeSwitchTransaction transaction = new(
            Guid.NewGuid(), ProfileId, AccountId, 2, 1, workspace.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired, ClaudeTestData.Now.AddMinutes(-1), ClaudeTestData.Now,
            "rollback:IOException", ClaudeSwitchTransaction.Stage.TargetLaunched,
            ProvenanceSchemaVersion: 1, RootBinding: workspace.Installation.Binding
        );

        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);

        byte[] plaintext = ReadJournalPayload(appDataPath);
        try {
            using JsonDocument payload = JsonDocument.Parse(plaintext);
            JsonSerializerOptions publishedOptions = new(JsonSerializerDefaults.Web) {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            };
            publishedOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            PublishedV040Transaction? published = JsonSerializer.Deserialize<PublishedV040Transaction>(plaintext, publishedOptions);

            Assert.That(payload.RootElement.TryGetProperty("switchFailureCode", out _), Is.False);
            Assert.That(payload.RootElement.TryGetProperty("restoreVerified", out _), Is.False);
            Assert.That(published, Is.Not.Null);
            Assert.That(published!.FailureCode, Is.EqualTo("rollback:IOException"));
            Assert.That(published.CurrentStage, Is.EqualTo(ClaudeSwitchTransaction.Stage.RecoveryRequired));
        } finally {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    [Test]
    public async Task SaveSwitchTransactionAsync_RestoreVerified_RoundTripsAndIsOmittedWhenFalse() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeSwitchTransaction transaction = new(
            Guid.NewGuid(), ProfileId, AccountId, 2, 1, workspace.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired, ClaudeTestData.Now.AddMinutes(-1), ClaudeTestData.Now,
            "rollback:IOException", ClaudeSwitchTransaction.Stage.TargetLaunched,
            ProvenanceSchemaVersion: 1, RootBinding: workspace.Installation.Binding, RestoreVerified: true
        );

        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);
        ClaudeSwitchTransaction? restored = await repository.LoadSwitchTransactionAsync(CancellationToken.None);

        Assert.That(restored, Is.Not.Null);
        Assert.That(restored!.RestoreVerified, Is.True);
    }

    [Test]
    public async Task SaveSwitchTransactionAsync_AuthRestoreCookiesOnly_RoundTripsAndIsOmittedWhenFalse() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeSwitchTransaction transaction = new(
            Guid.NewGuid(), ProfileId, AccountId, 2, 1, workspace.Installation.InstallationId,
            ClaudeSwitchTransaction.Stage.RecoveryRequired, ClaudeTestData.Now.AddMinutes(-1), ClaudeTestData.Now,
            "rollback:IOException", ClaudeSwitchTransaction.Stage.TargetLaunched,
            ProvenanceSchemaVersion: 1, RootBinding: workspace.Installation.Binding, AuthRestoreCookiesOnly: true
        );

        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);
        ClaudeSwitchTransaction? restored = await repository.LoadSwitchTransactionAsync(CancellationToken.None);
        byte[] recordedPayload = ReadJournalPayload(appDataPath);
        await repository.SaveSwitchTransactionAsync(transaction with { AuthRestoreCookiesOnly = false }, CancellationToken.None);
        byte[] defaultPayload = ReadJournalPayload(appDataPath);

        using (Assert.EnterMultipleScope()) {
            Assert.That(restored!.AuthRestoreCookiesOnly, Is.True);
            Assert.That(System.Text.Encoding.UTF8.GetString(recordedPayload), Does.Contain("authRestoreCookiesOnly"));
            Assert.That(System.Text.Encoding.UTF8.GetString(defaultPayload), Does.Not.Contain("authRestoreCookiesOnly"));
        }
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_RoundTripsProtectedSession() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession session = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.AwaitingSignIn,
            ProfileId,
            3,
            "Work"
        );

        await repository.SaveAddAccountSessionAsync(session, CancellationToken.None);
        ClaudeAddAccountSession? restored = await repository.LoadAddAccountSessionAsync(CancellationToken.None);

        Assert.That(restored, Is.Not.Null);
        using (Assert.EnterMultipleScope()) {
            Assert.That(restored!.SessionId, Is.EqualTo(session.SessionId));
            Assert.That(restored.ClearTransactionId, Is.EqualTo(session.ClearTransactionId));
            Assert.That(restored.InstallationId, Is.EqualTo(session.InstallationId));
            Assert.That(restored.DataRootFingerprint, Is.EqualTo(session.DataRootFingerprint));
            Assert.That(restored.OriginalProfileId, Is.EqualTo(ProfileId));
            Assert.That(restored.OriginalProfileRevision, Is.EqualTo(3));
            Assert.That(restored.Alias, Is.EqualTo("Work"));
            Assert.That(restored.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.AwaitingSignIn));
            Assert.That(restored.IsTerminal, Is.False);
            Assert.That(restored.HasOriginalSnapshot, Is.True);
            Assert.That(restored.RootBinding.Source.DataRoot, Is.EqualTo(session.RootBinding.Source.DataRoot));
            Assert.That(restored.CreateInstallation().Binding, Is.Not.Null);
        }

        string journalText = await File.ReadAllTextAsync(
            Path.Combine(appDataPath, "claude-profiles", "add-account-session.json")
        );
        Assert.That(journalText, Does.Not.Contain(session.RootBinding.Source.DataRoot.Replace("\\", "\\\\")));
        Assert.That(journalText, Does.Not.Contain("\"alias\""));
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_RejectsReplacingPendingSessionWithDifferentId() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession pending = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.AwaitingSignIn,
            null,
            null,
            null
        );
        await repository.SaveAddAccountSessionAsync(pending, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await repository.SaveAddAccountSessionAsync(
            pending with { SessionId = Guid.NewGuid() },
            CancellationToken.None
        ));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await repository.SaveAddAccountSessionAsync(
            pending with { ClearTransactionId = Guid.NewGuid() },
            CancellationToken.None
        ));
        ClaudeAddAccountSession? current = await repository.LoadAddAccountSessionAsync(CancellationToken.None);
        Assert.That(current!.SessionId, Is.EqualTo(pending.SessionId));
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_AllowsNewSessionAfterTerminal() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession cancelled = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Cancelled,
            null,
            null,
            null
        );
        await repository.SaveAddAccountSessionAsync(cancelled, CancellationToken.None);
        ClaudeAddAccountSession next = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Prepared,
            null,
            null,
            null
        );

        await repository.SaveAddAccountSessionAsync(next, CancellationToken.None);

        ClaudeAddAccountSession? current = await repository.LoadAddAccountSessionAsync(CancellationToken.None);
        Assert.That(current!.SessionId, Is.EqualTo(next.SessionId));
        Assert.That(current.CurrentStage, Is.EqualTo(ClaudeAddAccountSession.Stage.Prepared));
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_AllowsRewritingTerminalSessionFailureCode() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession completed = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Completed,
            null,
            null,
            null
        ) with { FailureCode = "clear_cleanup_pending" };
        await repository.SaveAddAccountSessionAsync(completed, CancellationToken.None);

        await repository.SaveAddAccountSessionAsync(completed with { FailureCode = null }, CancellationToken.None);

        ClaudeAddAccountSession? current = await repository.LoadAddAccountSessionAsync(CancellationToken.None);
        Assert.That(current!.SessionId, Is.EqualTo(completed.SessionId));
        Assert.That(current.FailureCode, Is.Null);
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_RejectsInconsistentOriginalProfile() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession session = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Prepared,
            null,
            null,
            null
        );

        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.SaveAddAccountSessionAsync(
            session with { OriginalProfileId = ProfileId },
            CancellationToken.None
        ));
        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.SaveAddAccountSessionAsync(
            session with { Alias = new string('x', 81) },
            CancellationToken.None
        ));
        Assert.That(await repository.LoadAddAccountSessionAsync(CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_PendingCleanups_RoundTripsAndRecreatesInstallation() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession session = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Cancelled,
            null,
            null,
            null
        ) with {
            FailureCode = "clear_cleanup_pending",
            PendingCleanups = CreatePendingCleanups(workspace.Installation, 2)
        };

        await repository.SaveAddAccountSessionAsync(session, CancellationToken.None);
        ClaudeAddAccountSession? restored = await repository.LoadAddAccountSessionAsync(CancellationToken.None);

        Assert.That(restored, Is.Not.Null);
        using (Assert.EnterMultipleScope()) {
            Assert.That(restored!.PendingCleanups, Has.Count.EqualTo(2));
            Assert.That(
                restored.PendingCleanups!.Select(cleanup => cleanup.TransactionId),
                Is.EqualTo(session.PendingCleanups!.Select(cleanup => cleanup.TransactionId))
            );
            Assert.That(restored.PendingCleanups![0].DataRootFingerprint, Is.EqualTo(workspace.Installation.DataRootFingerprint));
            Assert.That(restored.PendingCleanups![0].CreateInstallation().Binding, Is.Not.Null);
            Assert.That(restored.CollectPendingCleanups().Select(cleanup => cleanup.TransactionId), Is.EqualTo(
                new[] { session.ClearTransactionId }.Concat(session.PendingCleanups.Select(cleanup => cleanup.TransactionId))
            ));
        }
    }

    [Test]
    public async Task LoadAddAccountSessionAsync_JournalWithoutPendingCleanupsField_ReadsAsEmptyList() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession session = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Cancelled,
            null,
            null,
            null
        );
        await repository.SaveAddAccountSessionAsync(session, CancellationToken.None);
        bool hadField = RewriteAddAccountJournalPayload(appDataPath, payload => payload.Remove("pendingCleanups"));

        ClaudeAddAccountSession? restored = await repository.LoadAddAccountSessionAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(hadField, Is.True);
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored!.SessionId, Is.EqualTo(session.SessionId));
            Assert.That(restored.PendingCleanups, Is.Null);
            Assert.That(restored.CollectPendingCleanups(), Is.Empty);
        }
    }

    [Test]
    public async Task SaveAddAccountSessionAsync_InvalidPendingCleanups_IsRejected() {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAddAccountSession session = CreateAddAccountSession(
            workspace.Installation,
            ClaudeAddAccountSession.Stage.Cancelled,
            null,
            null,
            null
        );
        ClaudeAddAccountSession.PendingClearCleanup valid = CreatePendingCleanups(workspace.Installation, 1)[0];
        ClaudeDesktopRootBinding invalidBinding = valid.RootBinding with { LocalStateEncryptedKeySha256 = "not-a-digest" };
        IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup>[] invalidLists = [
            [valid with { TransactionId = Guid.Empty }],
            [valid with { TransactionId = session.ClearTransactionId }],
            [valid, valid],
            [valid with { DataRootFingerprint = " " }],
            [valid with { RootBinding = invalidBinding }],
            CreatePendingCleanups(workspace.Installation, ClaudeAddAccountSession.MaximumPendingCleanups + 1)
        ];

        foreach (IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup> invalid in invalidLists) {
            await Assert.ThrowsAsync<ArgumentException>(async () => await repository.SaveAddAccountSessionAsync(
                session with { PendingCleanups = invalid },
                CancellationToken.None
            ));
        }

        await repository.SaveAddAccountSessionAsync(
            session with { PendingCleanups = CreatePendingCleanups(workspace.Installation, ClaudeAddAccountSession.MaximumPendingCleanups) },
            CancellationToken.None
        );
        ClaudeAddAccountSession? current = await repository.LoadAddAccountSessionAsync(CancellationToken.None);
        Assert.That(current!.PendingCleanups, Has.Count.EqualTo(ClaudeAddAccountSession.MaximumPendingCleanups));
    }

    private static List<ClaudeAddAccountSession.PendingClearCleanup> CreatePendingCleanups(
        IClaudeDesktopInstallationLocator.Installation installation,
        int count
    ) {
        ClaudeDesktopRootBinding binding = installation.Binding
            ?? throw new InvalidOperationException("The fixture installation has no binding.");
        return Enumerable.Range(0, count)
            .Select(_ => new ClaudeAddAccountSession.PendingClearCleanup(
                Guid.NewGuid(),
                installation.DataRootFingerprint,
                binding
            ))
            .ToList();
    }

    private static bool RewriteAddAccountJournalPayload(string appDataPath, Func<JsonObject, bool> edit) {
        string journalPath = Path.Combine(appDataPath, "claude-profiles", "add-account-session.json");
        JsonObject envelope = JsonNode.Parse(File.ReadAllBytes(journalPath))!.AsObject();
        DpapiSecretProtector protector = WindowsServiceCollectionExtensions.CreateSecretProtector();
        byte[] protectedPayload = Convert.FromBase64String(envelope["protectedPayloadBase64"]!.GetValue<string>());
        byte[] plaintext = protector.Unprotect(protectedPayload);
        try {
            JsonObject payload = JsonNode.Parse(plaintext)!.AsObject();
            bool edited = edit(payload);
            byte[] rewritten = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(payload));
            envelope["protectedPayloadBase64"] = Convert.ToBase64String(rewritten);
            File.WriteAllText(journalPath, envelope.ToJsonString());
            return edited;
        } finally {
            CryptographicOperations.ZeroMemory(protectedPayload);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static ClaudeAddAccountSession CreateAddAccountSession(
        IClaudeDesktopInstallationLocator.Installation installation,
        ClaudeAddAccountSession.Stage stage,
        Guid? originalProfileId,
        long? originalProfileRevision,
        string? alias
    ) {
        return new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            installation.InstallationId,
            installation.DataRootFingerprint,
            installation.Binding ?? throw new InvalidOperationException("The fixture installation has no binding."),
            originalProfileId,
            originalProfileRevision,
            alias,
            stage,
            null,
            ClaudeTestData.Now.AddMinutes(-1),
            ClaudeTestData.Now,
            null
        );
    }

    private static byte[] ReadJournalPayload(string appDataPath) {
        string journalPath = Path.Combine(appDataPath, "claude-profiles", "switch-transaction.json");
        using JsonDocument envelope = JsonDocument.Parse(File.ReadAllBytes(journalPath));
        byte[] protectedPayload = Convert.FromBase64String(envelope.RootElement.GetProperty("protectedPayloadBase64").GetString()!);
        try {
            return WindowsServiceCollectionExtensions.CreateSecretProtector().Unprotect(protectedPayload);
        } finally {
            CryptographicOperations.ZeroMemory(protectedPayload);
        }
    }

    // 已發佈 v0.4.0 的 ClaudeSwitchTransaction 欄位集合，不含 SwitchFailureCode。
    private sealed record PublishedV040Transaction(
        Guid TransactionId,
        Guid SourceProfileId,
        Guid TargetProfileId,
        long SourceProfileRevision,
        long TargetProfileRevision,
        string InstallationId,
        ClaudeSwitchTransaction.Stage CurrentStage,
        DateTimeOffset StartedAtUtc,
        DateTimeOffset UpdatedAtUtc,
        string? FailureCode,
        ClaudeSwitchTransaction.Stage? RecoveryFromStage = null,
        int ProvenanceSchemaVersion = 0,
        ClaudeDesktopRootBinding? RootBinding = null
    );

    [TestCase(ClaudeSwitchTransaction.Stage.DesktopClosed, 1, true)]
    [TestCase(ClaudeSwitchTransaction.Stage.DesktopClosed, 2, false)]
    [TestCase(ClaudeSwitchTransaction.Stage.Prepared, 1, false)]
    public async Task SaveSwitchTransactionAsync_SourceCaptureRevision_RestrictsChanges(
        ClaudeSwitchTransaction.Stage initialStage, int increment, bool allowed
    ) {
        using WindowsClaudeTestWorkspace workspace = new();
        UserDataDirectory directory = WindowsServiceCollectionExtensions.CreateDataDirectory(Path.Combine(workspace.RootPath, "application-data"));
        WindowsClaudeAccountRepository repository = new(directory, new AtomicFileStore(directory));
        ClaudeSwitchTransaction transaction = new(
            Guid.NewGuid(), ProfileId, AccountId, 2, 1, workspace.Installation.InstallationId,
            initialStage, ClaudeTestData.Now.AddMinutes(-1), ClaudeTestData.Now, null,
            ProvenanceSchemaVersion: 1, RootBinding: workspace.Installation.Binding
        );
        await repository.SaveSwitchTransactionAsync(transaction, CancellationToken.None);
        ClaudeSwitchTransaction updated = transaction with {
            CurrentStage = ClaudeSwitchTransaction.Stage.SourceCaptured,
            SourceProfileRevision = 2 + increment
        };

        if (allowed) {
            await repository.SaveSwitchTransactionAsync(updated, CancellationToken.None);
            ClaudeSwitchTransaction? saved = await repository.LoadSwitchTransactionAsync(CancellationToken.None);
            Assert.That(saved!.SourceProfileRevision, Is.EqualTo(3));
        } else {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await repository.SaveSwitchTransactionAsync(updated, CancellationToken.None));
        }
    }

    private static string CreateJournalJson(string currentStage, string recoveryFromStage) {
        return JsonSerializer.Serialize(new {
            schemaVersion = 1,
            transaction = new {
                transactionId = "dddddddd-dddd-4ddd-8ddd-dddddddddddd",
                sourceProfileId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
                targetProfileId = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb",
                sourceProfileRevision = 1,
                targetProfileRevision = 1,
                installationId = "fixture-installation",
                currentStage,
                startedAtUtc = "2026-10-26T12:00:00Z",
                updatedAtUtc = "2026-10-26T12:00:00Z",
                failureCode = (string?)null,
                recoveryFromStage
            }
        });
    }

    [Test]
    public async Task SaveCatalogMetadataAsync_ReordersRenamesAndDeletesOnlyRemovedSnapshots() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAccountProfile first = CreateCatalogProfile(Guid.NewGuid(), "first@example.test");
        ClaudeAccountProfile second = CreateCatalogProfile(Guid.NewGuid(), "second@example.test");
        ClaudeAccountProfile removed = CreateCatalogProfile(Guid.NewGuid(), "removed@example.test");
        WriteCatalog(appDataPath, first, second, removed);
        string removedSnapshotPath = WriteSnapshotPlaceholder(appDataPath, removed.ProfileId);
        string keptSnapshotPath = WriteSnapshotPlaceholder(appDataPath, first.ProfileId);
        IClaudeAccountRepository.Snapshot catalog = await repository.LoadProfilesAsync(CancellationToken.None);

        IClaudeAccountRepository.SaveResult result = await repository.SaveCatalogMetadataAsync(
            [second, first with { Alias = "Renamed" }],
            catalog.Sha256,
            CancellationToken.None
        );
        IClaudeAccountRepository.Snapshot reloaded = await repository.LoadProfilesAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Saved, Is.True);
            Assert.That(reloaded.Profiles.Select(profile => profile.ProfileId), Is.EqualTo(new[] { second.ProfileId, first.ProfileId }));
            Assert.That(reloaded.Profiles[1].Alias, Is.EqualTo("Renamed"));
            Assert.That(reloaded.Profiles[1].ProfileRevision, Is.EqualTo(first.ProfileRevision));
            Assert.That(File.Exists(removedSnapshotPath), Is.False);
            Assert.That(File.Exists(keptSnapshotPath), Is.True);
        });
    }

    [Test]
    public async Task SaveCatalogMetadataAsync_RejectsChangesBeyondAlias() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAccountProfile profile = CreateCatalogProfile(Guid.NewGuid(), "first@example.test");
        WriteCatalog(appDataPath, profile);
        IClaudeAccountRepository.Snapshot catalog = await repository.LoadProfilesAsync(CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.SaveCatalogMetadataAsync(
            [profile with { ProfileRevision = 2 }],
            catalog.Sha256,
            CancellationToken.None
        ));
        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.SaveCatalogMetadataAsync(
            [CreateCatalogProfile(Guid.NewGuid(), "unknown@example.test")],
            catalog.Sha256,
            CancellationToken.None
        ));
    }

    [Test]
    public async Task SaveCatalogMetadataAsync_StaleHashReturnsConflictWithoutWriting() {
        using WindowsClaudeTestWorkspace workspace = new();
        string appDataPath = Path.Combine(workspace.RootPath, "application-data");
        UserDataDirectory dataDirectory = WindowsServiceCollectionExtensions.CreateDataDirectory(appDataPath);
        WindowsClaudeAccountRepository repository = new(dataDirectory, new AtomicFileStore(dataDirectory));
        ClaudeAccountProfile profile = CreateCatalogProfile(Guid.NewGuid(), "first@example.test");
        WriteCatalog(appDataPath, profile);

        IClaudeAccountRepository.SaveResult result = await repository.SaveCatalogMetadataAsync(
            [profile with { Alias = "Renamed" }],
            new string('f', 64),
            CancellationToken.None
        );
        IClaudeAccountRepository.Snapshot reloaded = await repository.LoadProfilesAsync(CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(result.Saved, Is.False);
            Assert.That(result.Conflict, Is.True);
            Assert.That(reloaded.Profiles.Single().Alias, Is.EqualTo(profile.Alias));
        });
    }

    private static ClaudeAccountProfile CreateCatalogProfile(Guid profileId, string maskedEmail) {
        return new(
            profileId,
            "Fixture account",
            maskedEmail,
            Guid.NewGuid().ToString("D"),
            OrganizationId.ToString("D"),
            "fixture-installation",
            new string('b', 64),
            "S-1-5-21-100-200-300-1001",
            new string('a', 64),
            1,
            ClaudeTestData.Now.AddDays(-1),
            ClaudeTestData.Now,
            ClaudeAccountProfile.VerificationStatus.Verified,
            Guid.NewGuid(),
            1
        );
    }

    private static void WriteCatalog(string appDataPath, params ClaudeAccountProfile[] profiles) {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        string catalogPath = Path.Combine(appDataPath, "claude-profiles", "catalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
        File.WriteAllBytes(
            catalogPath,
            JsonSerializer.SerializeToUtf8Bytes(new { SchemaVersion = 1, Profiles = profiles }, options)
        );
    }

    private static string WriteSnapshotPlaceholder(string appDataPath, Guid profileId) {
        string snapshotPath = Path.Combine(appDataPath, "claude-profiles", "snapshots", profileId.ToString("N") + "-1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
        File.WriteAllText(snapshotPath, "{}");
        return snapshotPath;
    }

    private static ClaudeAccountProfile CreateProfile(
        IClaudeDesktopInstallationLocator.Installation installation,
        string sid,
        long revision
    ) {
        return new(
            ProfileId,
            "Fixture account",
            "fixture@example.test",
            AccountId.ToString("D"),
            OrganizationId.ToString("D"),
            installation.InstallationId,
            installation.DataRootFingerprint,
            sid,
            new string('a', 64),
            revision,
            ClaudeTestData.Now.AddDays(-1),
            ClaudeTestData.Now,
            ClaudeAccountProfile.VerificationStatus.Verified,
            CreateBinding(installation, sid).Source.BindingId,
            1
        );
    }

    private static ClaudeDesktopRootBinding CreateBinding(
        IClaudeDesktopInstallationLocator.Installation installation,
        string sid
    ) {
        ClaudeDesktopRootBinding binding = installation.Binding
            ?? throw new InvalidOperationException("The fixture installation has no binding.");
        return binding with {
            Source = binding.Source with { WindowsUserSid = sid, InstallationId = installation.InstallationId },
            LocalStateEncryptedKeySha256 = new string('a', 64)
        };
    }

    private static ClaudeAccountProfile.DesktopSnapshot CreateSnapshot(
        IClaudeDesktopInstallationLocator.Installation installation,
        string sid,
        int version
    ) {
        return CreateLegacySnapshot(installation, sid, version) with {
            ProvenanceSchemaVersion = 1,
            RootBinding = CreateBinding(installation, sid)
        };
    }

    private static ClaudeAccountProfile.DesktopSnapshot CreateLegacySnapshot(
        IClaudeDesktopInstallationLocator.Installation installation,
        string sid,
        int version
    ) {
        return new(
            "{\"accessToken\":\"fixture-token\"}",
            null,
            AccountId.ToString("D"),
            [1, 2, 3, 4],
            [5, 6],
            "Network/Cookies",
            sid,
            installation.InstallationId,
            installation.DataRootFingerprint,
            new string('a', 64),
            ClaudeTestData.Now,
            version == 1 ? [7, 8] : null,
            version == 1 ? [9] : null,
            version
        );
    }
}
