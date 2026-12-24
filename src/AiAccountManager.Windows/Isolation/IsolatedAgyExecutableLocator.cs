using CloudyWing.AiAccountManager.Application.Agy;

namespace CloudyWing.AiAccountManager.Windows.Isolation;

/// <summary>
/// 資料目錄被導向時使用的定位器，一律視為未安裝 agy，不搜尋任何路徑。
/// </summary>
internal sealed class IsolatedAgyExecutableLocator : IAgyExecutableLocator {
    /// <inheritdoc />
    public string? Locate() => null;
}
