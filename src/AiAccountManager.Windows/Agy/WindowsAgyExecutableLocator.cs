using CloudyWing.AiAccountManager.Application.Agy;

namespace CloudyWing.AiAccountManager.Windows.Agy;

/// <summary>
/// 依固定安裝路徑與 PATH 環境變數定位 <c>agy.exe</c>。
/// </summary>
public sealed class WindowsAgyExecutableLocator : IAgyExecutableLocator {
    private const string ExecutableName = "agy.exe";
    private readonly Func<string, string?> getEnvironmentVariable;
    private readonly Func<string, bool> fileExists;

    /// <summary>
    /// 建立使用實際環境變數與檔案系統的定位器。
    /// </summary>
    public WindowsAgyExecutableLocator()
        : this(Environment.GetEnvironmentVariable, File.Exists) {
    }

    internal WindowsAgyExecutableLocator(Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists) {
        this.getEnvironmentVariable = getEnvironmentVariable;
        this.fileExists = fileExists;
    }

    /// <inheritdoc />
    public string? Locate() {
        // 固定安裝路徑優先於 PATH，與使用者在終端機執行 agy 的信任範圍相同。
        string? localAppData = getEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData) && Path.IsPathFullyQualified(localAppData)) {
            string fixedPath = Path.Combine(localAppData, "agy", "bin", ExecutableName);
            if (fileExists(fixedPath)) {
                return fixedPath;
            }
        }

        string? pathValue = getEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue)) {
            return null;
        }

        foreach (string rawEntry in pathValue.Split(Path.PathSeparator)) {
            string entry = rawEntry.Trim().Trim('"');
            if (entry.Length == 0 || !Path.IsPathFullyQualified(entry)) {
                continue;
            }

            string candidate = Path.Combine(entry, ExecutableName);
            if (fileExists(candidate)) {
                return candidate;
            }
        }

        return null;
    }
}
