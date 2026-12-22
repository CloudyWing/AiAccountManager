using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using CloudyWing.AiAccountManager.Desktop.Logging;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class RedactingFileLoggerProviderTests {
    private static readonly string[] Secrets = [
        "user@example.com",
        "Bearer test-token-value",
        "eyJhbGciOi.eyJzdWIi.c2ln",
        "sk-test-1234567890abcdef",
        "Cookie: session=test-cookie"
    ];

    private string root = "";

    private string LogPath => Path.Combine(root, "logs", "app.log");

    [SetUp]
    public void SetUp() {
        root = Path.Combine(Path.GetTempPath(), "redacting-logger-tests-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(root)) {
            Directory.Delete(root, recursive: true);
        } else if (File.Exists(root)) {
            File.Delete(root);
        }
    }

    [Test]
    public void Log_OrdinaryMessage_IsWrittenByCategoryLevel() {
        using (RedactingFileLoggerProvider provider = new(CreateDirectory())) {
            Write(provider.CreateLogger("CloudyWing.Sample"), LogLevel.Information, "own information", null);
            Write(provider.CreateLogger("Microsoft.Sample"), LogLevel.Information, "framework information", null);
            Write(provider.CreateLogger("Microsoft.Sample"), LogLevel.Warning, "framework warning", null);
        }

        string content = File.ReadAllText(LogPath);
        using (Assert.EnterMultipleScope()) {
            Assert.That(content, Does.Contain("own information"));
            Assert.That(content, Does.Contain("framework warning"));
            Assert.That(content, Does.Not.Contain("framework information"));
        }
    }

    [TestCase(@"{""cookie"":""session=test-cookie"",""id"":1}", @"{""cookie"":""[redacted]"",""id"":1}")]
    [TestCase(@"{ ""Set-Cookie"" : ""a=\""test-cookie\""; Path=/"" }", @"{ ""Set-Cookie"" : ""[redacted]"" }")]
    [TestCase(@"""Cookie"":""test-cookie", @"""Cookie"":""[redacted]")]
    public void Redact_JsonCookieValue_ReplacesOnlyTheValue(string message, string expected) {
        Assert.That(LogRedactor.Redact(message), Is.EqualTo(expected));
    }

    [Test]
    public void Log_SensitiveTextInMessageAndExceptions_IsNotWritten() {
        using (RedactingFileLoggerProvider provider = new(CreateDirectory())) {
            ILogger logger = provider.CreateLogger("CloudyWing.Sample");
            foreach (string secret in Secrets) {
                Exception exception = Catch(() => throw new InvalidOperationException(
                    "outer " + secret, new FormatException("inner " + secret)));
                exception.Data["value"] = secret;
                Write(logger, LogLevel.Error, "message " + secret, exception);
            }
        }

        string content = File.ReadAllText(LogPath);
        using (Assert.EnterMultipleScope()) {
            foreach (string secret in Secrets) {
                Assert.That(content, Does.Not.Contain(secret));
            }

            Assert.That(content, Does.Not.Contain("test-token-value"));
            Assert.That(content, Does.Not.Contain("test-cookie"));
            Assert.That(content, Does.Contain("[redacted]"));
            Assert.That(content, Does.Contain(typeof(InvalidOperationException).FullName));
            Assert.That(content, Does.Contain(typeof(FormatException).FullName));
            Assert.That(content, Does.Not.Contain(nameof(RedactingFileLoggerProviderTests) + ".cs"));
        }
    }

    [Test]
    public void Log_ExceedsSizeLimit_RotatesFile() {
        using (RedactingFileLoggerProvider provider = new(CreateDirectory(), maxFileBytes: 256)) {
            ILogger logger = provider.CreateLogger("CloudyWing.Sample");
            for (int index = 0; index < 10; index++) {
                Write(logger, LogLevel.Information, new string('x', 100), null);
            }
        }

        Assert.That(File.Exists(LogPath + ".1"), Is.True);
    }

    [Test]
    public void Log_FirstWrite_CreatesRestrictedDataDirectory() {
        using RedactingFileLoggerProvider provider = new(CreateDirectory());
        ILogger logger = provider.CreateLogger("CloudyWing.Sample");
        Assert.That(Directory.Exists(root), Is.False);

        Write(logger, LogLevel.Information, "first", null);

        DirectorySecurity security = new DirectoryInfo(root).GetAccessControl();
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
    public void Log_DataRootIsAFile_DoesNotThrowOrCreateLog() {
        File.WriteAllText(root, "occupied");
        using RedactingFileLoggerProvider provider = new(CreateDirectory());
        ILogger logger = provider.CreateLogger("CloudyWing.Sample");

        Assert.DoesNotThrow(() => Write(logger, LogLevel.Error, "ignored", null));

        Assert.That(File.ReadAllText(root), Is.EqualTo("occupied"));
    }

    private static void Write(ILogger logger, LogLevel level, string message, Exception? exception) {
        logger.Log(level, new EventId(1), message, exception, (state, _) => state);
    }

    private static Exception Catch(Action action) {
        try {
            action();
        } catch (Exception exception) {
            return exception;
        }

        throw new InvalidOperationException("The action did not throw.");
    }

    private UserDataDirectory CreateDirectory() {
        return new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = root, RestrictToCurrentUser = true }
        );
    }
}
