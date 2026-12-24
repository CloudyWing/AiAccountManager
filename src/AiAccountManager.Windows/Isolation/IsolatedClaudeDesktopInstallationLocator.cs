using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;

namespace CloudyWing.AiAccountManager.Windows.Isolation;

/// <summary>
/// 資料目錄被導向時使用的定位器，一律視為未安裝 Claude Desktop，不掃描任何資料夾、登錄或程序。
/// </summary>
internal sealed class IsolatedClaudeDesktopInstallationLocator : IClaudeDesktopInstallationLocator {
    // 與實際定位器找不到任何資料夾時的結果代碼相同。
    private const string FailureCode = "data-root-unavailable";

    /// <inheritdoc />
    public Task<IClaudeDesktopInstallationLocator.ObservationResult> ObserveRunningAsync(
        CancellationToken cancellationToken
    ) {
        return Task.FromResult(new IClaudeDesktopInstallationLocator.ObservationResult(
            IClaudeDesktopInstallationLocator.LocateStatus.Unsupported,
            null,
            FailureCode
        ));
    }

    /// <inheritdoc />
    public Task<IClaudeDesktopInstallationLocator.LocateResult> ResolveObservationAfterStopAsync(
        ClaudeDesktopRootBinding.Observation observation,
        CancellationToken cancellationToken
    ) => NotInstalledAsync();

    /// <inheritdoc />
    public Task<IClaudeDesktopInstallationLocator.LocateResult> ResolveBoundAsync(
        ClaudeDesktopRootBinding binding,
        CancellationToken cancellationToken
    ) => NotInstalledAsync();

    /// <inheritdoc />
    public Task<IClaudeDesktopInstallationLocator.LocateResult> LocateAsync(CancellationToken cancellationToken) {
        // 實際定位器的 LocateAsync 一律回傳此結果，維持相同。
        return Task.FromResult(new IClaudeDesktopInstallationLocator.LocateResult(
            IClaudeDesktopInstallationLocator.LocateStatus.Unknown,
            null,
            "source-observation-required"
        ));
    }

    private static Task<IClaudeDesktopInstallationLocator.LocateResult> NotInstalledAsync() {
        return Task.FromResult(new IClaudeDesktopInstallationLocator.LocateResult(
            IClaudeDesktopInstallationLocator.LocateStatus.Unsupported,
            null,
            FailureCode
        ));
    }
}
