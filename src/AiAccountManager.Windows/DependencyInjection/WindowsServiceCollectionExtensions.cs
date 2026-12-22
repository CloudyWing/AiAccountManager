using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Runtime;
using CloudyWing.AiAccountManager.Application.Security;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Windows.Agy;
using CloudyWing.AiAccountManager.Windows.Claude;
using CloudyWing.AiAccountManager.Windows.Codex;
using CloudyWing.AiAccountManager.Windows.Runtime;
using CloudyWing.AiAccountManager.Windows.Security;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.AiAccountManager.Windows.Updates;
using CloudyWing.AiAccountManager.Windows.Notifications;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Security;
using Microsoft.Extensions.DependencyInjection;

namespace CloudyWing.AiAccountManager.Windows.DependencyInjection;

/// <summary>
/// 提供 Windows 介面卡的服務註冊方法。
/// </summary>
public static class WindowsServiceCollectionExtensions {
    /// <summary>
    /// 註冊 Windows 儲存、執行環境及外部服務介面卡。
    /// </summary>
    /// <param name="services">要加入服務的集合。</param>
    /// <returns>傳入的服務集合。</returns>
    public static IServiceCollection AddWindowsAdapters(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<INotificationDedupStore, JsonNotificationDedupStore>();
        services.AddSingleton<ISettingsRepository, JsonSettingsRepository>();
        services.AddSingleton<IAccountCatalogRepository, JsonAccountCatalogRepository>();
        services.AddSingleton<IQuotaSnapshotRepository, JsonQuotaSnapshotRepository>();
        services.AddSingleton<IClaudeAccountRepository, WindowsClaudeAccountRepository>();
        services.AddSingleton<IClaudeQuotaRepository, JsonClaudeQuotaRepository>();
        services.AddSingleton<IAgyQuotaRepository, JsonAgyQuotaRepository>();
        services.AddSingleton<IAgyExecutableLocator, WindowsAgyExecutableLocator>();
        services.AddSingleton<IAgyUsageClient, WindowsAgyUsageClient>();
        services.AddSingleton<IClaudeDesktopInstallationLocator, WindowsClaudeDesktopInstallationLocator>();
        services.AddSingleton<IClaudeDesktopProfileStore, WindowsClaudeDesktopProfileStore>();
        services.AddSingleton<IClaudeDesktopProcessController, WindowsClaudeDesktopProcessController>();
        services.AddSingleton<IClaudeOAuthClient, WindowsClaudeOAuthClient>();
        services.AddSingleton<IClaudeSessionHistoryStore, WindowsClaudeSessionHistoryStore>();
        services.AddSingleton<ICodexProfileStorage, WindowsCodexProfileStorage>();
        services.AddSingleton(_ => new CodexAppServerBinaryVerifier());
        services.AddSingleton<ICodexAppServerSessionFactory, CodexAppServerSessionFactory>();
        services.AddSingleton<ICodexResetNewsClient, WindowsCodexResetNewsClient>();
        services.AddSingleton<ICodexResetCreditAttemptRepository, JsonCodexResetCreditAttemptRepository>();
        services.AddSingleton<ICodexResetCreditDelay, CodexResetCreditDelay>();
        services.AddSingleton<ICodexLocalAuthIdentityReader, WindowsCodexLocalAuthIdentityReader>();
        services.AddSingleton<ICodexLocalAuthFileChangeNotifier, WindowsCodexLocalAuthFileChangeNotifier>();
        services.AddSingleton<ICodexDesktopProcessStatusSource, WindowsCodexDesktopProcessStatusSource>();
        services.AddSingleton<ICodexDesktopAuthStore, WindowsCodexDesktopAuthStore>();
        services.AddSingleton<ICodexDesktopSnapshotRepository, WindowsCodexDesktopSnapshotRepository>();
        services.AddSingleton<ICodexDesktopProcessController, WindowsCodexDesktopProcessController>();
        services.AddSingleton<IUpdateAdapter, VelopackUpdateAdapter>();
        services.AddSingleton<IIdentityFingerprinter>(provider => new WindowsIdentityFingerprinter(
            provider.GetRequiredService<UserDataDirectory>(),
            provider.GetRequiredService<DpapiSecretProtector>()
        ));
        services.AddSingleton<IClock, WindowsSystemClock>();
        services.AddSingleton(CreateSecretProtector());
        return services;
    }

    /// <summary>
    /// 建立僅供目前使用者存取的資料目錄描述。執行中的程式由套件 Host 建立同一描述，此方法供儲存庫測試使用。
    /// </summary>
    /// <param name="rootPath">資料目錄的根路徑。</param>
    /// <returns>資料目錄。</returns>
    internal static UserDataDirectory CreateDataDirectory(string rootPath) {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        return new UserDataDirectory(
            "AiAccountManager",
            new UserDataDirectoryOptions { RootOverride = rootPath, RestrictToCurrentUser = true }
        );
    }

    /// <summary>
    /// 建立保護產品資料的 DPAPI 保護器。
    /// </summary>
    /// <returns>使用產品附加熵的保護器。</returns>
    internal static DpapiSecretProtector CreateSecretProtector() {
        return new DpapiSecretProtector("AiAccountManager/identity-key/v1"u8.ToArray());
    }
}
