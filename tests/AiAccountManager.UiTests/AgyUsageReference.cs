using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 執行測試機本機的 <c>agy usage --json</c>，取得各組額度視窗的滿額狀態與重設時間，供畫面顯示比對。
/// </summary>
/// <remarks>
/// 定位方式與產品一致：先找 <c>%LOCALAPPDATA%\agy\bin\agy.exe</c>，再依序找 PATH 內的完整路徑。
/// 只取畫面會顯示的欄位（滿額與重設時間），不取百分比，因為兩次呼叫之間百分比會浮動。
/// 定位與行程執行各自受 <c>QueryTimeout</c> 限制；PATH 含離線網路路徑時，檔案存在檢查可能長時間不返回，
/// 逾時視為無法取得參考值，由呼叫端標示為無結論。
/// agy 在 Windows Job Object 內執行，逾時時終止整個 Job，agy 與它衍生的所有後代（含父程序已結束的孫程序）
/// 一併終止，不依程序識別碼或父子關係快照判斷。
/// </remarks>
internal static class AgyUsageReference {
    private const string ExecutableName = "agy.exe";
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadAfterExitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 描述一個額度視窗。
    /// </summary>
    /// <param name="IsFull">是否為完全未使用的滿額。</param>
    /// <param name="ResetsAtUtc">重設時間；agy 以 Unix epoch 作為占位值時視為沒有。</param>
    internal sealed record Window(bool IsFull, DateTimeOffset? ResetsAtUtc);

    /// <summary>
    /// 描述一個額度組別。
    /// </summary>
    /// <param name="Name">組別名稱。</param>
    /// <param name="FiveHour">5 小時視窗。</param>
    /// <param name="Weekly">每週視窗。</param>
    internal sealed record Group(string Name, Window FiveHour, Window Weekly);

    /// <summary>
    /// 執行 agy 並解析額度組別。
    /// </summary>
    /// <param name="groups">成功時的額度組別。</param>
    /// <param name="failure">失敗時的原因說明。</param>
    /// <returns>是否成功取得。</returns>
    internal static bool TryRead(out IReadOnlyList<Group> groups, out string failure) {
        groups = [];
        string? executablePath;
        try {
            // 同步定位無法中斷，逾時後放棄等待並讓背景執行緒自行結束，不讓測試卡在定位。
            executablePath = Task.Run(Locate).WaitAsync(QueryTimeout).GetAwaiter().GetResult();
        } catch (TimeoutException) {
            failure = $"定位 agy.exe 在 {QueryTimeout.TotalSeconds:0} 秒內未完成。";
            return false;
        }

        if (executablePath is null) {
            failure = "找不到 agy.exe。";
            return false;
        }

        if (!TryRun(executablePath, QueryTimeout, ReadAfterExitTimeout, out string output, out failure)) {
            return false;
        }

        try {
            using JsonDocument document = JsonDocument.Parse(output);
            groups = Parse(document.RootElement);
            return true;
        } catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) {
            failure = $"無法解析 agy 輸出：{exception.Message}";
            return false;
        }
    }

    private static string? Locate() {
        string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData) && Path.IsPathFullyQualified(localAppData)) {
            string fixedPath = Path.Combine(localAppData, "agy", "bin", ExecutableName);
            if (File.Exists(fixedPath)) {
                return fixedPath;
            }
        }

        string? pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue)) {
            return null;
        }

        foreach (string rawEntry in pathValue.Split(Path.PathSeparator)) {
            string entry = rawEntry.Trim().Trim('"');
            if (entry.Length == 0 || !Path.IsPathFullyQualified(entry)) {
                continue;
            }

            string candidate = Path.Combine(entry, ExecutableName);
            if (File.Exists(candidate)) {
                return candidate;
            }
        }

        return null;
    }

    internal static bool TryRun(
        string executablePath,
        TimeSpan processTimeout,
        TimeSpan readAfterExitTimeout,
        out string output,
        out string failure
    ) {
        output = "";
        ProcessStartInfo startInfo = new(executablePath) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        startInfo.ArgumentList.Add("usage");
        startInfo.ArgumentList.Add("--json");

        using ProcessJob? job = ProcessJob.TryCreate();
        if (job is null) {
            failure = "無法建立 Job Object，無法保證終止 agy 衍生的子程序。";
            return false;
        }

        using Process process = new() { StartInfo = startInfo };
        try {
            process.Start();
        } catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException) {
            failure = $"無法啟動 agy：{exception.Message}";
            return false;
        }

        // 啟動後立即放入 Job。Process.Start 返回到放入 Job 之間有極短的時間差，這段時間內衍生的程序不在 Job 內，
        // 逾時時無法終止。這是已知的殘餘風險：agy 是原生執行檔，衍生子程序前需先初始化，落入這段時間差的機率極低；
        // 要完全消除須以 CREATE_SUSPENDED 自行建立程序與輸出管線，對測試輔助工具而言不成比例。
        if (!job.TryAssign(process)) {
            TryKill(process);
            failure = "無法將 agy 放入 Job Object，無法保證終止它衍生的子程序。";
            return false;
        }

        process.StandardInput.Close();
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(processTimeout)) {
            // 終止整個 Job，agy 與它的所有後代一併結束。
            job.Terminate();
            process.WaitForExit(TimeSpan.FromSeconds(5));
            failure = $"agy usage --json 在 {processTimeout.TotalSeconds:0.#} 秒內未完成。";
            return false;
        }

        // 程序結束後輸出管線通常隨即關閉；仍未關閉表示 agy 衍生的子程序還握著管線。
        // 這些後代仍屬於 Job，即使父程序已先結束也一併終止。
        if (!Task.WaitAll([outputTask, errorTask], readAfterExitTimeout)) {
            job.Terminate();
            failure = "agy 結束後讀取輸出逾時。";
            return false;
        }

        // 正常完成時不終止 Job 內仍存活但沒有握著輸出管線的程序，維持與沒有 Job 時相同的行為。
        job.Release();

        if (process.ExitCode != 0) {
            failure = $"agy usage --json 結束代碼為 {process.ExitCode.ToString(CultureInfo.InvariantCulture)}。";
            return false;
        }

        output = outputTask.Result;
        failure = "";
        return true;
    }

    private static void TryKill(Process process) {
        try {
            process.Kill(entireProcessTree: true);
        } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) {
            // 程序已結束或正在結束。
        }
    }

    private static List<Group> Parse(JsonElement root) {
        if (root.TryGetProperty("status", out JsonElement status)
            && !string.Equals(status.GetString(), "SUCCESS", StringComparison.Ordinal)
        ) {
            throw new InvalidOperationException($"agy 回報的狀態為「{status.GetString()}」。");
        }

        JsonElement groupElements = root.GetProperty("command").GetProperty("data").GetProperty("groups");
        List<Group> groups = [];
        foreach (JsonElement groupElement in groupElements.EnumerateArray()) {
            Window? fiveHour = null;
            Window? weekly = null;
            foreach (JsonElement bucket in groupElement.GetProperty("buckets").EnumerateArray()) {
                string? windowName = bucket.GetProperty("window").GetString();
                if (windowName == "5h") {
                    fiveHour = ParseWindow(bucket);
                } else if (windowName == "weekly") {
                    weekly = ParseWindow(bucket);
                }
            }

            string name = groupElement.GetProperty("name").GetString() ?? "";
            groups.Add(new Group(
                name,
                fiveHour ?? throw new InvalidOperationException($"組別「{name}」缺少 5 小時視窗。"),
                weekly ?? throw new InvalidOperationException($"組別「{name}」缺少每週視窗。")
            ));
        }

        return groups;
    }

    private static Window ParseWindow(JsonElement bucket) {
        bool isFull = bucket.GetProperty("remaining_fraction").GetDouble() >= 1.0;
        DateTimeOffset? resetsAt = null;
        if (bucket.TryGetProperty("reset_time", out JsonElement resetElement)
            && resetElement.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                resetElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed
            )
            && parsed > DateTimeOffset.UnixEpoch
        ) {
            resetsAt = parsed;
        }

        return new Window(isFull, resetsAt);
    }

    // 以 Job Object 管理 agy 的程序樹。Job 設定 KILL_ON_JOB_CLOSE，因此任何沒有明確 Release 的結束路徑
    // （含例外）在 Job 控制代碼關閉時都會終止 Job 內的所有程序。
    private sealed class ProcessJob : IDisposable {
        private const uint JobObjectLimitKillOnJobClose = 0x2000;
        private const int JobObjectExtendedLimitInformationClass = 9;
        private IntPtr handle;

        private ProcessJob(IntPtr handle) {
            this.handle = handle;
        }

        public static ProcessJob? TryCreate() {
            IntPtr created = CreateJobObjectW(IntPtr.Zero, null);
            if (created == IntPtr.Zero) {
                return null;
            }

            ProcessJob job = new(created);
            if (!job.SetKillOnClose(true)) {
                job.Dispose();
                return null;
            }

            return job;
        }

        public bool TryAssign(Process process) {
            return handle != IntPtr.Zero && AssignProcessToJobObject(handle, process.Handle);
        }

        public void Terminate() {
            if (handle != IntPtr.Zero) {
                TerminateJobObject(handle, 1);
            }
        }

        // 取消 KILL_ON_JOB_CLOSE，使關閉控制代碼時不再終止 Job 內仍存活的程序。
        public void Release() {
            SetKillOnClose(false);
        }

        public void Dispose() {
            if (handle != IntPtr.Zero) {
                CloseHandle(handle);
                handle = IntPtr.Zero;
            }
        }

        private bool SetKillOnClose(bool enabled) {
            JobObjectExtendedLimitInformation information = new();
            information.BasicLimitInformation.LimitFlags = enabled ? JobObjectLimitKillOnJobClose : 0;
            int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try {
                Marshal.StructureToPtr(information, buffer, false);
                return SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, buffer, (uint)size);
            } finally {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }
    }
}
