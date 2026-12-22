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
using CloudyWing.AiAccountManager.Windows.Isolation;
using CloudyWing.AiAccountManager.Windows.Runtime;
using CloudyWing.AiAccountManager.Windows.Security;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.AiAccountManager.Windows.Updates;
using CloudyWing.AiAccountManager.Windows.Notifications;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    /// 把會接觸使用者真實 Claude、Codex 與 Antigravity 資料或程式的介面卡換成隔離版本。
    /// 只在資料目錄被導向時呼叫，且須在 <see cref="AddWindowsAdapters"/> 之後。
    /// </summary>
    /// <remarks>
    /// Codex 與 Claude 的使用者資料夾改為資料根目錄下的 <c>user-profile</c>；
    /// Claude Desktop 與 agy 視為未安裝；Codex Desktop 視為未執行。
    /// </remarks>
    /// <param name="services">要修改的服務集合。</param>
    /// <returns>傳入的服務集合。</returns>
    public static IServiceCollection ReplaceExternalAdaptersWithIsolated(this IServiceCollection services) {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IAgyExecutableLocator, IsolatedAgyExecutableLocator>());
        services.Replace(ServiceDescriptor
            .Singleton<IClaudeDesktopInstallationLocator, IsolatedClaudeDesktopInstallationLocator>());
        services.Replace(ServiceDescriptor
            .Singleton<IClaudeDesktopProcessController, IsolatedClaudeDesktopProcessController>());
        services.Replace(ServiceDescriptor
            .Singleton<ICodexDesktopProcessController, IsolatedCodexDesktopProcessController>());
        services.Replace(ServiceDescriptor
            .Singleton<ICodexDesktopProcessStatusSource, IsolatedCodexDesktopProcessStatusSource>());
        services.Replace(ServiceDescriptor.Singleton<IClaudeSessionHistoryStore>(provider =>
            new WindowsClaudeSessionHistoryStore(
                GetIsolatedUserProfile(provider),
                provider.GetRequiredService<IClaudeDesktopProcessController>()
            )));
        services.Replace(ServiceDescriptor.Singleton<ICodexLocalAuthIdentityReader>(provider =>
            new WindowsCodexLocalAuthIdentityReader(GetIsolatedUserProfile(provider))));
        services.Replace(ServiceDescriptor.Singleton<ICodexLocalAuthFileChangeNotifier>(provider =>
            new WindowsCodexLocalAuthFileChangeNotifier(GetIsolatedUserProfile(provider))));
        services.Replace(ServiceDescriptor.Singleton<ICodexDesktopAuthStore>(provider =>
            new WindowsCodexDesktopAuthStore(
                new WindowsCodexLocalAuthIdentityReader(GetIsolatedUserProfile(provider))
            )));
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

    // 監看器需要既有的資料夾才能啟用，因此取用時一併建立。
    private static string GetIsolatedUserProfile(IServiceProvider provider) {
        string path = Path.Combine(provider.GetRequiredService<UserDataDirectory>().EnsureCreated(), "user-profile");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// 建立保護產品資料的 DPAPI 保護器。
    /// </summary>
    /// <returns>使用產品附加熵的保護器。</returns>
    internal static DpapiSecretProtector CreateSecretProtector() {
        return new DpapiSecretProtector("AiAccountManager/identity-key/v1"u8.ToArray());
    }
}
