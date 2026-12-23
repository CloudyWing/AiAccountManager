using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.AiAccountManager.Desktop.Components.Dashboard;
using CloudyWing.AiAccountManager.Desktop.Isolation;
using CloudyWing.AiAccountManager.Desktop.Logging;
using CloudyWing.AiAccountManager.Desktop.Startup;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.AiAccountManager.Windows.DependencyInjection;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 註冊桌面程式的服務。
/// </summary>
public static class DesktopServiceCollectionExtensions {
    private const string UpdateRepositoryUrl = "https://github.com/CloudyWing/AiAccountManager";

    /// <summary>
    /// 註冊應用層服務、Windows 介面卡、桌面介面卡、背景服務與記錄提供者。
    /// </summary>
    /// <param name="services">服務集合。</param>
    /// <param name="isUserDataDirectoryRedirected">資料目錄是否被測試環境變數導向。</param>
    /// <returns>同一個服務集合。</returns>
    public static IServiceCollection AddAiAccountManagerDesktop(
        this IServiceCollection services,
        bool isUserDataDirectoryRedirected
    ) {
        ArgumentNullException.ThrowIfNull(services);

        // 必須是第一個 hosted service，讓其他服務在設定載入後才啟動。
        services.AddSingleton<IHostedService, SettingsInitializationService>();

        services.AddDesktopKitBusyCoordinator();
        services.AddDesktopKitWpfSystemServices();
        services.AddSingleton<ClaudeOperationGate>();
        // 進入點會先註冊已訂閱工作階段事件的執行個體，這裡只補上沒有進入點時的預設值。
        services.TryAddSingleton<ISessionEndingState>(new SessionEndingState());
        services.AddSingleton<UpdateFeedApplyCoordinator>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<CodexProfileService>();
        services.AddSingleton<CodexLocalIdentityService>();
        services.AddSingleton<QuotaResponseParser>();
        services.AddSingleton<CodexQuotaService>();
        services.AddSingleton<CodexResetNewsService>();
        services.AddSingleton<CodexResetCreditAutoUseService>();
        services.AddSingleton<CodexQuotaScheduler>();
        services.AddSingleton<CodexDesktopSwitchService>();
        services.AddSingleton<ClaudeAccountService>();
        services.AddSingleton<ClaudeAddAccountService>();
        services.AddSingleton<ClaudeQuotaService>();
        services.AddSingleton<ClaudeQuotaScheduler>();
        services.AddSingleton<AgyQuotaService>();
        services.AddSingleton<AgyQuotaScheduler>();
        services.AddSingleton<DashboardOverviewReader>();
        services.AddSingleton<IDashboardOverviewReader>(provider => provider.GetRequiredService<DashboardOverviewReader>());
        services.AddSingleton<ClaudeSessionHistorySyncService>();
        services.AddSingleton<ClaudeDesktopSwitchService>();
        services.AddSingleton<SettingsUpdateFeedProvider>();
        services.AddSingleton<IUpdateFeedProvider>(provider => provider.GetRequiredService<SettingsUpdateFeedProvider>());
        services.AddSingleton<SettingsUpdatePreferenceStore>();
        services.AddSingleton<IUpdatePreferenceStore>(
            provider => provider.GetRequiredService<SettingsUpdatePreferenceStore>()
        );
        services.AddSingleton<IUpdateApplyGate, QuotaPausingUpdateApplyGate>();
        services.AddSingleton<UpdateFeedChangeHandler>();
        services.AddSingleton<SettingsRecoveryHandler>();

        services.AddSingleton<DesktopTrayService>();
        services.AddSingleton<ITrayService>(provider => provider.GetRequiredService<DesktopTrayService>());
        services.AddSingleton<IUserNotificationService>(provider => provider.GetRequiredService<DesktopTrayService>());
        services.AddSingleton<TrayNotificationQueue>();
        services.AddSingleton<INotificationSink, TrayNotificationSink>();
        services.AddSingleton<ILowQuotaTestNotificationService, LowQuotaTestNotificationService>();
        services.AddSingleton<LowQuotaNotificationEvaluator>();
        services.AddSingleton<QuotaNotificationCoordinator>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<QuotaNotificationCoordinator>());
        services.AddQuotaSchedulerHostedServices();
        services.AddSingleton<QuotaRefreshService>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<QuotaRefreshService>());
        // 背景服務依註冊的相反順序停止，通知佇列須排在會送出通知的服務之後。
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<TrayNotificationQueue>());
        services.AddSingleton<MainWindowPresenter>();
        services.AddSingleton<IMainWindowPresenter>(provider => provider.GetRequiredService<MainWindowPresenter>());
        services.AddSingleton<TrayMenu>();
        services.AddSingleton<UpdateAvailableNotifier>();

        services.AddWindowsAdapters();
        if (isUserDataDirectoryRedirected) {
            // 測試隔離只在這裡切換，其他類別不判斷是否為測試。
            services.ReplaceExternalAdaptersWithIsolated();
            // 須在 AddDesktopKitUpdates 之前，套件只在沒有註冊時才加入 Velopack 引擎。
            services.AddSingleton<IUpdateEngine, IsolatedUpdateEngine>();
        }

        services.AddDesktopKitUpdates(UpdateRepositoryUrl, options => {
            options.DefaultDownloadMode = UpdateDownloadMode.Manual;
            options.IsPeriodicCheckEnabled = true;
            options.PeriodicCheckInterval = TimeSpan.FromHours(24);
            options.ApplyUpdateOnExit = false;
            options.ApplyGateTimeout = TimeSpan.FromSeconds(30);
        });

        services.AddSingleton<SettingsService.IStartupRegistration>(provider => new DesktopStartupRegistration(
            DesktopAppOptionsFactory.GetStartupValueName(isUserDataDirectoryRedirected),
            provider.GetService<ILogger<StartupRegistration>>()
        ));
        services.AddSingleton<IExternalBrowserLauncher, DesktopExternalBrowserLauncher>();
        services.AddMudServices();
        services.AddSingleton<SettingsThemePreferenceStore>();
        services.AddSingleton<IThemePreferenceStore>(
            provider => provider.GetRequiredService<SettingsThemePreferenceStore>()
        );
        services.AddDesktopKitMudBlazor();

        services.AddSingleton<ILoggerProvider>(provider => new RedactingFileLoggerProvider(
            provider.GetRequiredService<UserDataDirectory>()
        ));
        services.AddSingleton<ILoggerProvider>(provider => new WebViewRecoveryLoggerProvider(
            provider.GetRequiredService<UserDataDirectory>()
        ));
        return services;
    }
}
