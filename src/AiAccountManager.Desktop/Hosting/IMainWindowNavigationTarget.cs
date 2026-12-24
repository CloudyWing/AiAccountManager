namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 提供 <see cref="MainWindowNavigator" /> 操作主視窗與頁面所需的動作，成員皆在 UI 執行緒呼叫。
/// </summary>
public interface IMainWindowNavigationTarget {
    /// <summary>
    /// 取得視窗是否曾經顯示而目前隱藏；此時還原視窗會重建頁面。
    /// </summary>
    /// <value>還原視窗會重建頁面時為 <see langword="true" />。</value>
    bool IsHiddenAfterShown { get; }

    /// <summary>
    /// 取得程式是否正在結束。
    /// </summary>
    /// <value>正在結束時為 <see langword="true" />。</value>
    bool IsExitInProgress { get; }

    /// <summary>
    /// 取得目前的頁面執行個體，只供比對是否為同一個；重建後會換成另一個。
    /// </summary>
    /// <value>目前的頁面；沒有頁面時為 <see langword="null" />。</value>
    object? CurrentPage { get; }

    /// <summary>
    /// 導覽到指定頁面，不顯示視窗。
    /// </summary>
    /// <param name="route">頁面路由。</param>
    /// <returns>已送出導覽時為 <see langword="true" />；無法導覽時為 <see langword="false" />。</returns>
    Task<bool> NavigateAsync(string route);

    /// <summary>
    /// 判斷頁面是否已在指定路由。頁面沒有回應時不會完成。
    /// </summary>
    /// <param name="route">頁面路由。</param>
    /// <returns>已在指定路由時為 <see langword="true" />。</returns>
    Task<bool> IsAtRouteAsync(string route);

    /// <summary>
    /// 讀取頁面目前的路由，不含開頭的斜線。頁面沒有回應時不會完成。
    /// </summary>
    /// <returns>目前的路由，首頁為空字串；頁面尚未就緒時為 <see langword="null" />。</returns>
    Task<string?> GetRouteAsync();

    /// <summary>
    /// 顯示視窗並移到前景。
    /// </summary>
    void Restore();

    /// <summary>
    /// 提示使用者無法開啟指定的頁面。
    /// </summary>
    void NotifyFailure();
}
