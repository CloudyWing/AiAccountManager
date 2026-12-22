using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Application.Operations;

/// <summary>
/// 以帳號識別碼向忙碌協調器取得作業租約。
/// </summary>
public static class BusyCoordinatorExtensions {
    /// <summary>
    /// 取得指定帳號的作業租約。同一帳號的作業依序執行。
    /// </summary>
    /// <param name="coordinator">忙碌協調器。</param>
    /// <param name="accountId">帳號識別碼。</param>
    /// <param name="cancellationToken">取消等待或作業的權杖。</param>
    /// <returns>釋放時結束作業的租約。</returns>
    /// <exception cref="ArgumentException"><paramref name="accountId" /> 為 <see cref="Guid.Empty" />。</exception>
    public static ValueTask<IOperationLease> BeginAccountOperationAsync(
        this IBusyCoordinator coordinator,
        Guid accountId,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(coordinator);
        if (accountId == Guid.Empty) {
            throw new ArgumentException("Account ID must not be empty.", nameof(accountId));
        }

        return coordinator.BeginOperationAsync(
            new BusyOperationOptions { Key = accountId.ToString("D") },
            cancellationToken
        );
    }
}
