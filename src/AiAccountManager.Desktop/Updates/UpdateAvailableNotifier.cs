using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudyWing.AiAccountManager.Desktop.Updates;

/// <summary>
/// 主視窗未顯示時發現新版本，以系統匣通知提示一次；按下通知時前往設定頁。
/// </summary>
/// <remarks>
/// 更新採手動下載，套件的 <see cref="IUpdateService.UpdateReady"/> 要到下載完成才發生，因此改看狀態變更。
/// 視窗顯示中由頂端列的更新提示呈現，不另外通知。
/// </remarks>
public sealed partial class UpdateAvailableNotifier : IDisposable {
    private const string NotificationData = "update";
    private const string SettingsRoute = "/settings";

    private readonly IUpdateService updates;
    private readonly TrayNotificationQueue notifications;
    private readonly IMainWindowPresenter presenter;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private readonly HashSet<string> notifiedVersions = new(StringComparer.Ordinal);
    private readonly HashSet<string> repeatedVersions = new(StringComparer.Ordinal);

    /// <summary>
    /// 建立通知物件並開始監看更新狀態。
    /// </summary>
    /// <param name="updates">更新服務。</param>
    /// <param name="notifications">系統匣通知佇列。</param>
    /// <param name="presenter">主視窗介面。</param>
    /// <param name="logger">記錄器。</param>
    public UpdateAvailableNotifier(
        IUpdateService updates,
        TrayNotificationQueue notifications,
        IMainWindowPresenter presenter,
        ILogger<UpdateAvailableNotifier>? logger = null
    ) {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(presenter);
        this.updates = updates;
        this.notifications = notifications;
        this.presenter = presenter;
        this.logger = logger ?? NullLogger<UpdateAvailableNotifier>.Instance;
        updates.StateChanged += OnStateChanged;
        notifications.Clicked += OnClicked;
    }

    /// <inheritdoc/>
    public void Dispose() {
        updates.StateChanged -= OnStateChanged;
        notifications.Clicked -= OnClicked;
    }

    private void OnStateChanged(object? sender, EventArgs e) {
        if (updates.State.AvailableVersion is { } version && ShouldNotify(version)) {
            _ = NotifyAsync(version);
        }
    }

    private bool ShouldNotify(string version)
        => updates.State is { Phase: UpdatePhase.Available } state
            && state.AvailableVersion == version
            && !presenter.IsVisible;

    private async Task NotifyAsync(string version) {
        // 先登記再送出，送出時不持有鎖：送出會同步切到 UI 執行緒，而 UI 執行緒也可能正在觸發同一事件。
        lock (gate) {
            if (!notifiedVersions.Add(version)) {
                repeatedVersions.Add(version);
                return;
            }
        }

        while (!await TryShowAsync(version)) {
            lock (gate) {
                // 放棄顯示的同時可能又檢查到同一版本，該次事件不會再發生，由這裡補上。
                if (!repeatedVersions.Remove(version)) {
                    notifiedVersions.Remove(version);
                    return;
                }
            }
        }
    }

    private async Task<bool> TryShowAsync(string version) {
        try {
            // 等待前一則通知期間視窗可能已顯示，或更新已下載，輪到時再確認一次。
            return await notifications.ShowAsync(
                new UserNotification($"有新版本 {version}", "按下這則通知前往設定頁，即可查看並下載。") {
                    Data = NotificationData
                },
                () => ShouldNotify(version),
                CancellationToken.None
            );
        } catch (Exception exception) {
            LogShowFailed(exception);
            return false;
        }
    }

    private void OnClicked(object? sender, UserNotificationClickedEventArgs e) {
        if (e.Data == NotificationData) {
            presenter.Open(SettingsRoute);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "無法顯示新版本通知，下次檢查到同一版本時重試。")]
    private partial void LogShowFailed(Exception exception);
}
