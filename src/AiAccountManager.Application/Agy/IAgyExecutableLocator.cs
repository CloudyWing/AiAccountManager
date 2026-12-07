namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 定義定位 agy 可執行檔的契約。
/// </summary>
public interface IAgyExecutableLocator {
    /// <summary>
    /// 定位 agy 可執行檔。每次呼叫都重新判定，安裝後不需重啟程式。
    /// </summary>
    /// <returns>可執行檔的完整路徑；找不到時為 <see langword="null" />。</returns>
    string? Locate();
}
