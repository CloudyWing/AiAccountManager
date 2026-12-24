using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Wpf;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 把 App 的系統匣顯示要求與通知轉給套件的系統匣圖示。
/// </summary>
/// <remarks>
/// 套件在建立主視窗時才建立系統匣圖示，晚於相依本類別的背景服務。接上圖示之前只記住最後的顯示要求，
/// 通知回傳未送出，由呼叫端在下次刷新時重試。
/// </remarks>
public sealed class DesktopTrayService : ITrayService, IUserNotificationService {
    private readonly Lock gate = new();
    private TrayIconService? tray;
    private TrayUserNotificationService? notifications;
    private bool requestedVisible;

    /// <inheritdoc/>
    public event EventHandler<UserNotificationClickedEventArgs>? Clicked;

    /// <summary>
    /// 接上套件建立的系統匣圖示，並套用接上前最後一次的顯示要求。
    /// </summary>
    /// <param name="trayIcon">套件的系統匣圖示。</param>
    /// <exception cref="InvalidOperationException">要求顯示但圖示無法顯示。</exception>
    public void Attach(TrayIconService trayIcon) {
        ArgumentNullException.ThrowIfNull(trayIcon);
        bool visible;
        lock (gate) {
            tray = trayIcon;
            notifications = new TrayUserNotificationService(trayIcon);
            notifications.Clicked += OnClicked;
            visible = requestedVisible;
        }

        if (visible) {
            SetVisible(true);
        }
    }

    /// <inheritdoc/>
    public void SetVisible(bool visible) {
        TrayIconService? target;
        lock (gate) {
            requestedVisible = visible;
            target = tray;
        }

        if (target is null) {
            return;
        }

        if (!visible) {
            target.Hide();
        } else if (!target.TryShow()) {
            throw new InvalidOperationException("無法顯示系統匣圖示。");
        }
    }

    /// <inheritdoc/>
    public bool TryShow(UserNotification notification) {
        TrayUserNotificationService? target;
        lock (gate) {
            target = notifications;
        }

        return target?.TryShow(notification) == true;
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (gate) {
            if (notifications is not null) {
                notifications.Clicked -= OnClicked;
                notifications.Dispose();
                notifications = null;
            }

            // 圖示由套件建立與釋放。
            tray = null;
        }
    }

    private void OnClicked(object? sender, UserNotificationClickedEventArgs e) => Clicked?.Invoke(this, e);
}
