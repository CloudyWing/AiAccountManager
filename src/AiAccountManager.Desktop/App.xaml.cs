using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.DesktopKit.Hosting;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 桌面程式進入點。啟動、關閉與復原流程由套件掛接。
/// </summary>
public partial class App : System.Windows.Application {
    /// <summary>
    /// 組裝選項並掛接套件流程。
    /// </summary>
    public App() {
        SessionEndingState sessionEndingState = new();
        // 必須早於套件掛接：套件在主視窗建立後才訂閱同一事件，並在處理時取消進行中的作業。
        SessionEnding += sessionEndingState.OnSessionEnding;
        DesktopApp.Attach(this, DesktopAppOptionsFactory.Create(sessionEndingState));
    }
}
