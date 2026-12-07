using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.UiTests;

/// <summary>
/// 驗證 <see cref="AgyUsageReference" /> 在 agy 結束後讀取逾時或行程逾時時，終止 agy 與它的所有後代，
/// 且不波及無關程序。
/// </summary>
[TestFixture]
public sealed class AgyUsageReferenceTests {
    // 子程序與對照程序的存活時間，須長於下列逾時加上逾時後的檢查時間，檢查時它們才仍在執行。
    private const int SleepSeconds = 120;
    private const string ChildScriptName = "child.ps1";
    private const string MiddleScriptName = "middle.ps1";

    // 受測的逾時須容納 PowerShell 子程序冷啟動並寫出識別碼的時間，CI runner 上的冷啟動可能長達數秒以上。
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);

    // 只需長於 agy.cmd 本身的執行時間（以 start /b 啟動子程序後立即結束），結果才由之後的讀取逾時決定。
    private static readonly TimeSpan OuterProcessTimeout = TimeSpan.FromSeconds(90);

    private string workPath = null!;
    private Process? bystander;

    [SetUp]
    public void SetUp() {
        workPath = Path.Combine(Path.GetTempPath(), "AiAccountManagerUiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workPath);
        File.WriteAllText(
            Path.Combine(workPath, ChildScriptName),
            $$"""
            param([string]$PidPath, [int]$ParentId = 0, [string]$OrphanPath = '')
            $self = Get-Process -Id $PID
            Set-Content -Path $PidPath -Value "$PID,$($self.StartTime.ToUniversalTime().Ticks)"
            if ($ParentId -ne 0) {
                # 等到父程序結束才記錄，確認此程序是在父程序已先結束的狀態下仍存活。
                while (Get-Process -Id $ParentId -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 100 }
                Set-Content -Path $OrphanPath -Value 'ok'
            }

            Start-Sleep -Seconds {{SleepSeconds}}
            """,
            new UTF8Encoding(false)
        );
        File.WriteAllText(
            Path.Combine(workPath, MiddleScriptName),
            """
            param([string]$ChildScript, [string]$PidPath, [string]$OrphanPath)
            Start-Process -FilePath powershell -NoNewWindow -ArgumentList @(
                '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
                '-File', "`"$ChildScript`"", '-PidPath', "`"$PidPath`"",
                '-ParentId', $PID, '-OrphanPath', "`"$OrphanPath`""
            )
            """,
            new UTF8Encoding(false)
        );
    }

    [TearDown]
    public void TearDown() {
        try {
            // 受測程式未能終止的測試子程序不得在測試結束後繼續執行，依記錄的識別碼與啟動時間核對後終止。
            foreach (string pidFile in Directory.GetFiles(workPath, "*.pid")) {
                if (TryReadRecorded(pidFile, out RecordedProcess recorded)) {
                    KillIfSame(recorded);
                }
            }

            if (bystander is not null) {
                try {
                    if (!bystander.HasExited) {
                        bystander.Kill(entireProcessTree: true);
                        bystander.WaitForExit(TimeSpan.FromSeconds(5));
                    }
                } catch (InvalidOperationException) {
                    // 對照程序已自行結束。
                } catch (Win32Exception) when (HasExited(bystander)) {
                    // 終止程序樹時程序剛好結束；仍在執行時不略過，讓清理失敗出現在測試結果。
                }

                bystander.Dispose();
                bystander = null;
            }
        } finally {
            // 終止步驟失敗時仍嘗試刪除工作目錄。
            try {
                if (Directory.Exists(workPath)) {
                    Directory.Delete(workPath, recursive: true);
                }
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                // 刪除失敗不拋出，避免遮蔽前面終止步驟的例外；改寫入測試輸出，留下殘留目錄與原因。
                TestContext.Progress.WriteLine($"未能刪除測試工作目錄 {workPath}：{exception.Message}");
            }
        }
    }

    [Test]
    public async Task TryRun_ExitedAgyLeavesChildHoldingPipe_KillsOnlyItsDescendants() {
        string pidPath = Path.Combine(workPath, "child.pid");
        string script = CreateScript(
            // start /b 啟動的子程序繼承輸出管線，agy（cmd）結束後管線仍未關閉。
            $"start \"\" /b {ChildCommand(pidPath)}",
            "exit /b 0"
        );
        bystander = StartBystander();

        bool succeeded = AgyUsageReference.TryRun(
            script,
            OuterProcessTimeout,
            StartupTimeout,
            out string output,
            out string failure
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(succeeded, Is.False);
            Assert.That(failure, Is.EqualTo("agy 結束後讀取輸出逾時。"));
            Assert.That(File.Exists(pidPath), Is.True, "子程序應已啟動並寫入識別碼。");
        }

        Assert.That(await WaitForExitAsync(ReadRecorded(pidPath)), Is.True, "agy 衍生且仍存活的子程序應已終止。");
        Assert.That(bystander.HasExited, Is.False, "與 agy 無關的程序不得被終止。");
    }

    [Test]
    public async Task TryRun_ExitedAgyAndIntermediateChildLeaveGrandchildHoldingPipe_KillsGrandchild() {
        string pidPath = Path.Combine(workPath, "grandchild.pid");
        string orphanPath = Path.Combine(workPath, "orphan.txt");
        string script = CreateScript(
            // agy 啟動中間子程序後結束；中間子程序啟動孫程序後也結束，孫程序繼承輸出管線並持續存活。
            $"start \"\" /b powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(workPath, MiddleScriptName)}\" "
                + $"-ChildScript \"{Path.Combine(workPath, ChildScriptName)}\" -PidPath \"{pidPath}\" -OrphanPath \"{orphanPath}\"",
            "exit /b 0"
        );
        bystander = StartBystander();

        bool succeeded = AgyUsageReference.TryRun(
            script,
            OuterProcessTimeout,
            StartupTimeout,
            out string output,
            out string failure
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(succeeded, Is.False);
            Assert.That(failure, Is.EqualTo("agy 結束後讀取輸出逾時。"));
            Assert.That(File.Exists(pidPath), Is.True, "孫程序應已啟動並寫入識別碼。");
            Assert.That(File.Exists(orphanPath), Is.True, "孫程序應是在父程序已結束的狀態下仍存活。");
        }

        Assert.That(await WaitForExitAsync(ReadRecorded(pidPath)), Is.True, "父程序已結束的孫程序也應被終止。");
        Assert.That(bystander.HasExited, Is.False, "與 agy 無關的程序不得被終止。");
    }

    [Test]
    public async Task TryRun_AgyExceedsProcessTimeout_KillsProcessTreeAndKeepsUnrelatedProcess() {
        string pidPath = Path.Combine(workPath, "child.pid");
        string script = CreateScript(
            ChildCommand(pidPath),
            "exit /b 0"
        );
        bystander = StartBystander();

        bool succeeded = AgyUsageReference.TryRun(
            script,
            StartupTimeout,
            StartupTimeout,
            out string output,
            out string failure
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(succeeded, Is.False);
            Assert.That(failure, Does.Contain("內未完成"));
            Assert.That(File.Exists(pidPath), Is.True, "子程序應已啟動並寫入識別碼。");
        }

        Assert.That(await WaitForExitAsync(ReadRecorded(pidPath)), Is.True, "行程逾時後整個程序樹應已終止。");
        Assert.That(bystander.HasExited, Is.False, "與 agy 無關的程序不得被終止。");
    }

    private string ChildCommand(string pidPath) {
        return $"powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(workPath, ChildScriptName)}\" -PidPath \"{pidPath}\"";
    }

    private string CreateScript(params string[] lines) {
        string path = Path.Combine(workPath, "agy.cmd");
        File.WriteAllText(path, "@echo off\r\n" + string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
        return path;
    }

    // 與 agy 無關的長時間程序，用來確認終止動作沒有波及無關程序。
    private static Process StartBystander() {
        ProcessStartInfo startInfo = new("powershell.exe") {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(string.Create(CultureInfo.InvariantCulture, $"Start-Sleep -Seconds {SleepSeconds}"));
        return Process.Start(startInfo) ?? throw new InvalidOperationException("無法啟動對照程序。");
    }

    private static RecordedProcess ReadRecorded(string pidPath) {
        return TryReadRecorded(pidPath, out RecordedProcess recorded)
            ? recorded
            : throw new InvalidOperationException($"無法讀取子程序記錄：{pidPath}");
    }

    private static bool TryReadRecorded(string pidPath, out RecordedProcess recorded) {
        recorded = default;
        string[] parts;
        try {
            parts = File.ReadAllText(pidPath).Trim().Split(',');
        } catch (IOException) {
            return false;
        }

        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long startTicks)
        ) {
            return false;
        }

        recorded = new RecordedProcess(id, startTicks);
        return true;
    }

    // 識別碼可能被重用，因此以啟動時間確認仍是記錄的同一個程序。
    private static bool TryOpen(RecordedProcess recorded, out Process process) {
        process = null!;
        try {
            Process candidate = Process.GetProcessById(recorded.Id);
            if (candidate.HasExited || candidate.StartTime.ToUniversalTime().Ticks != recorded.StartTicks) {
                candidate.Dispose();
                return false;
            }

            process = candidate;
            return true;
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return false;
        }
    }

    private static void KillIfSame(RecordedProcess recorded) {
        if (!TryOpen(recorded, out Process process)) {
            return;
        }

        using (process) {
            try {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(5));
            } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) {
                // 程序已在核對後結束。
            }
        }
    }

    private static bool HasExited(Process process) {
        try {
            return process.HasExited;
        } catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) {
            return false;
        }
    }

    private static async Task<bool> WaitForExitAsync(RecordedProcess recorded) {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline) {
            if (!TryOpen(recorded, out Process process)) {
                return true;
            }

            process.Dispose();
            await Task.Delay(100);
        }

        return false;
    }

    private readonly record struct RecordedProcess(int Id, long StartTicks);
}
