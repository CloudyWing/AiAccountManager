using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;

namespace CloudyWing.AiAccountManager.Windows.Isolation;

/// <summary>
/// 資料目錄被導向時使用的狀態來源，一律回報 Codex Desktop 未執行。
/// </summary>
internal sealed class IsolatedCodexDesktopProcessStatusSource : ICodexDesktopProcessStatusSource {
    /// <inheritdoc />
    public Task<CodexDesktopProcessStatusSnapshot> ReadStatusAsync(CancellationToken cancellationToken) {
        return Task.FromResult(new CodexDesktopProcessStatusSnapshot(
            CodexDesktopProcessStatus.NotRunning,
            DateTimeOffset.UtcNow
        ));
    }
}
