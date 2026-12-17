using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// WPF 繪圖執行緒失效後的換手重啟：啟動新程序並結束舊程序，卡死與例外兩條路徑共用同一個程序。
/// </summary>
/// <remarks>
/// <para>
/// 繪圖執行緒失效後，WPF 的合成分區會停止處理所有批次，同一程序內沒有重建管道，只能換新程序。
/// 重啟程序不依賴 WPF 的關閉流程，也不存取 Dispatcher 或視窗屬性，因此 UI 執行緒卡死時仍可執行。
/// </para>
/// <para>
/// 新程序的參數帶有 <c>--restart-after</c> 與舊程序的識別碼，新程序須先等待舊程序結束，
/// 才進行單一實例協商，否則舊程序仍會回應啟用管道，使新程序誤判為已有實例。
/// </para>
/// </remarks>
public sealed class RenderFailureRecovery {
    /// <summary>WPF 繪圖執行緒失效的 HRESULT（<c>UCEERR_RENDERTHREADFAILURE</c>）。</summary>
    public const int RenderThreadFailureHResult = unchecked((int)0x88980406);

    /// <summary>新程序等待舊程序結束的參數名稱。</summary>
    public const string RestartAfterOption = "--restart-after";

    /// <summary>重啟次數上限的視窗內最多重啟的次數。</summary>
    public const int MaxRestartsInWindow = 3;

    /// <summary>重啟前等待獨占作業結束的上限。</summary>
    public static readonly TimeSpan ActiveOperationsTimeout = TimeSpan.FromMinutes(2);

    /// <summary>等待獨占作業時的檢查間隔。</summary>
    public static readonly TimeSpan ActiveOperationsPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>計算重啟次數上限的視窗。</summary>
    public static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);

    /// <summary>新程序等待舊程序結束的上限。</summary>
    public static readonly TimeSpan PreviousProcessExitTimeout = TimeSpan.FromSeconds(30);

    private const string StartMinimizedOption = "--start-minimized";
    private const string DataRootOption = "--data-root";
    private const string RenderProbeOption = "--startup-render-probe";
    private const string ZombieNotificationSite = "System.Windows.Media.MediaContext.NotifyPartitionIsZombie";

    private static readonly Regex RestartProbeSuffix = new(@"\.restart-\d+(-\d+)?$", RegexOptions.CultureInvariant);

    private readonly string historyPath;
    private readonly IReadOnlyList<string> startupArguments;
    private readonly Action<string> log;
    private readonly Func<bool> hasActiveOperations;
    private readonly Func<bool?> isHiddenOrMinimized;
    private readonly Func<bool> isShutdownRequested;
    private readonly Func<DateTimeOffset> now;
    private readonly Action<TimeSpan> sleep;
    private readonly Action<string, IReadOnlyList<string>> startProcess;
    private readonly Action terminateCurrentProcess;
    private readonly Func<string, bool> fileExists;
    private readonly string processPath;
    private readonly int processId;
    private int started;

    /// <summary>
    /// 建立重啟程序。
    /// </summary>
    /// <param name="dataRoot">資料根目錄，重啟紀錄保存於其下的 <c>logs</c> 資料夾。</param>
    /// <param name="startupArguments">目前程序的啟動參數，不含執行檔路徑。</param>
    /// <param name="log">寫入事件記錄。</param>
    /// <param name="hasActiveOperations">回報是否有獨占作業進行中。</param>
    /// <param name="isHiddenOrMinimized">
    /// 回報主視窗最後已知狀態是否為隱藏或最小化，主視窗尚未建立時回傳 <see langword="null"/>，
    /// 此時以目前程序原本是否帶有 <c>--start-minimized</c> 決定，必須可由背景執行緒呼叫。
    /// </param>
    /// <param name="now">取得目前時間，未提供時使用系統時鐘。</param>
    /// <param name="sleep">等待指定時間，未提供時使用執行緒休眠。</param>
    /// <param name="startProcess">啟動新程序，參數為執行檔路徑與引數清單，未提供時以 <see cref="Process"/> 啟動。</param>
    /// <param name="terminateCurrentProcess">結束目前程序，未提供時直接終止程序。</param>
    /// <param name="fileExists">檢查檔案是否存在，未提供時檢查檔案系統。</param>
    /// <param name="processPath">目前程序的執行檔路徑，未提供時使用 <see cref="Environment.ProcessPath"/>。</param>
    /// <param name="processId">目前程序識別碼，未提供時使用 <see cref="Environment.ProcessId"/>。</param>
    /// <param name="isShutdownRequested">
    /// 回報使用者是否已要求結束或關閉流程進行中，必須可由背景執行緒呼叫；未提供時視為否。
    /// 回報為是時只結束目前程序，不啟動新程序。
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="dataRoot"/> 為 <see langword="null"/>，或必要的參數為 <see langword="null"/>。
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="dataRoot"/> 為空字串或只含空白。</exception>
    /// <exception cref="InvalidOperationException">未提供執行檔路徑，且無法取得目前程序的執行檔路徑。</exception>
    public RenderFailureRecovery(
        string dataRoot,
        IReadOnlyList<string> startupArguments,
        Action<string> log,
        Func<bool> hasActiveOperations,
        Func<bool?> isHiddenOrMinimized,
        Func<DateTimeOffset>? now = null,
        Action<TimeSpan>? sleep = null,
        Action<string, IReadOnlyList<string>>? startProcess = null,
        Action? terminateCurrentProcess = null,
        Func<string, bool>? fileExists = null,
        string? processPath = null,
        int? processId = null,
        Func<bool>? isShutdownRequested = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        this.startupArguments = startupArguments ?? throw new ArgumentNullException(nameof(startupArguments));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.hasActiveOperations = hasActiveOperations ?? throw new ArgumentNullException(nameof(hasActiveOperations));
        this.isHiddenOrMinimized = isHiddenOrMinimized ?? throw new ArgumentNullException(nameof(isHiddenOrMinimized));
        historyPath = Path.Combine(Path.GetFullPath(dataRoot), "logs", "render-failure-restarts.txt");
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        this.sleep = sleep ?? Thread.Sleep;
        this.startProcess = startProcess ?? StartProcess;
        this.terminateCurrentProcess = terminateCurrentProcess ?? TerminateCurrentProcess;
        this.fileExists = fileExists ?? File.Exists;
        this.processPath = processPath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("無法取得目前程序的執行檔路徑。");
        this.processId = processId ?? Environment.ProcessId;
        this.isShutdownRequested = isShutdownRequested ?? (() => false);
    }

    /// <summary>取得是否已經開始過重啟程序。</summary>
    public bool HasStarted => Volatile.Read(ref started) != 0;

    private static void StartProcess(string fileName, IReadOnlyList<string> arguments) {
        ProcessStartInfo startInfo = new(fileName) { UseShellExecute = false };
        foreach (string argument in arguments) {
            startInfo.ArgumentList.Add(argument);
        }

        using Process? process = Process.Start(startInfo);
        if (process is null) {
            throw new InvalidOperationException("新程序沒有啟動。");
        }
    }

    private static void TerminateCurrentProcess() {
        using Process self = Process.GetCurrentProcess();
        self.Kill();
    }

    /// <summary>
    /// 判斷例外是否為 WPF 繪圖執行緒失效，沿 <see cref="Exception.InnerException"/> 逐層檢查。
    /// </summary>
    /// <param name="exception">要檢查的例外。</param>
    /// <param name="getThrowSite">取得例外擲回處的「型別完整名稱.方法名稱」，未提供時讀取 <see cref="Exception.TargetSite"/>。</param>
    /// <returns>屬於繪圖執行緒失效時為 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> 為 <see langword="null"/>。</exception>
    /// <remarks>
    /// 依 <c>COMException</c> 的 HRESULT，或擲回處為 <c>MediaContext.NotifyPartitionIsZombie</c> 判斷，
    /// 後者涵蓋 <see cref="InvalidOperationException"/> 與 <see cref="OutOfMemoryException"/> 兩種擲回型別。
    /// </remarks>
    public static bool IsRenderFailure(Exception exception, Func<Exception, string?>? getThrowSite = null) {
        ArgumentNullException.ThrowIfNull(exception);
        Func<Exception, string?> resolveSite = getThrowSite ?? GetThrowSite;
        for (Exception? current = exception; current is not null; current = current.InnerException) {
            if (current is COMException && current.HResult == RenderThreadFailureHResult) {
                return true;
            }

            if (string.Equals(resolveSite(current), ZombieNotificationSite, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    private static string? GetThrowSite(Exception exception) {
        MethodBase? site = exception.TargetSite;
        return site?.DeclaringType is Type type ? $"{type.FullName}.{site.Name}" : null;
    }

    /// <summary>
    /// 將啟動參數中 <c>--data-root</c> 與 <c>--startup-render-probe</c> 的路徑解析為完整路徑。
    /// </summary>
    /// <param name="arguments">目前程序的啟動參數。</param>
    /// <param name="baseDirectory">解析相對路徑的基準目錄，須為完整路徑；應為套用工作目錄政策之前的工作目錄。</param>
    /// <returns>路徑已解析為完整路徑的引數清單；其餘參數與缺少值的選項原樣保留。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="arguments"/> 為 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentException"><paramref name="baseDirectory"/> 為空字串、只含空白或不是完整路徑。</exception>
    /// <remarks>
    /// 程式啟動後工作目錄可能改變，重啟的新程序會繼承改變後的工作目錄，
    /// 相對路徑因此需要在工作目錄改變之前解析。路徑格式無效時保留原值，由後續的參數解析回報錯誤。
    /// </remarks>
    public static IReadOnlyList<string> ResolvePathOptions(IReadOnlyList<string> arguments, string baseDirectory) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        if (!Path.IsPathFullyQualified(baseDirectory)) {
            throw new ArgumentException("解析基準必須是完整路徑。", nameof(baseDirectory));
        }

        List<string> result = [];
        for (int i = 0; i < arguments.Count; i++) {
            string argument = arguments[i];
            result.Add(argument);
            if (argument is DataRootOption or RenderProbeOption
                && i + 1 < arguments.Count
                && !string.IsNullOrWhiteSpace(arguments[i + 1])
                && !arguments[i + 1].StartsWith("--", StringComparison.Ordinal)
            ) {
                result.Add(ResolvePath(arguments[++i], baseDirectory));
            }
        }

        return result;
    }

    private static string ResolvePath(string path, string baseDirectory) {
        try {
            return Path.GetFullPath(path, baseDirectory);
        } catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) {
            return path;
        }
    }

    /// <summary>
    /// 組合新程序的啟動參數。
    /// </summary>
    /// <param name="originalArguments">目前程序的啟動參數。</param>
    /// <param name="previousProcessId">目前（即將結束）程序的識別碼。</param>
    /// <param name="startMinimized">新程序是否以隱藏視窗啟動。</param>
    /// <param name="fileExists">檢查檔案是否存在，用來避開已存在的探針檔。</param>
    /// <returns>新程序的引數清單。</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="originalArguments"/> 或 <paramref name="fileExists"/> 為 <see langword="null"/>。
    /// </exception>
    /// <remarks>
    /// 其餘參數（例如 <c>--data-root</c>）原樣保留，路徑參數須已由 <see cref="ResolvePathOptions"/> 解析為完整路徑；
    /// <c>--startup-render-probe</c> 改為不存在的新路徑，因為探針檔必須尚未存在；
    /// <c>--start-minimized</c> 依最後已知視窗狀態重新決定。
    /// </remarks>
    public static IReadOnlyList<string> BuildRestartArguments(
        IReadOnlyList<string> originalArguments,
        int previousProcessId,
        bool startMinimized,
        Func<string, bool> fileExists
    ) {
        ArgumentNullException.ThrowIfNull(originalArguments);
        ArgumentNullException.ThrowIfNull(fileExists);
        List<string> result = [];
        for (int i = 0; i < originalArguments.Count; i++) {
            string argument = originalArguments[i];
            if (argument == RestartAfterOption) {
                i++;
            } else if (argument == StartMinimizedOption) {
                continue;
            } else if (argument == RenderProbeOption && i + 1 < originalArguments.Count) {
                result.Add(argument);
                result.Add(CreateRestartProbePath(originalArguments[++i], previousProcessId, fileExists));
            } else {
                result.Add(argument);
            }
        }

        result.Add(RestartAfterOption);
        result.Add(previousProcessId.ToString(CultureInfo.InvariantCulture));
        if (startMinimized) {
            result.Add(StartMinimizedOption);
        }

        return result;
    }

    private static string CreateRestartProbePath(string path, int previousProcessId, Func<string, bool> fileExists) {
        string basePath = RestartProbeSuffix.Replace(path, "");
        string candidate = $"{basePath}.restart-{previousProcessId.ToString(CultureInfo.InvariantCulture)}";
        for (int sequence = 1; fileExists(candidate); sequence++) {
            candidate = $"{basePath}.restart-{previousProcessId.ToString(CultureInfo.InvariantCulture)}-{sequence.ToString(CultureInfo.InvariantCulture)}";
        }

        return candidate;
    }

    /// <summary>
    /// 若啟動參數帶有 <c>--restart-after</c>，等待指定的舊程序結束後才回傳。
    /// </summary>
    /// <param name="arguments">目前程序的啟動參數。</param>
    /// <param name="timeout">等待上限。</param>
    /// <param name="waitForExit">等待指定程序結束，回傳是否已結束；未提供時以程序識別碼查詢系統。</param>
    /// <returns>沒有需等待的程序、程序不存在或已結束時為 <see langword="true"/>；逾時時為 <see langword="false"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="arguments"/> 為 <see langword="null"/>。</exception>
    /// <remarks>識別碼不是正整數，或指向不存在的程序時立即回傳，不等待。</remarks>
    public static bool WaitForPreviousProcessExit(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Func<int, TimeSpan, bool>? waitForExit = null
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        int index = -1;
        for (int i = 0; i < arguments.Count; i++) {
            if (arguments[i] == RestartAfterOption) {
                index = i;
            }
        }

        if (index < 0
            || index + 1 >= arguments.Count
            || !int.TryParse(arguments[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int previousId)
            || previousId <= 0
        ) {
            return true;
        }

        return (waitForExit ?? WaitForProcessExit)(previousId, timeout);
    }

    private static bool WaitForProcessExit(int processId, TimeSpan timeout) {
        try {
            using Process previous = Process.GetProcessById(processId);
            // 識別碼可能被重新配置給較晚啟動的程序，該程序不是舊程序，不需等待。
            using Process self = Process.GetCurrentProcess();
            if (previous.StartTime > self.StartTime) {
                return true;
            }

            return previous.WaitForExit(timeout);
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception) {
            // 程序不存在、已結束，或無法查詢時，沒有可等待的對象。
            return true;
        }
    }

    /// <summary>
    /// 在專屬背景執行緒執行重啟程序，已經開始過時不再執行。
    /// </summary>
    /// <param name="trigger">觸發原因，寫入記錄。</param>
    public void RequestRestart(string trigger) {
        if (HasStarted) {
            return;
        }

        Thread worker = new(() => Restart(trigger)) {
            IsBackground = true,
            Name = nameof(RenderFailureRecovery)
        };
        worker.Start();
    }

    /// <summary>
    /// 在目前執行緒執行重啟程序，整個應用程式生命週期只會執行一次。
    /// </summary>
    /// <param name="trigger">觸發原因，寫入記錄。</param>
    /// <returns>本次呼叫執行了重啟程序時為 <see langword="true"/>；先前已經開始過時為 <see langword="false"/>。</returns>
    public bool Restart(string trigger) {
        if (Interlocked.Exchange(ref started, 1) != 0) {
            return false;
        }

        log("render-failure.restart:" + trigger);
        WaitForActiveOperations();

        // 使用者已要求結束時，啟動新程序會使要結束的程式重新出現，只結束目前程序；不計入重啟次數。
        if (isShutdownRequested()) {
            log("render-failure.shutdown-requested");
            terminateCurrentProcess();
            return true;
        }

        DateTimeOffset current = now();
        IReadOnlyList<DateTimeOffset> recent = LoadRecentRestarts(current);
        if (recent.Count >= MaxRestartsInWindow) {
            log("render-failure.restart-limit");
            terminateCurrentProcess();
            return true;
        }

        SaveRestarts([.. recent, current]);
        IReadOnlyList<string> arguments = BuildRestartArguments(
            startupArguments,
            processId,
            isHiddenOrMinimized() ?? ContainsStartMinimized(startupArguments),
            fileExists
        );
        try {
            startProcess(processPath, arguments);
            log("render-failure.restart-started");
        } catch (Exception exception) {
            // 新程序無法啟動時仍結束舊程序，避免失效的程序留在原地沒有任何畫面。
            log($"render-failure.restart-failed:{exception.GetType().FullName}:0x{exception.HResult:X8}");
        }

        terminateCurrentProcess();
        return true;
    }

    private void WaitForActiveOperations() {
        int maxPolls = (int)(ActiveOperationsTimeout / ActiveOperationsPollInterval);
        for (int poll = 0; poll < maxPolls; poll++) {
            if (!hasActiveOperations()) {
                return;
            }

            sleep(ActiveOperationsPollInterval);
        }

        // UI 執行緒卡住時，需要回到 UI 同步內容的作業可能永遠不會結束，逾時後仍繼續重啟。
        if (hasActiveOperations()) {
            log("render-failure.active-operations-timeout");
        }
    }

    private List<DateTimeOffset> LoadRecentRestarts(DateTimeOffset current) {
        List<DateTimeOffset> recent = [];
        try {
            if (!File.Exists(historyPath)) {
                return recent;
            }

            foreach (string line in File.ReadLines(historyPath)) {
                if (DateTimeOffset.TryParseExact(
                        line.Trim(),
                        "O",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out DateTimeOffset timestamp
                    )
                    && IsWithinRestartWindow(current - timestamp)
                ) {
                    recent.Add(timestamp);
                }
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // 讀不到紀錄時視為沒有紀錄，不因紀錄檔問題阻止重啟。
        }

        return recent;
    }

    private static bool IsWithinRestartWindow(TimeSpan age) {
        // 時間晚於目前時間的紀錄來自被調回的系統時鐘，不可能是視窗內的有效重啟，不計入也不保存。
        return age >= TimeSpan.Zero && age < RestartWindow;
    }

    private void SaveRestarts(IReadOnlyList<DateTimeOffset> restarts) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);
            File.WriteAllLines(historyPath, restarts.Select(value => value.ToString("O", CultureInfo.InvariantCulture)));
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // 無法保存時略過，次數上限只是保護措施。
        }
    }

    private static bool ContainsStartMinimized(IReadOnlyList<string> arguments) {
        return arguments.Contains(StartMinimizedOption, StringComparer.Ordinal);
    }
}
