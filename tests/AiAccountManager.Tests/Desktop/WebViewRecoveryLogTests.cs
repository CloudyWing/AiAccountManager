using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class WebViewRecoveryLogTests {
    private string tempDirectory = "";

    [SetUp]
    public void SetUp() {
        tempDirectory = Path.Combine(Path.GetTempPath(), "webview-recovery-tests-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(tempDirectory)) {
            Directory.Delete(tempDirectory, recursive: true);
        } else if (File.Exists(tempDirectory)) {
            File.Delete(tempDirectory);
        }
    }

    [Test]
    public void Log_WritesUtcTimestampedLineUnderLogsFolder() {
        WebViewRecoveryLog log = new(tempDirectory, () => DateTimeOffset.Parse("2026-11-12T10:20:30.123+08:00"));

        log.Write("rebuild.started:debug-hotkey");
        log.Write("multi\r\nline");

        string[] lines = File.ReadAllLines(Path.Combine(tempDirectory, "logs", "webview-recovery.log"));
        Assert.That(lines, Is.EqualTo(new[] {
            "2026-11-12T02:20:30.123Z rebuild.started:debug-hotkey",
            "2026-11-12T02:20:30.123Z multi line"
        }));
    }

    [Test]
    public void Log_RotatesToSingleBackupWhenFileExceedsLimit() {
        string logsDirectory = Path.Combine(tempDirectory, "logs");
        Directory.CreateDirectory(logsDirectory);
        string path = Path.Combine(logsDirectory, "webview-recovery.log");
        File.WriteAllBytes(path, new byte[WebViewRecoveryLog.MaxFileBytes + 1]);
        File.WriteAllText(path + ".1", "stale");
        WebViewRecoveryLog log = new(tempDirectory);

        log.Write("trigger:power-resume");

        Assert.That(new FileInfo(path + ".1").Length, Is.EqualTo(WebViewRecoveryLog.MaxFileBytes + 1));
        Assert.That(File.ReadAllLines(path), Has.Length.EqualTo(1));
        Assert.That(Directory.GetFiles(logsDirectory), Has.Length.EqualTo(2));
    }

    [Test]
    public void Log_WriteFailureIsSwallowed() {
        Directory.CreateDirectory(tempDirectory);
        File.WriteAllText(Path.Combine(tempDirectory, "logs"), "not a directory");
        WebViewRecoveryLog log = new(tempDirectory);

        Assert.DoesNotThrow(() => log.Write("trigger:power-resume"));
    }

    [Test]
    public void Provider_HostEvent_WritesEventIdAndExceptionTypeWithoutMessage() {
        using WebViewRecoveryLoggerProvider provider = new(CreateDirectory(), () => DateTimeOffset.Parse("2026-11-12T10:20:30Z"));
        ILogger logger = provider.CreateLogger(WebViewRecoveryLoggerProvider.CategoryName);

        logger.Log(LogLevel.Warning, new EventId(4101), "user@example.com",
            new InvalidOperationException("secret text"), (state, _) => state);
        logger.Log(LogLevel.Debug, new EventId(4004), "ignored", null, (state, _) => state);
        provider.CreateLogger("Other.Category").Log(LogLevel.Error, new EventId(1), "ignored", null, (state, _) => state);

        string[] lines = File.ReadAllLines(Path.Combine(tempDirectory, "logs", "webview-recovery.log"));
        Assert.That(lines, Is.EqualTo(new[] {
            "2026-11-12T10:20:30.000Z webview-event:4101:System.InvalidOperationException:0x80131509"
        }));
    }

    [Test]
    public void Provider_FirstWrite_CreatesRestrictedDataDirectory() {
        using WebViewRecoveryLoggerProvider provider = new(CreateDirectory());
        Assert.That(Directory.Exists(tempDirectory), Is.False);

        provider.CreateLogger(WebViewRecoveryLoggerProvider.CategoryName)
            .Log(LogLevel.Information, new EventId(4001), "event", null, (state, _) => state);

        DirectorySecurity security = new DirectoryInfo(tempDirectory).GetAccessControl();
        AuthorizationRuleCollection rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
        using (Assert.EnterMultipleScope()) {
            Assert.That(security.AreAccessRulesProtected, Is.True);
            Assert.That(rules, Has.Count.GreaterThan(0));
            Assert.That(rules.Cast<FileSystemAccessRule>(), Has.All.Matches<FileSystemAccessRule>(rule =>
                rule!.AccessControlType == AccessControlType.Allow
                && rule.IdentityReference.Equals(WindowsIdentity.GetCurrent().User)));
        }
    }

    [Test]
    public void Provider_DataRootIsAFile_DoesNotThrowOrCreateLog() {
        File.WriteAllText(tempDirectory, "occupied");
        using WebViewRecoveryLoggerProvider provider = new(CreateDirectory());
        ILogger logger = provider.CreateLogger(WebViewRecoveryLoggerProvider.CategoryName);

        Assert.DoesNotThrow(() => logger.Log(
            LogLevel.Information, new EventId(4001), "event", null, (state, _) => state));

        Assert.That(File.ReadAllText(tempDirectory), Is.EqualTo("occupied"));
    }

    private UserDataDirectory CreateDirectory() {
        return new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = tempDirectory, RestrictToCurrentUser = true }
        );
    }
}
