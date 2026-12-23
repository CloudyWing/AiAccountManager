using CloudyWing.AiAccountManager.Desktop;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 記錄要求開啟的頁面，視窗是否顯示由測試指定。
/// </summary>
internal sealed class FakeMainWindowPresenter : IMainWindowPresenter {
    public bool IsVisible { get; set; }

    public List<string> OpenedRoutes { get; } = [];

    public void Open(string route) => OpenedRoutes.Add(route);
}
