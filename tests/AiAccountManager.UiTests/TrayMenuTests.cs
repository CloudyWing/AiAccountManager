using System.IO.Pipes;
using System.Text;
using CloudyWing.DesktopKit.Testing.Desktop;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using NUnit.Framework;
using PackageSession = CloudyWing.DesktopKit.Testing.Desktop.DesktopAppSession;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 驗證系統匣選單的頁面入口會還原視窗並停在指定頁面。
/// </summary>
/// <remarks>
/// 選單是 Win32 原生選單，叫出它需要真實的滑鼠輸入，因此以 <c>StartupHook</c> 在程式內觸發項目的點擊事件，
/// 不涵蓋原生選單本身的顯示。
/// </remarks>
[TestFixture]
[Category(UiTestCategory.Name)]
[NonParallelizable]
public sealed class TrayMenuTests {
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);

    // 視窗還原後會重建 WebView，頁面標題須在重建完成後仍維持，因此持續觀察一段時間。
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(6);

    private string pipeName = "";

    [SetUp]
    public void SetUp() {
        pipeName = "AiAccountManager.UiTests-" + Guid.NewGuid().ToString("N");
    }

    [Test]
    public void PageItems_WindowHiddenAfterShown_RestoreWindowAndStayOnPage() {
        using PackageSession session = PackageSession.Launch(CreateOptions());
        session.WaitForAnyPageTitle();
        string menu = Send("menu");

        AssertOpensPage(session, "Claude 帳號", "Claude 帳號");
        AssertOpensPage(session, "Codex 帳號", "Codex 帳號");
        AssertOpensPage(session, "Antigravity", "Antigravity 額度");
        AssertOpensPage(session, "設定", "設定");

        Assert.That(menu, Is.EqualTo("-|Claude 帳號|Codex 帳號|Antigravity|設定|-|重新整理額度|-"));
    }

    [Test]
    public void PageItem_StartedMinimizedAndNeverShown_OpensPage() {
        DesktopAppLaunchOptions options = CreateOptions();
        options.Arguments = ["--start-minimized"];
        using PackageSession session = PackageSession.LaunchMinimized(options);
        DesktopWindowState initial = session.MainWindowState;

        Send("click:Codex 帳號");

        WaitForVisible(session);
        AssertStaysOnPage(session, "Codex 帳號");
        Assert.That(initial, Is.EqualTo(DesktopWindowState.Hidden));
    }

    [Test]
    public void RefreshItem_WindowHidden_FinishesWithoutShowingWindow() {
        using PackageSession session = PackageSession.Launch(CreateOptions());
        session.WaitForAnyPageTitle();
        Send("hide");

        string hasStarted = Send("refresh");
        bool isRestored = Retry.WhileFalse(
            () => Send("menu").Contains("|重新整理額度|", StringComparison.Ordinal),
            TimeSpan.FromSeconds(20),
            TimeSpan.FromMilliseconds(100)
        ).Result;

        Assert.Multiple(() => {
            Assert.That(hasStarted, Is.EqualTo("True"), "點擊後沒有開始重新整理。");
            Assert.That(isRestored, Is.True, "重新整理結束後項目沒有恢復。");
            Assert.That(session.MainWindowState, Is.EqualTo(DesktopWindowState.Hidden));
        });
    }

    [Test]
    public void PageItem_WindowJustRestoredByOtherEntry_StaysOnRequestedPage() {
        using PackageSession session = PackageSession.Launch(CreateOptions());
        session.WaitForAnyPageTitle();
        AssertOpensPage(session, "Claude 帳號", "Claude 帳號");
        Send("hide");
        string isVisibleAfterHide = Send("visible");

        string isRecorded = Send("show");
        Send("click:Codex 帳號");

        AssertStaysOnPage(session, "Codex 帳號");
        Assert.Multiple(() => {
            Assert.That(isVisibleAfterHide, Is.EqualTo("False"));
            Assert.That(isRecorded, Is.EqualTo("True"), "導覽流程不知道視窗已還原。");
        });
    }

    [Test]
    public void PageItem_HiddenWhileConfirmingPage_IsNotTreatedAsVisible() {
        using PackageSession session = PackageSession.Launch(CreateOptions());
        session.WaitForAnyPageTitle();
        Send("click:Claude 帳號");
        WaitForVisible(session);
        Send("hide");
        // 還原會重建頁面，導覽流程在重建後仍持續確認頁面，此時再縮到系統匣。
        Send("click:Codex 帳號");
        WaitForVisible(session);

        Send("hide");

        Assert.That(Send("visible"), Is.EqualTo("False"));
    }

    [Test]
    public void Send_AppNotResponding_TimesOut() {
        using NamedPipeServerStream unresponsive = new(pipeName, PipeDirection.InOut, 1);

        Assert.Catch<OperationCanceledException>(() => Send("menu", TimeSpan.FromSeconds(1)));
    }

    private static void WaitForVisible(PackageSession session) {
        bool isVisible = Retry.WhileFalse(
            () => session.MainWindowState == DesktopWindowState.Visible,
            TimeSpan.FromSeconds(20),
            TimeSpan.FromMilliseconds(100)
        ).Result;
        Assert.That(isVisible, Is.True, "視窗沒有還原。");
    }

    private static void AssertStaysOnPage(PackageSession session, string title) {
        session.WaitForPageTitle(title);
        Thread.Sleep(SettleTime);
        session.WaitForPageTitle(title);
        Assert.That(
            session.MainWindow.FindAllDescendants(cf => cf.ByControlType(ControlType.Document))
                .Select(document => document.Name),
            Has.Some.EqualTo(title)
        );
    }

    private void AssertOpensPage(PackageSession session, string item, string title) {
        Send("hide");
        Assert.That(session.MainWindowState, Is.EqualTo(DesktopWindowState.Hidden));

        string isOpening = Send("click:" + item);

        Assert.That(isOpening, Is.EqualTo("True"), "點擊後沒有視為即將顯示。");
        WaitForVisible(session);
        AssertStaysOnPage(session, title);
    }

    private DesktopAppLaunchOptions CreateOptions() {
        DesktopAppLaunchOptions options = DesktopAppSession.CreateLaunchOptions();
        options.EnvironmentVariables["DOTNET_STARTUP_HOOKS"] = typeof(TrayMenuTests).Assembly.Location;
        options.EnvironmentVariables[StartupHook.PipeNameVariable] = pipeName;
        return options;
    }

    private string Send(string command) => Send(command, CommandTimeout);

    private string Send(string command, TimeSpan timeout) {
        // 受測程式停住時既不讀取也不回應，寫入與讀取都須以非同步管道進行才能逾時。
        using CancellationTokenSource deadline = new(timeout);
        using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(timeout);
        pipe.WriteAsync(Encoding.UTF8.GetBytes(command + "\n"), deadline.Token).AsTask().GetAwaiter().GetResult();
        using StreamReader reader = new(pipe, leaveOpen: true);
        string response = reader.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult() ?? throw new AssertionException("受測程式沒有回應命令。");
        Assert.That(response, Does.StartWith("ok:"), $"命令「{command}」失敗。");
        return response["ok:".Length..];
    }
}
