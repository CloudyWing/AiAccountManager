using CloudyWing.AiAccountManager.Application.Claude;

namespace CloudyWing.AiAccountManager.Windows.Isolation;

/// <summary>
/// 資料目錄被導向時使用的程序控制器，不查詢、關閉或啟動任何 Claude Desktop 程序。
/// </summary>
internal sealed class IsolatedClaudeDesktopProcessController : IClaudeDesktopProcessController {
    /// <inheritdoc />
    public Task<IClaudeDesktopProcessController.ProcessStatus> GetStatusAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken cancellationToken
    ) => Task.FromResult(IClaudeDesktopProcessController.ProcessStatus.NotRunning);

    /// <inheritdoc />
    public Task<bool> CloseGracefullyAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        TimeSpan timeout,
        CancellationToken cancellationToken
    ) => Task.FromResult(true);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">一律擲出。</exception>
    public Task LaunchAsync(
        IClaudeDesktopInstallationLocator.Installation installation,
        CancellationToken cancellationToken
    ) => throw new InvalidOperationException("資料目錄已導向，不啟動 Claude Desktop。");
}
