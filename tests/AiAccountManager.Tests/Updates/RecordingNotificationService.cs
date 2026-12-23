using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 記錄送出的通知，並可指定送出結果與模擬點擊。
/// </summary>
internal sealed class RecordingNotificationService : IUserNotificationService {
    public event EventHandler<UserNotificationClickedEventArgs>? Clicked;

    public Func<bool> Result { get; set; } = () => true;

    public int Attempts { get; private set; }

    public List<UserNotification> Shown { get; } = [];

    public bool TryShow(UserNotification notification) {
        Attempts++;
        if (!Result()) {
            return false;
        }

        Shown.Add(notification);
        return true;
    }

    public void Click(string? data) => Clicked?.Invoke(this, new UserNotificationClickedEventArgs(data));
}
