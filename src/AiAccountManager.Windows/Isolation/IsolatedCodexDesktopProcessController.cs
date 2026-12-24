using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;

namespace CloudyWing.AiAccountManager.Windows.Isolation;

/// <summary>
/// 資料目錄被導向時使用的程序控制器，不查詢、關閉或啟動任何 Codex Desktop 程序。
/// </summary>
internal sealed class IsolatedCodexDesktopProcessController : ICodexDesktopProcessController {
    /// <inheritdoc />
    public Task<CodexDesktopProcessStatus> GetStatusAsync(CancellationToken cancellationToken)
        => Task.FromResult(CodexDesktopProcessStatus.NotRunning);

    /// <inheritdoc />
    public Task<ICodexDesktopProcessController.CloseResult> CloseGracefullyAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken
    ) => Task.FromResult(new ICodexDesktopProcessController.CloseResult(true, null));

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">一律擲出。</exception>
    public Task LaunchAsync(string appUserModelId, CancellationToken cancellationToken)
        => throw new InvalidOperationException("資料目錄已導向，不啟動 Codex Desktop。");
}
