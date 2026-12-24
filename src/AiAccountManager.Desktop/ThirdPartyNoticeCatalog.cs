using System.IO;
using CloudyWing.DesktopKit.MudBlazor;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 解析隨程式附上的第三方授權聲明。
/// </summary>
/// <remarks>
/// 聲明檔的每一節以 <c>## 名稱</c> 開頭，接著 <c>- Version:</c> 與 <c>- License:</c> 兩行，其後為聲明全文。
/// </remarks>
public static class ThirdPartyNoticeCatalog {
    private const string ResourceName = "THIRD-PARTY-NOTICES.md";
    private const string SectionPrefix = "## ";
    private const string VersionPrefix = "- Version:";
    private const string LicensePrefix = "- License:";

    /// <summary>
    /// 讀取內嵌的聲明檔。
    /// </summary>
    /// <returns>依檔案順序排列的聲明。</returns>
    /// <exception cref="InvalidDataException">聲明檔缺少或格式不符。</exception>
    public static IReadOnlyList<ThirdPartyNotice> Load() {
        using Stream stream = typeof(ThirdPartyNoticeCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("找不到內嵌的第三方授權聲明。");
        using StreamReader reader = new(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// 解析聲明檔內容。
    /// </summary>
    /// <param name="markdown">聲明檔的文字。</param>
    /// <returns>依檔案順序排列的聲明。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="markdown"/> 為 <see langword="null"/>。</exception>
    /// <exception cref="InvalidDataException">某一節缺少版本、授權或聲明全文。</exception>
    public static IReadOnlyList<ThirdPartyNotice> Parse(string markdown) {
        ArgumentNullException.ThrowIfNull(markdown);

        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        List<ThirdPartyNotice> notices = [];
        int start = Array.FindIndex(lines, IsSectionHeading);
        while (start >= 0) {
            int next = Array.FindIndex(lines, start + 1, IsSectionHeading);
            int end = next < 0 ? lines.Length : next;
            notices.Add(ParseSection(lines[start..end]));
            start = next;
        }

        return notices;
    }

    private static bool IsSectionHeading(string line) => line.StartsWith(SectionPrefix, StringComparison.Ordinal);

    private static ThirdPartyNotice ParseSection(string[] section) {
        string name = section[0][SectionPrefix.Length..].Trim();
        int versionLine = Array.FindIndex(section, line => line.StartsWith(VersionPrefix, StringComparison.Ordinal));
        int licenseLine = Array.FindIndex(section, line => line.StartsWith(LicensePrefix, StringComparison.Ordinal));
        if (versionLine < 0 || licenseLine < 0) {
            throw new InvalidDataException($"第三方授權聲明「{name}」缺少版本或授權。");
        }

        string version = section[versionLine][VersionPrefix.Length..].Trim();
        string license = section[licenseLine][LicensePrefix.Length..].Trim();
        string text = string.Join('\n', section[(Math.Max(versionLine, licenseLine) + 1)..]).Trim('\n');
        if (name.Length == 0 || version.Length == 0 || license.Length == 0 || string.IsNullOrWhiteSpace(text)) {
            throw new InvalidDataException($"第三方授權聲明「{name}」的內容不完整。");
        }

        return new ThirdPartyNotice {
            Name = name,
            Version = version,
            License = license,
            NoticeText = text
        };
    }
}
