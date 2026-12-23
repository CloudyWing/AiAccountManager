namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 供系統匣選單與通知查詢主視窗狀態並開啟指定頁面。
/// </summary>
public interface IMainWindowPresenter {
    /// <summary>
    /// 取得一個值，用以指出主視窗是否顯示中，或已要求開啟而即將顯示。可由任何執行緒讀取。
    /// </summary>
    /// <value>縮到系統匣或尚未顯示，且沒有進行中的開啟要求時為 <see langword="false"/>；最小化到工作列時仍為 <see langword="true"/>。</value>
    bool IsVisible { get; }

    /// <summary>
    /// 還原主視窗並前往指定頁面。可由任何執行緒呼叫，呼叫後立即返回，失敗時由實作提示使用者。
    /// </summary>
    /// <param name="route">以斜線開頭的頁面路徑。</param>
    void Open(string route);
}
