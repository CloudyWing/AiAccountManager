using System.Runtime.InteropServices;
using System.Text;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 對單一程序的頂層視窗送出工作階段結束訊息。不廣播，不影響其他程式，也不會登出或關機。
/// </summary>
internal static class SessionEndingMessages {
    private const uint QueryEndSessionMessage = 0x0011;
    private const uint EndSessionMessage = 0x0016;
    private const uint AbortIfHung = 0x0002;
    private const uint SendTimeoutMilliseconds = 15000;
    private const string DialogClassName = "#32770";

    /// <summary>
    /// 依 Windows 登出的順序送出詢問與結束通知。
    /// </summary>
    /// <param name="processId">測試自己啟動的程序識別碼。</param>
    public static void SendLogoff(int processId) {
        nint logoff = unchecked((nint)0x80000000);
        foreach (nint window in GetWindows(processId)) {
            SendMessageTimeout(window, QueryEndSessionMessage, 0, logoff, AbortIfHung, SendTimeoutMilliseconds, out _);
        }

        foreach (nint window in GetWindows(processId)) {
            SendMessageTimeout(window, EndSessionMessage, 1, logoff, AbortIfHung, SendTimeoutMilliseconds, out _);
        }
    }

    /// <summary>
    /// 判斷程序是否有顯示中的對話框。
    /// </summary>
    /// <param name="processId">程序識別碼。</param>
    /// <returns>有顯示中的對話框時為 <see langword="true"/>。</returns>
    public static bool HasVisibleDialog(int processId) {
        return GetWindows(processId).Any(window => {
            StringBuilder className = new(64);
            return IsWindowVisible(window)
                && GetClassName(window, className, className.Capacity) > 0
                && className.ToString() == DialogClassName;
        });
    }

    private static List<nint> GetWindows(int processId) {
        List<nint> windows = [];
        EnumWindows((window, parameter) => {
            _ = GetWindowThreadProcessId(window, out uint owner);
            if (owner == (uint)processId) {
                windows.Add(window);
            }

            return true;
        }, 0);
        return windows;
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(
        nint window,
        uint message,
        nint wParam,
        nint lParam,
        uint flags,
        uint timeoutMilliseconds,
        out nint result
    );
}
