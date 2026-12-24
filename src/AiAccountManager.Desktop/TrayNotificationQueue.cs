using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Hosting;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 依序顯示系統匣通知，前一則顯示完或被點擊後才送出下一則。
/// </summary>
/// <remarks>
/// 系統匣同時只能有一則通知，後一則會取代前一則，點擊也只歸屬於最後一則。額度通知與新版通知接連發生時，
/// 直接送出會使前一則來不及被看到。
/// 註冊為最後的背景服務，結束程式時最先停止，等待中的通知隨即放棄，不拖延其他背景服務停止。
/// </remarks>
public sealed class TrayNotificationQueue : IHostedService, IDisposable {
    // 套件要求系統顯示 5 秒，另留一秒讓前一則收起。
    private static readonly TimeSpan DisplayDuration = TimeSpan.FromSeconds(6);

    private readonly IUserNotificationService notifications;
    private readonly TimeProvider timeProvider;
    private readonly SemaphoreSlim turn = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private volatile TaskCompletionSource? displayed;
    private Task displayEnd = Task.CompletedTask;

    /// <summary>
    /// 建立通知佇列。
    /// </summary>
    /// <param name="notifications">系統匣通知服務。</param>
    /// <param name="timeProvider">計算顯示時間的時間來源。</param>
    public TrayNotificationQueue(IUserNotificationService notifications, TimeProvider timeProvider) {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.notifications = notifications;
        this.timeProvider = timeProvider;
        notifications.Clicked += OnClicked;
    }

    /// <summary>
    /// 在使用者點擊通知時發生。
    /// </summary>
    public event EventHandler<UserNotificationClickedEventArgs>? Clicked;

    /// <summary>
    /// 輪到時顯示通知；沒有其他通知正在顯示時立即顯示。
    /// </summary>
    /// <param name="notification">要顯示的通知。</param>
    /// <param name="isStillNeeded">輪到時判斷是否仍需顯示；<see langword="null" /> 表示一律顯示。</param>
    /// <param name="cancellationToken">取消等待的權杖。</param>
    /// <returns>已交給系統顯示時為 <see langword="true" />；無法顯示、已不需要或正在結束程式時為 <see langword="false" />。</returns>
    public async Task<bool> ShowAsync(
        UserNotification notification,
        Func<bool>? isStillNeeded,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(notification);
        using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(
            stopping.Token,
            cancellationToken
        );
        try {
            await turn.WaitAsync(waiting.Token);
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return false;
        }

        try {
            await displayEnd.WaitAsync(waiting.Token);
            // 取消以非同步方式通知等待端，恰好輪到時等待可能先正常結束，送出前再確認一次。
            cancellationToken.ThrowIfCancellationRequested();
            if (isStillNeeded?.Invoke() == false) {
                return false;
            }

            // 顯示後可能立刻被點擊，先備妥才送出。
            TaskCompletionSource clicked = new(TaskCreationOptions.RunContinuationsAsynchronously);
            displayed = clicked;
            if (!notifications.TryShow(notification)) {
                return false;
            }

            displayEnd = Task.WhenAny(clicked.Task, Task.Delay(DisplayDuration, timeProvider, CancellationToken.None));
            return true;
        } catch (OperationCanceledException) when (stopping.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested
        ) {
            return false;
        } finally {
            turn.Release();
        }
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => stopping.CancelAsync();

    /// <inheritdoc/>
    public void Dispose() => notifications.Clicked -= OnClicked;

    private void OnClicked(object? sender, UserNotificationClickedEventArgs e) {
        // 先處理點擊再放行下一則，下一則才能依點擊後的狀態判斷是否仍需顯示。
        TaskCompletionSource? clicked = displayed;
        try {
            Clicked?.Invoke(this, e);
        } finally {
            clicked?.TrySetResult();
        }
    }
}
