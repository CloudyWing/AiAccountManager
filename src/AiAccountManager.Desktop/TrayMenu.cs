using CloudyWing.DesktopKit.Wpf;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 建立系統匣選單中介於「開啟」與「結束」之間的項目。
/// </summary>
public sealed class TrayMenu {
    private const string RefreshText = "重新整理額度";
    private const string RefreshingText = "正在重新整理額度…";

    private readonly IMainWindowPresenter presenter;
    private readonly QuotaRefreshService quotaRefresh;

    /// <summary>
    /// 建立選單。
    /// </summary>
    /// <param name="presenter">開啟頁面的主視窗介面。</param>
    /// <param name="quotaRefresh">重新整理額度的服務。</param>
    public TrayMenu(IMainWindowPresenter presenter, QuotaRefreshService quotaRefresh) {
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(quotaRefresh);
        this.presenter = presenter;
        this.quotaRefresh = quotaRefresh;
    }

    /// <summary>
    /// 把項目加入系統匣選項。套件在建立圖示時複製清單，必須在那之前呼叫。
    /// </summary>
    /// <param name="options">系統匣選項。</param>
    public void Configure(TrayIconOptions options) {
        ArgumentNullException.ThrowIfNull(options);
        TrayMenuItem refresh = new(RefreshText);
        refresh.Click += (_, _) => quotaRefresh.TryStart();

        options.MenuItems.Add(new TrayMenuSeparator());
        options.MenuItems.Add(CreatePageItem("Claude 帳號", "/claude"));
        options.MenuItems.Add(CreatePageItem("Codex 帳號", "/codex"));
        options.MenuItems.Add(CreatePageItem("Antigravity", "/agy"));
        options.MenuItems.Add(CreatePageItem("設定", "/settings"));
        options.MenuItems.Add(new TrayMenuSeparator());
        options.MenuItems.Add(refresh);
        options.MenuItems.Add(new TrayMenuSeparator());
        // 項目狀態只在選單開啟時才會呈現，因此在開啟前讀取，不需由背景工作切回 UI 執行緒更新。
        options.MenuOpening = () => {
            bool isRefreshing = quotaRefresh.IsRefreshing;
            refresh.IsEnabled = !isRefreshing;
            refresh.Text = isRefreshing ? RefreshingText : RefreshText;
        };
    }

    private TrayMenuItem CreatePageItem(string text, string route) {
        TrayMenuItem item = new(text);
        item.Click += (_, _) => presenter.Open(route);
        return item;
    }
}
