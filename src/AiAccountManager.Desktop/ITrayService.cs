namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 控制系統匣圖示的顯示。
/// </summary>
public interface ITrayService : IDisposable {
    /// <summary>設定系統匣圖示是否可見。</summary>
    /// <param name="visible">是否顯示圖示。</param>
    /// <exception cref="InvalidOperationException">要求顯示但圖示無法顯示。</exception>
    void SetVisible(bool visible);
}
