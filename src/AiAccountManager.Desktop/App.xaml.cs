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
        DesktopApp.Attach(this, DesktopAppOptionsFactory.Create());
    }
}
