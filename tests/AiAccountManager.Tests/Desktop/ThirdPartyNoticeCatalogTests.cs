using System.Text.Json;
using System.Xml.Linq;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Windows.Codex;
using CloudyWing.DesktopKit.MudBlazor;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class ThirdPartyNoticeCatalogTests {
    private const string RuntimePackPrefix = "runtimepack.";

    private static readonly string[] TransitivePackages = [
        "CloudyWing.DesktopKit.Core",
        "CloudyWing.DesktopKit.Hosting",
        "CloudyWing.DesktopKit.MudBlazor",
        "CloudyWing.DesktopKit.Security",
        "CloudyWing.DesktopKit.Updates",
        "CloudyWing.DesktopKit.Wpf",
        "Velopack"
    ];

    private static readonly string[] RuntimePacks = [
        "Microsoft.NETCore.App.Runtime.win-x64",
        "Microsoft.Windows.SDK.NET.Ref",
        "Microsoft.WindowsDesktop.App.Runtime.win-x64"
    ];

    [Test]
    public void Load_EveryNoticeIsComplete() {
        IReadOnlyList<ThirdPartyNotice> notices = ThirdPartyNoticeCatalog.Load();

        Assert.Multiple(() => {
            Assert.That(notices, Is.Not.Empty);
            foreach (ThirdPartyNotice notice in notices) {
                Assert.That(notice.Name, Is.Not.Empty);
                Assert.That(notice.Version, Is.Not.Empty, notice.Name);
                Assert.That(notice.License, Is.Not.Empty, notice.Name);
                Assert.That(notice.NoticeText, Is.Not.Empty, notice.Name);
            }
        });
    }

    [Test]
    public void Load_ListsEveryShippedPackageWithCentralVersion() {
        string root = FindRepositoryRoot();
        Dictionary<string, string> versions = XDocument.Load(Path.Combine(root, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .ToDictionary(element => (string)element.Attribute("Include")!, element => (string)element.Attribute("Version")!);
        string[] directReferences = Directory
            .GetFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(project => XDocument.Load(project).Descendants("PackageReference"))
            .Select(element => (string)element.Attribute("Include")!)
            .Distinct()
            .ToArray();
        Dictionary<string, ThirdPartyNotice> notices = ThirdPartyNoticeCatalog.Load().ToDictionary(notice => notice.Name);

        Assert.Multiple(() => {
            Assert.That(directReferences, Is.Not.Empty);
            foreach (string package in directReferences) {
                Assert.That(notices.ContainsKey(package), Is.True, package);
                Assert.That(notices.GetValueOrDefault(package)?.Version, Is.EqualTo(versions[package]), package);
            }

            foreach (string package in TransitivePackages) {
                Assert.That(notices.ContainsKey(package), Is.True, package);
            }
        });
    }

    [Test]
    public void Load_ListsEveryShippedRuntimePackWithResolvedVersion() {
        // 版本取自建置實際解析的結果，SDK 升級後聲明未同步時此測試失敗。
        string depsPath = Path.Combine(
            TestContext.CurrentContext.TestDirectory,
            "CloudyWing.AiAccountManager.Desktop.deps.json"
        );
        using JsonDocument deps = JsonDocument.Parse(File.ReadAllText(depsPath));
        Dictionary<string, string> runtimePacks = deps.RootElement.GetProperty("libraries")
            .EnumerateObject()
            .Where(library => library.Name.StartsWith(RuntimePackPrefix, StringComparison.Ordinal))
            .Select(library => library.Name[RuntimePackPrefix.Length..].Split('/'))
            .ToDictionary(parts => parts[0], parts => parts[1]);
        Dictionary<string, ThirdPartyNotice> notices = ThirdPartyNoticeCatalog.Load().ToDictionary(notice => notice.Name);

        using (Assert.EnterMultipleScope()) {
            Assert.That(runtimePacks.Keys, Is.EquivalentTo(RuntimePacks));
            foreach ((string name, string version) in runtimePacks) {
                Assert.That(notices.GetValueOrDefault(name)?.Version, Is.EqualTo(version), name);
            }
        }
    }

    [Test]
    public void Load_CodexAppServerVersionMatchesPinnedVersion() {
        ThirdPartyNotice notice = ThirdPartyNoticeCatalog.Load().Single(item => item.Name == "OpenAI Codex app-server");

        Assert.That(notice.Version, Is.EqualTo(CodexAppServerBinaryVerifier.AppServerVersion));
    }

    [Test]
    public void Parse_SectionWithoutLicense_Throws() {
        Assert.That(
            () => ThirdPartyNoticeCatalog.Parse("## Sample\n\n- Version: 1.0.0\n\ntext\n"),
            Throws.TypeOf<InvalidDataException>()
        );
    }

    private static string FindRepositoryRoot() {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props"))) {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("找不到儲存庫根目錄。");
    }
}
