using System.Diagnostics;
using System.Text;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Windows.Agy;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Agy;

[TestFixture]
public sealed class WindowsAgyUsageClientTests {
    private string workPath = null!;

    [SetUp]
    public void SetUp() {
        workPath = Path.Combine(Path.GetTempPath(), "AiAccountManagerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workPath);
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(workPath)) {
            Directory.Delete(workPath, recursive: true);
        }
    }

    [Test]
    public async Task QueryAsync_ExitCodeZero_ReturnsSuccessWithFullOutput() {
        string expected = AgyTestData.ReadFixture("usage-success.json");
        string fixturePath = Path.Combine(workPath, "usage.json");
        await File.WriteAllTextAsync(fixturePath, expected);
        // 腳本同時驗證引數，確認 client 只傳 usage 與 --json。
        string script = CreateScript(
            "if not \"%~1\"==\"usage\" exit /b 3",
            "if not \"%~2\"==\"--json\" exit /b 4",
            "if not \"%~3\"==\"\" exit /b 5",
            $"type \"{fixturePath}\"",
            "exit /b 0"
        );
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Success));
            Assert.That(result.Output, Is.EqualTo(expected));
        }
    }

    [Test]
    public async Task QueryAsync_NonZeroExitCode_ReturnsFailedWithoutOutput() {
        string script = CreateScript("echo partial output", "exit /b 1");
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Failed));
            Assert.That(result.Output, Is.Null);
        }
    }

    [Test]
    public async Task QueryAsync_LargeStderr_DoesNotBlockChild() {
        string noisePath = Path.Combine(workPath, "noise.txt");
        await File.WriteAllTextAsync(noisePath, new string('e', 300 * 1024));
        string script = CreateScript(
            $"type \"{noisePath}\" 1>&2",
            "echo {\"status\":\"SUCCESS\"}",
            "exit /b 0"
        );
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Success));
            Assert.That(result.Output, Does.Contain("SUCCESS"));
        }
    }

    [Test]
    public async Task QueryAsync_OutputOverOneMebibyte_ReturnsFailed() {
        string bigPath = Path.Combine(workPath, "big.txt");
        await File.WriteAllTextAsync(bigPath, new string('x', 1024 * 1024 + 4096));
        string script = CreateScript($"type \"{bigPath}\"", "exit /b 0");
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Failed));
            Assert.That(result.Output, Is.Null);
        }
    }

    [Test]
    public async Task QueryAsync_ExceedsTimeout_ReturnsTimedOutAndKillsProcessTree() {
        string pidPath = Path.Combine(workPath, "child.pid");
        string script = CreateSleepingScript(pidPath);
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(4));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
            Assert.That(result.Output, Is.Null);
            Assert.That(File.Exists(pidPath), Is.True, "子程序應已啟動並寫入識別碼。");
        }

        int childPid = int.Parse((await File.ReadAllTextAsync(pidPath)).Trim());
        Assert.That(await WaitForExitAsync(childPid), Is.True, "逾時後整個程序樹應已終止。");
    }

    [Test]
    public async Task QueryAsync_CallerCancels_ThrowsAndKillsProcessTree() {
        string pidPath = Path.Combine(workPath, "child.pid");
        string script = CreateSleepingScript(pidPath);
        WindowsAgyUsageClient client = new(new AgyTestLocator(script), TimeSpan.FromSeconds(60));
        using CancellationTokenSource cancellation = new();

        Task<AgyUsageResult> query = client.QueryAsync(cancellation.Token);
        await WaitForFileAsync(pidPath);
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(() => query);
        int childPid = int.Parse((await File.ReadAllTextAsync(pidPath)).Trim());
        Assert.That(await WaitForExitAsync(childPid), Is.True);
    }

    [Test]
    public async Task QueryAsync_LocatorReturnsNull_ReturnsNotInstalled() {
        WindowsAgyUsageClient client = new(new AgyTestLocator(null), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.NotInstalled));
            Assert.That(result.Output, Is.Null);
        }
    }

    [Test]
    public async Task QueryAsync_LocatedFileDoesNotExist_ReturnsNotInstalled() {
        string missing = Path.Combine(workPath, "missing", "agy.exe");
        WindowsAgyUsageClient client = new(new AgyTestLocator(missing), TimeSpan.FromSeconds(30));

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.NotInstalled));
    }

    [Test]
    public async Task QueryAsync_LocatorBlocksPastTimeout_ReturnsTimedOut() {
        using BlockingCall locator = new();
        WindowsAgyUsageClient client = new(locator, TimeSpan.FromMilliseconds(500));
        Stopwatch stopwatch = Stopwatch.StartNew();

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
            Assert.That(result.Output, Is.Null);
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "定位阻塞時查詢仍應在逾時預算內返回。");
            Assert.That(locator.WaitUntilEntered(TimeSpan.FromSeconds(10)), Is.True, "定位器應已被呼叫。");
        }
    }

    [Test]
    public async Task QueryAsync_LocatorBlocksAndCallerCancels_ThrowsOperationCanceled() {
        using BlockingCall locator = new();
        WindowsAgyUsageClient client = new(locator, TimeSpan.FromSeconds(60));
        using CancellationTokenSource cancellation = new();

        Task<AgyUsageResult> query = client.QueryAsync(cancellation.Token);
        Assert.That(locator.WaitUntilEntered(TimeSpan.FromSeconds(10)), Is.True, "定位器應已被呼叫。");
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await query.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task QueryAsync_FileExistsCheckBlocksPastTimeout_ReturnsTimedOut() {
        string missing = Path.Combine(workPath, "missing", "agy.exe");
        using BlockingCall blocking = new();
        WindowsAgyUsageClient client = new(new AgyTestLocator(missing), TimeSpan.FromMilliseconds(500), blocking.FileExists);
        Stopwatch stopwatch = Stopwatch.StartNew();

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
            Assert.That(result.Output, Is.Null);
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "檔案存在檢查阻塞時查詢仍應在逾時預算內返回。");
            Assert.That(blocking.WaitUntilEntered(TimeSpan.FromSeconds(10)), Is.True, "檔案存在檢查應已被呼叫。");
        }
    }

    [Test]
    public async Task QueryAsync_FileExistsCheckBlocksAndCallerCancels_ThrowsOperationCanceled() {
        string missing = Path.Combine(workPath, "missing", "agy.exe");
        using BlockingCall blocking = new();
        WindowsAgyUsageClient client = new(new AgyTestLocator(missing), TimeSpan.FromSeconds(60), blocking.FileExists);
        using CancellationTokenSource cancellation = new();

        Task<AgyUsageResult> query = client.QueryAsync(cancellation.Token);
        Assert.That(blocking.WaitUntilEntered(TimeSpan.FromSeconds(10)), Is.True, "檔案存在檢查應已被呼叫。");
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await query.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task QueryAsync_LocatorStalled_ReusesPendingLocateAndLocatesAgainAfterRelease() {
        using StallingLocator locator = new();
        WindowsAgyUsageClient client = new(locator, TimeSpan.FromMilliseconds(500));

        AgyUsageResult first = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        AgyUsageResult second = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        int callsWhileStalled = locator.CallCount;
        locator.Release();

        // 放行後被卡住的定位工作要稍後才結束；結束之前的查詢仍共用它，因此重複查詢到定位被重新呼叫為止。
        AgyUsageResult afterRelease;
        Stopwatch stopwatch = Stopwatch.StartNew();
        do {
            afterRelease = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
            if (locator.CallCount > callsWhileStalled) {
                break;
            }

            await Task.Delay(50);
        } while (stopwatch.Elapsed < TimeSpan.FromSeconds(10));

        int callsAfterRelease = locator.CallCount;

        using (Assert.EnterMultipleScope()) {
            Assert.That(first.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
            Assert.That(second.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
            Assert.That(callsWhileStalled, Is.EqualTo(1), "定位卡住時第二次查詢應等待同一個定位工作，不另開執行緒。");
            Assert.That(afterRelease.Outcome, Is.EqualTo(AgyUsageOutcome.NotInstalled), "放行後下一次查詢應能正常定位。");
            Assert.That(callsAfterRelease, Is.GreaterThan(callsWhileStalled), "放行後定位工作已完成，下一次查詢應重新定位，不留用已完成的 Task。");
        }
    }

    [Test]
    public async Task QueryAsync_Success_DisposesStandardStreamsAfterReadsFinish() {
        string expected = AgyTestData.ReadFixture("usage-success.json");
        string fixturePath = Path.Combine(workPath, "usage.json");
        await File.WriteAllTextAsync(fixturePath, expected);
        string script = CreateScript($"type \"{fixturePath}\"", "exit /b 0");
        StreamObserver observer = new();
        WindowsAgyUsageClient client = new(
            new AgyTestLocator(script),
            TimeSpan.FromSeconds(30),
            File.Exists,
            observer.Wrap
        );

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Success));
        observer.AssertBothDisposedAfterReadsFinished();
    }

    [Test]
    public async Task QueryAsync_ExceedsTimeout_DisposesStandardStreamsAfterReadsFinish() {
        string pidPath = Path.Combine(workPath, "child.pid");
        StreamObserver observer = new();
        WindowsAgyUsageClient client = new(
            new AgyTestLocator(CreateSleepingScript(pidPath)),
            TimeSpan.FromSeconds(4),
            File.Exists,
            observer.Wrap
        );

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.TimedOut));
        observer.AssertBothDisposedAfterReadsFinished();
    }

    [Test]
    public async Task QueryAsync_ReadThrowsNonCancellationException_ReturnsFailedKillsProcessTreeAndReleasesStreams() {
        string pidPath = Path.Combine(workPath, "child.pid");
        StreamObserver observer = new() {
            // 子程序已啟動並寫入識別碼後，標準輸出的讀取才拋出非取消例外。
            OutputReadFailure = async () => {
                Assert.That(await WaitForFileOrTimeoutAsync(pidPath, TimeSpan.FromSeconds(30)), Is.True);
                throw new IOException("injected read failure");
            }
        };
        WindowsAgyUsageClient client = new(
            new AgyTestLocator(CreateSleepingScript(pidPath)),
            TimeSpan.FromSeconds(60),
            File.Exists,
            observer.Wrap
        );

        AgyUsageResult result = await client.QueryAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        using (Assert.EnterMultipleScope()) {
            Assert.That(result.Outcome, Is.EqualTo(AgyUsageOutcome.Failed));
            Assert.That(result.Output, Is.Null);
            Assert.That(File.Exists(pidPath), Is.True, "子程序應已啟動並寫入識別碼。");
        }

        int childPid = int.Parse((await File.ReadAllTextAsync(pidPath)).Trim());
        Assert.That(await WaitForExitAsync(childPid), Is.True, "讀取例外後整個程序樹應已終止。");
        observer.AssertBothDisposedAfterReadsFinished();
    }

    private string CreateScript(params string[] lines) {
        string path = Path.Combine(workPath, "agy.cmd");
        string content = "@echo off\r\n" + string.Join("\r\n", lines) + "\r\n";
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private string CreateSleepingScript(string pidPath) {
        return CreateScript(
            $"powershell -NoProfile -NonInteractive -Command \"Set-Content -Path '{pidPath}' -Value $PID; Start-Sleep -Seconds 60\"",
            "exit /b 0"
        );
    }

    private static async Task WaitForFileAsync(string path) {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline) {
            if (File.Exists(path) && new FileInfo(path).Length > 0) {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("等待子程序寫入識別碼逾時。");
    }

    private static async Task<bool> WaitForFileOrTimeoutAsync(string path, TimeSpan timeout) {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline) {
            if (File.Exists(path) && new FileInfo(path).Length > 0) {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private static async Task<bool> WaitForExitAsync(int processId) {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline) {
            try {
                using Process process = Process.GetProcessById(processId);
                if (process.HasExited) {
                    return true;
                }
            } catch (ArgumentException) {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    // 替換子程序的標準輸出與標準錯誤串流，記錄釋放時是否仍有讀取進行中；標準輸出可指定讀取時先執行並拋出例外的動作。
    private sealed class StreamObserver {
        public Func<Task>? OutputReadFailure { get; init; }

        public ObservedStream? Output { get; private set; }

        public ObservedStream? Error { get; private set; }

        public Stream Wrap(WindowsAgyUsageClient.StandardStreamKind kind, Stream inner) {
            if (kind == WindowsAgyUsageClient.StandardStreamKind.Output) {
                Output = new ObservedStream(inner, OutputReadFailure);
                return Output;
            }

            Error = new ObservedStream(inner, null);
            return Error;
        }

        public void AssertBothDisposedAfterReadsFinished() {
            Assert.That(Output, Is.Not.Null);
            Assert.That(Error, Is.Not.Null);
            using (Assert.EnterMultipleScope()) {
                Assert.That(Output!.IsDisposed, Is.True, "標準輸出串流應已釋放。");
                Assert.That(Error!.IsDisposed, Is.True, "標準錯誤串流應已釋放。");
                Assert.That(Output.DisposedWhileReading, Is.False, "釋放標準輸出串流時不應有進行中的讀取。");
                Assert.That(Error.DisposedWhileReading, Is.False, "釋放標準錯誤串流時不應有進行中的讀取。");
                Assert.That(Output.ActiveReads, Is.Zero, "標準輸出的讀取工作應已結束。");
                Assert.That(Error.ActiveReads, Is.Zero, "標準錯誤的讀取工作應已結束。");
            }
        }
    }

    private sealed class ObservedStream : Stream {
        private readonly Stream inner;
        private readonly Func<Task>? failure;
        private int activeReads;

        public ObservedStream(Stream inner, Func<Task>? failure) {
            this.inner = inner;
            this.failure = failure;
        }

        public bool IsDisposed { get; private set; }

        public bool DisposedWhileReading { get; private set; }

        public int ActiveReads => Volatile.Read(ref activeReads);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref activeReads);
            try {
                if (failure is not null) {
                    await failure();
                }

                return await inner.ReadAsync(buffer, cancellationToken);
            } finally {
                Interlocked.Decrement(ref activeReads);
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override void Flush() {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing) {
            if (disposing) {
                DisposedWhileReading |= ActiveReads > 0;
                IsDisposed = true;
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    // 第一次定位卡住直到放行，之後的定位立即回傳 null；記錄定位被呼叫的次數。
    private sealed class StallingLocator : IAgyExecutableLocator, IDisposable {
        private readonly ManualResetEventSlim entered = new(false);
        private readonly ManualResetEventSlim gate = new(false);
        private readonly ManualResetEventSlim finished = new(false);
        private int callCount;

        public int CallCount => Volatile.Read(ref callCount);

        public string? Locate() {
            if (Interlocked.Increment(ref callCount) > 1) {
                return null;
            }

            entered.Set();
            try {
                gate.Wait(TimeSpan.FromSeconds(60));
            } finally {
                finished.Set();
            }

            return null;
        }

        public void Release() => gate.Set();

        public void Dispose() {
            gate.Set();
            if (entered.IsSet) {
                finished.Wait(TimeSpan.FromSeconds(10));
            }

            entered.Dispose();
            gate.Dispose();
            finished.Dispose();
        }
    }

    // 模擬 PATH 含離線網路路徑而長時間不返回的定位或檔案存在檢查；釋放時放行並等待呼叫執行緒離開，避免留下卡住的執行緒。
    private sealed class BlockingCall : IAgyExecutableLocator, IDisposable {
        private readonly ManualResetEventSlim entered = new(false);
        private readonly ManualResetEventSlim gate = new(false);
        private readonly ManualResetEventSlim finished = new(false);

        public string? Locate() {
            Block();
            return null;
        }

        public bool FileExists(string path) {
            Block();
            return false;
        }

        public bool WaitUntilEntered(TimeSpan timeout) => entered.Wait(timeout);

        public void Dispose() {
            gate.Set();
            if (entered.IsSet) {
                finished.Wait(TimeSpan.FromSeconds(10));
            }

            entered.Dispose();
            gate.Dispose();
            finished.Dispose();
        }

        private void Block() {
            entered.Set();
            try {
                gate.Wait(TimeSpan.FromSeconds(60));
            } finally {
                finished.Set();
            }
        }
    }
}
