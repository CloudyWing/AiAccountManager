using System.Collections;
using System.IO.Pipes;
using System.Reflection;

/// <summary>
/// 由 .NET 執行階段依 <c>DOTNET_STARTUP_HOOKS</c> 載入受測程式，讓測試在不送出滑鼠鍵盤輸入的情況下觸發系統匣選單項目。
/// </summary>
/// <remarks>
/// 執行階段只認得沒有命名空間、名稱為 <c>StartupHook</c> 的類別。此類別在受測程式內執行，
/// 只能使用基礎類別庫，其餘型別一律以反射存取。
/// </remarks>
internal static class StartupHook {
    /// <summary>
    /// 受測程式接收命令的具名管道名稱所在的環境變數。
    /// </summary>
    public const string PipeNameVariable = "AIACCOUNTMANAGER_UITEST_PIPE";

    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// 執行階段在受測程式的進入點之前呼叫。
    /// </summary>
    public static void Initialize() {
        string? pipeName = Environment.GetEnvironmentVariable(PipeNameVariable);
        if (string.IsNullOrEmpty(pipeName)) {
            return;
        }

        new Thread(() => Serve(pipeName)) { IsBackground = true, Name = "UiTestHook" }.Start();
    }

    private static void Serve(string pipeName) {
        while (true) {
            using NamedPipeServerStream pipe = new(pipeName, PipeDirection.InOut, 1);
            pipe.WaitForConnection();
            try {
                using StreamReader reader = new(pipe, leaveOpen: true);
                using StreamWriter writer = new(pipe, leaveOpen: true) { AutoFlush = true };
                string command = reader.ReadLine() ?? "";
                string response;
                try {
                    response = "ok:" + Execute(command);
                } catch (Exception exception) {
                    response = "error:" + exception.GetBaseException().Message.ReplaceLineEndings(" ");
                }

                writer.WriteLine(response);
                pipe.WaitForPipeDrain();
            } catch (IOException) {
                // 測試端提前中斷連線，等待下一個命令。
            }
        }
    }

    private static string Execute(string command) {
        object application = Type.GetType("System.Windows.Application, PresentationFramework", throwOnError: true)!
            .GetProperty("Current")!.GetValue(null)
            ?? throw new InvalidOperationException("WPF Application 尚未建立。");
        object dispatcher = Get(application, "Dispatcher")!;
        string result = "";
        Action work = () => result = ExecuteOnUiThread(application, command);
        dispatcher.GetType().GetMethod("Invoke", [typeof(Action)])!.Invoke(dispatcher, [work]);
        return result;
    }

    private static string ExecuteOnUiThread(object application, string command) {
        object app = ((IDictionary)Get(application, "Properties")!)["CloudyWing.DesktopKit.Hosting.DesktopApp"]
            ?? throw new InvalidOperationException("DesktopApp 尚未建立。");
        if (command == "hide") {
            object window = Get(app, "MainWindow")!;
            window.GetType().GetMethod("Hide")!.Invoke(window, null);
            return "";
        }

        object presenter = GetService(app, "CloudyWing.AiAccountManager.Desktop.IMainWindowPresenter");
        if (command == "visible") {
            return Get(presenter, "IsVisible")!.ToString()!;
        }

        if (command == "show") {
            // 由其他入口叫回視窗，回傳導覽流程是否得知；頁面是否被重建帶回取決於時序，無法由畫面穩定判定。
            object navigator = GetField(presenter, "navigator");
            object before = GetField(navigator, "rebuild");
            object window = Get(app, "MainWindow")!;
            window.GetType().GetMethod("Show")!.Invoke(window, null);
            return (!ReferenceEquals(before, GetField(navigator, "rebuild"))).ToString();
        }

        // 與套件開啟原生選單前的步驟相同：先執行掛鉤，再讀取項目。
        object options = GetField(GetField(Get(app, "Tray")!, "controller"), "options");
        object[] entries = OpenMenu(options);
        if (command == "menu") {
            return string.Join('|', entries.Select(Describe));
        }

        if (command == "refresh") {
            // 比對背景工作是否換新，重新整理很快結束時仍可判定已開始。
            object refresh = GetService(app, "CloudyWing.AiAccountManager.Desktop.QuotaRefreshService");
            object before = GetField(refresh, "current");
            Click(entries, "重新整理額度");
            return (!ReferenceEquals(before, GetField(refresh, "current"))).ToString();
        }

        Click(entries, command["click:".Length..]);
        // 視窗要等頁面換好才顯示，回傳點擊當下是否已視為顯示中。
        return Get(presenter, "IsVisible")!.ToString()!;
    }

    private static void Click(object[] entries, string text) {
        object item = entries.Single(entry => Get(entry, "Text") as string == text);
        item.GetType().GetMethod("RaiseClick", InstanceMembers)!.Invoke(item, null);
    }

    private static object GetService(object app, string typeName) {
        Type type = Type.GetType(typeName + ", CloudyWing.AiAccountManager.Desktop", throwOnError: true)!;
        return ((IServiceProvider)Get(app, "Services")!).GetService(type)
            ?? throw new InvalidOperationException($"沒有註冊 {typeName}。");
    }

    private static object[] OpenMenu(object options) {
        ((Action?)Get(options, "MenuOpening"))?.Invoke();
        return [.. ((IEnumerable)Get(options, "MenuItems")!).Cast<object>()];
    }

    private static string Describe(object entry) {
        return Get(entry, "Text") is string text
            ? Get(entry, "IsEnabled") is true ? text : text + "(停用)"
            : "-";
    }

    private static object? Get(object target, string property)
        => target.GetType().GetProperty(property, InstanceMembers)?.GetValue(target);

    private static object GetField(object target, string field)
        => target.GetType().GetField(field, InstanceMembers)?.GetValue(target)
            ?? throw new InvalidOperationException($"{target.GetType().Name} 沒有欄位 {field}。");
}
