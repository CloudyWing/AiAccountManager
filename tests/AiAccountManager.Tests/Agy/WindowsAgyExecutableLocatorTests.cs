using CloudyWing.AiAccountManager.Windows.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class WindowsAgyExecutableLocatorTests {
    private const string LocalAppData = @"C:\Users\Tester\AppData\Local";
    private const string FixedPath = @"C:\Users\Tester\AppData\Local\agy\bin\agy.exe";

    [Test]
    public void Locate_FixedPathExists_PreferredOverPath() {
        WindowsAgyExecutableLocator locator = Create(
            CreateEnvironment(@"C:\Tools"),
            FixedPath,
            @"C:\Tools\agy.exe"
        );

        Assert.That(locator.Locate(), Is.EqualTo(FixedPath));
    }

    [Test]
    public void Locate_FixedPathMissing_ReturnsFirstExistingPathEntry() {
        WindowsAgyExecutableLocator locator = Create(
            CreateEnvironment(@"C:\First;C:\Second;C:\Third"),
            @"C:\Second\agy.exe",
            @"C:\Third\agy.exe"
        );

        Assert.That(locator.Locate(), Is.EqualTo(@"C:\Second\agy.exe"));
    }

    [Test]
    public void Locate_PathContainsBlankRelativeAndQuotedEntries_SkipsUnusableAndTrimsQuotes() {
        WindowsAgyExecutableLocator locator = Create(
            CreateEnvironment(@";  ;relative\bin;.;""C:\Quoted Dir"""),
            @"C:\Quoted Dir\agy.exe",
            @"relative\bin\agy.exe",
            @"agy.exe"
        );

        Assert.That(locator.Locate(), Is.EqualTo(@"C:\Quoted Dir\agy.exe"));
    }

    [Test]
    public void Locate_NothingExists_ReturnsNull() {
        WindowsAgyExecutableLocator locator = Create(CreateEnvironment(@"C:\One;C:\Two"));

        Assert.That(locator.Locate(), Is.Null);
    }

    [Test]
    public void Locate_NoEnvironmentVariables_ReturnsNull() {
        WindowsAgyExecutableLocator locator = new(_ => null, _ => true);

        Assert.That(locator.Locate(), Is.Null);
    }

    [Test]
    public void Locate_ChecksFileSystemOnEveryCall() {
        HashSet<string> existing = [];
        WindowsAgyExecutableLocator locator = new(name => CreateEnvironment(@"C:\Tools")(name), existing.Contains);
        string? before = locator.Locate();

        existing.Add(@"C:\Tools\agy.exe");
        string? after = locator.Locate();

        using (Assert.EnterMultipleScope()) {
            Assert.That(before, Is.Null);
            Assert.That(after, Is.EqualTo(@"C:\Tools\agy.exe"));
        }
    }

    private static Func<string, string?> CreateEnvironment(string path) {
        return name => name switch {
            "LOCALAPPDATA" => LocalAppData,
            "PATH" => path,
            _ => null
        };
    }

    private static WindowsAgyExecutableLocator Create(Func<string, string?> environment, params string[] existingFiles) {
        HashSet<string> existing = new(existingFiles, StringComparer.OrdinalIgnoreCase);
        return new WindowsAgyExecutableLocator(environment, existing.Contains);
    }
}
