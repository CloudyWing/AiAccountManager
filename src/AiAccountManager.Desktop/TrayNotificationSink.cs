using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>透過共用系統匣顯示氣泡通知。</summary>
public sealed class TrayNotificationSink : INotificationSink, IDisposable {
    private static readonly Action<ILogger, Exception?> LogSendFailure = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogSendFailure)), "無法顯示通知氣泡，將在下次刷新時重試。"
    );
    private readonly IUserNotificationService notifications;
    private readonly ILogger<TrayNotificationSink>? logger;

    /// <summary>初始化氣泡通知介面。</summary>
    /// <param name="notifications">系統匣通知服務。</param>
    /// <param name="logger">通知失敗的日誌。</param>
    public TrayNotificationSink(IUserNotificationService notifications, ILogger<TrayNotificationSink>? logger = null) {
        ArgumentNullException.ThrowIfNull(notifications);
        this.notifications = notifications;
        this.logger = logger;
        notifications.Clicked += OnClicked;
    }

    /// <inheritdoc />
    public event Action<string>? Activated;

    /// <inheritdoc />
    public Task<bool> SendAsync(NotificationRequest request, CancellationToken cancellationToken) {
        if (cancellationToken.IsCancellationRequested) {
            return Task.FromCanceled<bool>(cancellationToken);
        }

        if (request.Provider is not ("claude" or "codex" or "agy") || string.IsNullOrWhiteSpace(request.Type)
            || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message)) {
            return Task.FromResult(false);
        }

        try {
            // 識別資料只放可導向的服務名稱，點擊不可導向的通知時不動作。
            UserNotification notification = new(request.Title, request.Message) {
                Data = request.Activatable ? request.Provider : null
            };
            return Task.FromResult(notifications.TryShow(notification));
        } catch (Exception exception) {
            if (logger is not null) {
                LogSendFailure(logger, exception);
            }

            return Task.FromResult(false);
        }
    }

    /// <inheritdoc />
    public void Dispose() => notifications.Clicked -= OnClicked;

    private void OnClicked(object? sender, UserNotificationClickedEventArgs e) {
        if (e.Data is "claude" or "codex" or "agy") {
            Activated?.Invoke(e.Data);
        }
    }
}
