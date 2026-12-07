using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using CloudyWing.AiAccountManager.Application.Agy;

namespace CloudyWing.AiAccountManager.Windows.Agy;

/// <summary>
/// 以子程序執行 <c>agy usage --json</c>，並限制執行時間與輸出大小。
/// </summary>
public sealed class WindowsAgyUsageClient : IAgyUsageClient {
    private const int MaximumOutputBytes = 1024 * 1024;
    // 小於更新套用的等待上限（30 秒），查詢不會讓更新套用等到逾時。
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);
    private readonly IAgyExecutableLocator locator;
    private readonly TimeSpan timeout;
    private readonly Func<string, bool> fileExists;
    private readonly Func<StandardStreamKind, Stream, Stream> wrapStream;
    private readonly Lock locateLock = new();
    private Task<string?>? locateTask;

    /// <summary>
    /// 建立 agy 額度查詢 client。
    /// </summary>
    /// <param name="locator">定位 agy 可執行檔的定位器。</param>
    public WindowsAgyUsageClient(IAgyExecutableLocator locator)
        : this(locator, DefaultTimeout) {
    }

    internal WindowsAgyUsageClient(IAgyExecutableLocator locator, TimeSpan timeout)
        : this(locator, timeout, File.Exists) {
    }

    internal WindowsAgyUsageClient(IAgyExecutableLocator locator, TimeSpan timeout, Func<string, bool> fileExists)
        : this(locator, timeout, fileExists, static (_, stream) => stream) {
    }

    // wrapStream 讓測試替換子程序的標準輸出與標準錯誤串流，以觸發讀取例外並觀察釋放；正式執行不改變串流。
    internal WindowsAgyUsageClient(
        IAgyExecutableLocator locator,
        TimeSpan timeout,
        Func<string, bool> fileExists,
        Func<StandardStreamKind, Stream, Stream> wrapStream
    ) {
        this.locator = locator;
        this.timeout = timeout;
        this.fileExists = fileExists;
        this.wrapStream = wrapStream;
    }

    /// <inheritdoc />
    public async Task<AgyUsageResult> QueryAsync(CancellationToken cancellationToken) {
        // 逾時預算從定位開始計算。PATH 含離線網路路徑時，檔案存在檢查可能長時間不返回，
        // 因此定位與啟動失敗後的檔案存在檢查都與子程序共用同一組逾時與呼叫端取消。
        using CancellationTokenSource timeoutCancellation = new(timeout);
        using CancellationTokenSource linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutCancellation.Token
        );

        string? executablePath;
        try {
            // 阻塞中的同步定位無法中斷，逾時或取消後由背景執行緒自行結束，查詢不再等待它。
            executablePath = await GetLocateTask().WaitAsync(linkedCancellation.Token);
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return new AgyUsageResult(AgyUsageOutcome.TimedOut, null);
        }

        if (executablePath is null) {
            return new AgyUsageResult(AgyUsageOutcome.NotInstalled, null);
        }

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

        using Process process = new() { StartInfo = startInfo };
        try {
            if (!process.Start()) {
                return new AgyUsageResult(AgyUsageOutcome.Failed, null);
            }
        } catch (Win32Exception) {
            bool exists;
            try {
                exists = await Task.Run(() => fileExists(executablePath)).WaitAsync(linkedCancellation.Token);
            } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                return new AgyUsageResult(AgyUsageOutcome.TimedOut, null);
            }

            return new AgyUsageResult(exists ? AgyUsageOutcome.Failed : AgyUsageOutcome.NotInstalled, null);
        }

        // 直接取得的串流不會由 Process.Close 釋放，查詢結束時（成功、失敗、逾時或取消）由這裡確定性釋放。
        // 宣告順序決定釋放順序，兩個讀取工作都在離開前結算，釋放時不會有進行中的讀取。
        using Stream outputStream = wrapStream(StandardStreamKind.Output, process.StandardOutput.BaseStream);
        using Stream errorStream = wrapStream(StandardStreamKind.Error, process.StandardError.BaseStream);
        Task<byte[]?>? outputTask = null;
        Task? errorTask = null;

        try {
            process.StandardInput.Close();
            outputTask = ReadLimitedAsync(outputStream, linkedCancellation.Token);
            // stderr 只排空不使用，避免子程序因管線寫滿而阻塞。
            errorTask = errorStream.CopyToAsync(Stream.Null, linkedCancellation.Token);

            byte[]? output = await outputTask;
            if (output is null) {
                TryKill(process);
                await SettleAsync(errorTask);
                return new AgyUsageResult(AgyUsageOutcome.Failed, null);
            }

            await process.WaitForExitAsync(linkedCancellation.Token);
            await errorTask;
            return process.ExitCode == 0
                ? new AgyUsageResult(AgyUsageOutcome.Success, new UTF8Encoding(false).GetString(output))
                : new AgyUsageResult(AgyUsageOutcome.Failed, null);
        } catch (OperationCanceledException) {
            await TerminateAsync(process, outputTask, errorTask);
            if (cancellationToken.IsCancellationRequested) {
                throw;
            }

            return new AgyUsageResult(AgyUsageOutcome.TimedOut, null);
        } catch (Exception) {
            // 讀取或等待發生非取消的例外時，仍須終止程序樹，否則根程序會在 Process 釋放後繼續執行。
            await TerminateAsync(process, outputTask, errorTask);
            return new AgyUsageResult(AgyUsageOutcome.Failed, null);
        }
    }

    // 同一時間最多一個進行中的定位工作；前一次定位尚未完成時，新的查詢等待同一個工作，不再另開執行緒。
    // 定位完成後下一次查詢重新定位，不快取結果，使事後安裝的 agy 可被找到。
    private Task<string?> GetLocateTask() {
        lock (locateLock) {
            if (locateTask is null || locateTask.IsCompleted) {
                locateTask = Task.Run(locator.Locate);
            }

            return locateTask;
        }
    }

    private static async Task TerminateAsync(Process process, Task? outputTask, Task? errorTask) {
        TryKill(process);
        await SettleAsync(outputTask);
        await SettleAsync(errorTask);
    }

    private static async Task<byte[]?> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken) {
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        while (true) {
            int read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0) {
                return buffer.ToArray();
            }

            if (buffer.Length + read > MaximumOutputBytes) {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }
    }

    private static void TryKill(Process process) {
        try {
            process.Kill(entireProcessTree: true);
        } catch (InvalidOperationException) {
            // 程序已結束。
        } catch (Win32Exception) {
            // 程序正在結束，無法再終止。
        }
    }

    private static async Task SettleAsync(Task? task) {
        if (task is null) {
            return;
        }

        try {
            await task;
        } catch (Exception) {
            // 程序已終止，讀取工作的結果不再使用。
        }
    }

    internal enum StandardStreamKind {
        Output,
        Error
    }
}
