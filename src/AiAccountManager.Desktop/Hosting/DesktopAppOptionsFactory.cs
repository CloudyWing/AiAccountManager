using System.Globalization;
using System.IO;
using System.Windows;
using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Updates;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Hosting;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 組裝 <see cref="DesktopAppOptions"/>。
/// </summary>
public static class DesktopAppOptionsFactory {
    /// <summary>套件使用的應用程式識別碼。</summary>
    public const string AppId = "AiAccountManager";

    private const string UiTestsName = "AiAccountManager.UiTests";
    private const string TrayFailureMessage = "無法顯示系統匣圖示，視窗仍保持開啟。";
    private const string NavigationFailureMessage = "無法開啟通知對應的帳號管理頁。";

    /// <summary>
    /// 建立桌面程式的選項。
    /// </summary>
    /// <param name="sessionEndingState">已訂閱工作階段結束事件的狀態。</param>
    /// <returns>尚未掛接到 <see cref="System.Windows.Application"/> 的選項。</returns>
    public static DesktopAppOptions Create(SessionEndingState sessionEndingState) {
        return Create(Environment.GetEnvironmentVariable, sessionEndingState);
    }

    /// <summary>
    /// 以指定的環境變數來源建立桌面程式的選項。
    /// </summary>
    /// <param name="getEnvironmentVariable">依名稱取得環境變數值。</param>
    /// <returns>尚未掛接到 <see cref="System.Windows.Application"/> 的選項。</returns>
    public static DesktopAppOptions Create(Func<string, string?> getEnvironmentVariable) {
        return Create(getEnvironmentVariable, new SessionEndingState());
    }

    private static DesktopAppOptions Create(
        Func<string, string?> getEnvironmentVariable,
        SessionEndingState sessionEndingState
    ) {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(sessionEndingState);
        DesktopAppOptions options = new() {
            AppId = AppId,
            DisplayName = AppIdentity.DisplayName,
            UICulture = CultureInfo.GetCultureInfo("zh-Hant"),
            RootComponentType = typeof(Components.App),
            ConfigureDataDirectory = ConfigureDataDirectory,
            ApplyUpdateOnExit = false,
            // 隱藏到系統匣啟動時不會建立視窗內容，須由套件在啟動完成後開始檢查。
            StartUpdateServiceOnStartup = true
        };

        options.MainWindow.Width = 1120;
        options.MainWindow.Height = 800;
        options.MainWindow.MinWidth = 720;
        options.MainWindow.MinHeight = 600;
        options.MainWindow.ConfigureWebView = (webView, app) =>
            ConfigureWebView(webView, app.Services.GetRequiredService<UserDataDirectory>());
        options.MainWindow.Tray.Configure = (tray, _) =>
            tray.IconUri = new Uri("pack://application:,,,/Assets/ai-account-manager.ico");
        options.MainWindow.CloseController.Configure = (close, app) =>
            ConfigureClose(close, app.Services.GetRequiredService<SettingsService>());

        options.SingleInstance.Configure = (instance, app) =>
            ConfigureSingleInstance(instance, app.IsUserDataDirectoryRedirected);
        options.Velopack.StartupRegistrationValueName = GetStartupValueName(false);
        // 資料目錄導向時不執行 Velopack 啟動步驟，避免從安裝目錄啟動時異動已安裝版的更新資料夾。
        // 此步驟早於服務容器，只能依環境變數判定，條件與套件相同：值為完整路徑。
        if (Path.IsPathFullyQualified(
            getEnvironmentVariable(DesktopKitEnvironmentVariables.UserDataDirectory) ?? ""
        )) {
            options.Velopack.Replacement = () => { };
        }

        options.WorkingDirectory.Configure = (workingDirectory, _) => workingDirectory.IsEnabled = true;
        options.StartupGuard.Configure = (guard, _) => ConfigureStartupGuard(guard);
        options.WebView2Runtime.Configure = (runtime, _) => ConfigureWebView2Runtime(runtime);
        options.WindowPlacement.Configure = (placement, _) => placement.FileName = "window.json";

        options.ConfigureHost = (builder, app) => {
            builder.Services.AddSingleton<ISessionEndingState>(sessionEndingState);
            builder.Services.AddAiAccountManagerDesktop(app.IsUserDataDirectoryRedirected);
        };
        options.OnMainWindowCreated = (app, _) => {
            OnMainWindowCreated(app);
            return Task.CompletedTask;
        };
        options.OnStarted = app => {
            app.Services.GetRequiredService<UpdateFeedChangeHandler>();
            app.Services.GetRequiredService<SettingsRecoveryHandler>();
            return Task.CompletedTask;
        };

        return options;
    }

    /// <summary>
    /// 設定資料目錄。套件的預設位置是「名稱.Data」，與既有資料位置不同，因此一律指定根目錄。
    /// </summary>
    /// <param name="options">資料目錄選項。</param>
    public static void ConfigureDataDirectory(UserDataDirectoryOptions options) {
        ArgumentNullException.ThrowIfNull(options);
        options.RootOverride = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppId,
            "data"
        );
        options.RestrictToCurrentUser = true;
    }

    /// <summary>
    /// 設定 WebView 的資料夾、外部連結、網頁權限與重建觸發。
    /// </summary>
    /// <param name="options">WebView 宿主選項。</param>
    /// <param name="directory">使用者資料目錄。</param>
    public static void ConfigureWebView(WebViewHostOptions options, UserDataDirectory directory) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(directory);
        // 使用 EnsureCreated 的回傳值，使資料根目錄先以套用存取限制的方式建立；失敗時不改用沒有限制的資料夾。
        options.UserDataFolder = Path.Combine(directory.EnsureCreated(), "webview2");
        options.ExternalLinks = ExternalLinkMode.OpenInDefaultBrowser;
        options.AllowedPermissions = WebViewPermissions.None;
        options.Recovery.Triggers = RecoveryTriggers.Default
            | RecoveryTriggers.SessionRemoteConnect
            | RecoveryTriggers.SessionConsoleConnect
            | RecoveryTriggers.WindowRestoredFromHidden;
    }

    /// <summary>
    /// 設定關閉行為。
    /// </summary>
    /// <param name="options">關閉選項。</param>
    /// <param name="settings">設定服務。</param>
    public static void ConfigureClose(WindowCloseOptions options, SettingsService settings) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        options.BehaviorProvider = () => settings.Settings?.MinimizeToTray == true
            ? CloseBehavior.MinimizeToTray
            : CloseBehavior.Exit;
        options.CancelActiveOperationsOnClose = true;
        options.ShutdownTimeout = TimeSpan.FromSeconds(30);
        // Windows 在程式未回應約 5 秒後顯示封鎖畫面，時限須早於此。
        options.SessionEndingShutdownTimeout = TimeSpan.FromSeconds(4);
        options.ShutdownTimedOutMessage = "背景工作尚未安全完成。資料仍保留，請稍後再試一次關閉。";
    }

    /// <summary>
    /// 設定單一執行個體的名稱。資料目錄被導向時使用另一組名稱，避免測試喚醒使用者正在使用的程式。
    /// </summary>
    /// <param name="options">單一執行個體選項。</param>
    /// <param name="isUserDataDirectoryRedirected">資料目錄是否被導向。</param>
    public static void ConfigureSingleInstance(SingleInstanceOptions options, bool isUserDataDirectoryRedirected) {
        ArgumentNullException.ThrowIfNull(options);
        string name = isUserDataDirectoryRedirected ? UiTestsName : AppId;
        options.MutexNameFormat = @"Local\" + name + "-{Sid}";
        options.PipeNameFormat = name + "-{Sid}";
    }

    /// <summary>
    /// 取得開機啟動的 Run 值名稱。
    /// </summary>
    /// <param name="isUserDataDirectoryRedirected">資料目錄是否被導向。</param>
    /// <returns>值名稱。</returns>
    public static string GetStartupValueName(bool isUserDataDirectoryRedirected) {
        return isUserDataDirectoryRedirected ? UiTestsName : AppId;
    }

    /// <summary>
    /// 依設定與視窗是否可見更新系統匣圖示；圖示無法顯示時讓視窗保持開啟並提示。
    /// </summary>
    /// <param name="window">主視窗。</param>
    /// <param name="tray">系統匣服務。</param>
    /// <param name="settings">設定服務。</param>
    /// <param name="isExitInProgress">取得是否正在結束程式。</param>
    /// <param name="notifyFailure">顯示系統匣失敗提示。</param>
    public static void UpdateTrayIcon(
        Window window,
        ITrayService tray,
        SettingsService settings,
        Func<bool> isExitInProgress,
        Action notifyFailure
    ) {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(tray);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(isExitInProgress);
        ArgumentNullException.ThrowIfNull(notifyFailure);
        try {
            TrayPolicy.UpdateVisibility(tray, settings.Settings?.MinimizeToTray == true,
                settings.Settings?.LowQuotaNotificationsEnabled == true, window.IsVisible);
        } catch (Exception) {
            // 正在結束程式時不再叫回視窗或提示，否則會打斷結束流程。
            if (isExitInProgress()) {
                return;
            }

            try {
                window.Show();
            } catch (InvalidOperationException) {
                // 直接關閉應用程式時沒有結束狀態可查詢，視窗正在關閉中呼叫 Show 會擲出此例外。
                return;
            }

            notifyFailure();
        }
    }

    private static void ConfigureStartupGuard(StartupGuardOptions options) {
        options.Timeout = TimeSpan.FromSeconds(30);
        options.FailureTitle = AppIdentity.DisplayName;
        options.FailureMessage =
            "無法啟動桌面畫面。若此電腦尚未安裝 Microsoft Edge WebView2 Evergreen Runtime，請依官方安裝指引完成安裝後重試。";
        options.TimedOutMessage = options.FailureMessage;
    }

    private static void ConfigureWebView2Runtime(WebView2RuntimeOptions options) {
        options.Title = "缺少 WebView2 Runtime";
        options.Message =
            "找不到 Microsoft Edge WebView2 Evergreen Runtime。請先安裝官方 Runtime，再重新啟動應用程式。\n\n"
            + "官方下載頁：https://developer.microsoft.com/microsoft-edge/webview2/";
    }

    private static void OnMainWindowCreated(DesktopApp app) {
        Window window = app.MainWindow ?? throw new InvalidOperationException("主視窗尚未建立。");
        DesktopTrayService tray = app.Services.GetRequiredService<DesktopTrayService>();
        SettingsService settings = app.Services.GetRequiredService<SettingsService>();
        INotificationSink notifications = app.Services.GetRequiredService<INotificationSink>();

        void UpdateTrayVisibility() => UpdateTrayIcon(
            window,
            tray,
            settings,
            () => app.CloseController?.IsExitInProgress == true,
            () => MessageBox.Show(window, TrayFailureMessage, AppIdentity.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error)
        );

        if (app.Tray is { } trayIcon) {
            tray.Attach(trayIcon);
        }

        window.IsVisibleChanged += (_, _) => UpdateTrayVisibility();
        settings.StateChanged += (_, _) => window.Dispatcher.BeginInvoke(new Action(UpdateTrayVisibility));
        notifications.Activated += provider => window.Dispatcher.BeginInvoke(new Action(async () => {
            try {
                WindowActivation.Restore(window);
                if (app.WebViewHost is { } webViewHost) {
                    await webViewHost.NavigateToAsync("/" + provider);
                }
            } catch (Exception) {
                MessageBox.Show(NavigationFailureMessage, AppIdentity.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }));

        // 視窗尚未顯示，以即將顯示的狀態判定圖示，避免啟動時先出現又立即移除。
        try {
            TrayPolicy.UpdateVisibility(tray, settings.Settings?.MinimizeToTray == true,
                settings.Settings?.LowQuotaNotificationsEnabled == true, windowVisible: true);
        } catch (Exception) {
            MessageBox.Show(TrayFailureMessage, AppIdentity.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        app.Services.GetRequiredService<QuotaNotificationCoordinator>().RequestEvaluation();
    }
}
