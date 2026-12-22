using System.ComponentModel;
using CloudyWing.AiAccountManager.Application.Operations;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 依 <see cref="System.Windows.Application.SessionEnding"/> 事件記錄工作階段是否正在結束。
/// </summary>
/// <remarks>
/// 事件訂閱必須早於套件的關閉控制器，使狀態在進行中的作業被取消之前成立。
/// </remarks>
public sealed class SessionEndingState : ISessionEndingState {
    private CancelEventArgs? pendingRequest;

    /// <inheritdoc />
    // 後續的處理常式可能取消結束工作階段，因此讀取時才判定是否仍有效。
    public bool IsSessionEnding => Volatile.Read(ref pendingRequest) is { Cancel: false };

    /// <summary>
    /// 處理工作階段結束事件。
    /// </summary>
    /// <param name="sender">事件來源。</param>
    /// <param name="e">事件資料；<see cref="CancelEventArgs.Cancel"/> 之後被設定時狀態隨之恢復。</param>
    public void OnSessionEnding(object? sender, CancelEventArgs e) {
        ArgumentNullException.ThrowIfNull(e);
        Volatile.Write(ref pendingRequest, e);
    }
}
