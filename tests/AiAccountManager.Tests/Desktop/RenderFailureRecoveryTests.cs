using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using CloudyWing.AiAccountManager.Desktop;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class RenderFailureRecoveryTests {
    private const string ZombieSite = "System.Windows.Media.MediaContext.NotifyPartitionIsZombie";
    private const string ExecutablePath = @"C:\Apps\CloudyWing.AiAccountManager.Desktop.exe";
    private const int ProcessId = 4242;

    private string tempDirectory = "";

    [SetUp]
    public void SetUp() {
        tempDirectory = Path.Combine(Path.GetTempPath(), "render-failure-tests-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown() {
        if (Directory.Exists(tempDirectory)) {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    // 例外分類

    [Test]
    public void IsRenderFailure_ComExceptionWithRenderThreadHResult_ReturnsTrue() {
        COMException exception = new("render thread failed", RenderFailureRecovery.RenderThreadFailureHResult);

        Assert.That(RenderFailureRecovery.IsRenderFailure(exception), Is.True);
    }

    [Test]
    public void IsRenderFailure_RenderThreadHResultInInnerException_ReturnsTrue() {
        Exception exception = new InvalidOperationException(
            "wrapper",
            new COMException("inner", RenderFailureRecovery.RenderThreadFailureHResult)
        );

        Assert.That(RenderFailureRecovery.IsRenderFailure(exception), Is.True);
    }

    [TestCase(typeof(InvalidOperationException))]
    [TestCase(typeof(OutOfMemoryException))]
    public void IsRenderFailure_ThrownByZombieNotification_ReturnsTrue(Type exceptionType) {
        Exception exception = (Exception)Activator.CreateInstance(exceptionType)!;

        bool result = RenderFailureRecovery.IsRenderFailure(
            exception,
            candidate => ReferenceEquals(candidate, exception) ? ZombieSite : null
        );

        Assert.That(result, Is.True);
    }

    [Test]
    public void IsRenderFailure_ArgumentExceptionWithOtherHResult_ReturnsFalse() {
        ArgumentException exception = new("invalid", "value");

        using (Assert.EnterMultipleScope()) {
            Assert.That(exception.HResult, Is.EqualTo(unchecked((int)0x80070057)));
            Assert.That(RenderFailureRecovery.IsRenderFailure(exception), Is.False);
        }
    }

    [Test]
    public void IsRenderFailure_ComExceptionWithDifferentHResult_ReturnsFalse() {
        COMException exception = new("device lost", unchecked((int)0x887A0005));

        Assert.That(RenderFailureRecovery.IsRenderFailure(exception), Is.False);
    }

    [Test]
    public void IsRenderFailure_OtherThrowSite_ReturnsFalse() {
        InvalidOperationException exception = new("other");

        bool result = RenderFailureRecovery.IsRenderFailure(exception, _ => "System.Windows.Media.MediaContext.Render");

        Assert.That(result, Is.False);
    }

    // 啟動參數

    [Test]
    public void BuildRestartArguments_KeepsOriginalOptionsAndAddsRestartAfter() {
        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            ["--data-root", @"D:\My Data\root"],
            ProcessId,
            startMinimized: false,
            _ => false
        );

        Assert.That(result, Is.EqualTo(new[] { "--data-root", @"D:\My Data\root", "--restart-after", "4242" }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BuildRestartArguments_StartMinimizedFollowsLastKnownState(bool startMinimized) {
        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            ["--start-minimized"],
            ProcessId,
            startMinimized,
            _ => false
        );

        Assert.That(result.Contains("--start-minimized"), Is.EqualTo(startMinimized));
    }

    [Test]
    public void BuildRestartArguments_RenamesRenderProbePath() {
        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            ["--data-root", @"D:\data", "--startup-render-probe", @"D:\run\probe.jsonl"],
            ProcessId,
            startMinimized: false,
            _ => false
        );

        Assert.That(
            result,
            Is.EqualTo(new[] {
                "--data-root", @"D:\data",
                "--startup-render-probe", @"D:\run\probe.jsonl.restart-4242",
                "--restart-after", "4242"
            })
        );
    }

    [Test]
    public void BuildRestartArguments_ProbePathAlreadyExists_UsesUnusedPath() {
        HashSet<string> existing = [@"D:\run\probe.jsonl.restart-4242", @"D:\run\probe.jsonl.restart-4242-1"];

        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            ["--startup-render-probe", @"D:\run\probe.jsonl"],
            ProcessId,
            startMinimized: false,
            existing.Contains
        );

        Assert.That(result[1], Is.EqualTo(@"D:\run\probe.jsonl.restart-4242-2"));
    }

    [Test]
    public void BuildRestartArguments_AfterPreviousRestart_ReplacesRestartAfterAndProbeSuffix() {
        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            ["--restart-after", "111", "--startup-render-probe", @"D:\run\probe.jsonl.restart-111"],
            ProcessId,
            startMinimized: false,
            _ => false
        );

        Assert.That(
            result,
            Is.EqualTo(new[] {
                "--startup-render-probe", @"D:\run\probe.jsonl.restart-4242",
                "--restart-after", "4242"
            })
        );
    }

    [Test]
    public void ResolvePathOptions_RelativePaths_ResolvesAgainstBaseDirectory() {
        IReadOnlyList<string> result = RenderFailureRecovery.ResolvePathOptions(
            ["--data-root", "data", "--startup-render-probe", @"..\run\probe.jsonl", "--start-minimized"],
            @"D:\start"
        );

        Assert.That(
            result,
            Is.EqualTo(new[] {
                "--data-root", @"D:\start\data",
                "--startup-render-probe", @"D:\run\probe.jsonl",
                "--start-minimized"
            })
        );
    }

    [Test]
    public void ResolvePathOptions_FullPaths_KeepsThem() {
        IReadOnlyList<string> result = RenderFailureRecovery.ResolvePathOptions(
            ["--data-root", @"E:\other\data"],
            @"D:\start"
        );

        Assert.That(result, Is.EqualTo(new[] { "--data-root", @"E:\other\data" }));
    }

    [TestCase("--data-root")]
    [TestCase("--startup-render-probe")]
    public void ResolvePathOptions_OptionWithoutValue_KeepsArgumentsUnchanged(string option) {
        string[] withoutValue = [option];
        string[] followedByOption = [option, "--start-minimized"];

        using (Assert.EnterMultipleScope()) {
            Assert.That(RenderFailureRecovery.ResolvePathOptions(withoutValue, @"D:\start"), Is.EqualTo(withoutValue));
            Assert.That(RenderFailureRecovery.ResolvePathOptions(followedByOption, @"D:\start"), Is.EqualTo(followedByOption));
        }
    }

    [Test]
    public void ResolvePathOptions_RelativeBaseDirectory_ThrowsArgumentException() {
        Assert.Throws<ArgumentException>(() => RenderFailureRecovery.ResolvePathOptions(["--data-root", "data"], "start"));
    }

    [Test]
    public void BuildRestartArguments_AfterResolvingRelativePaths_PassesFullPathsToNewProcess() {
        IReadOnlyList<string> resolved = RenderFailureRecovery.ResolvePathOptions(
            ["--data-root", "data", "--startup-render-probe", @"run\probe.jsonl"],
            @"D:\start"
        );

        IReadOnlyList<string> result = RenderFailureRecovery.BuildRestartArguments(
            resolved,
            ProcessId,
            startMinimized: false,
            _ => false
        );

        Assert.That(
            result,
            Is.EqualTo(new[] {
                "--data-root", @"D:\start\data",
                "--startup-render-probe", @"D:\start\run\probe.jsonl.restart-4242",
                "--restart-after", "4242"
            })
        );
    }

    // 等待舊程序

    [Test]
    public void WaitForPreviousProcessExit_WithoutOption_ReturnsImmediatelyWithoutWaiting() {
        bool waited = false;

        bool result = RenderFailureRecovery.WaitForPreviousProcessExit(
            ["--data-root", @"D:\data"],
            TimeSpan.FromSeconds(30),
            (_, _) => waited = true
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result, Is.True);
            Assert.That(waited, Is.False);
        }
    }

    [TestCase("abc")]
    [TestCase("0")]
    [TestCase("-5")]
    [TestCase("")]
    public void WaitForPreviousProcessExit_InvalidProcessId_ReturnsImmediatelyWithoutWaiting(string value) {
        bool waited = false;

        bool result = RenderFailureRecovery.WaitForPreviousProcessExit(
            ["--restart-after", value],
            TimeSpan.FromSeconds(30),
            (_, _) => waited = true
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result, Is.True);
            Assert.That(waited, Is.False);
        }
    }

    [Test]
    public void WaitForPreviousProcessExit_ValidProcessId_WaitsWithTimeout() {
        int? waitedId = null;
        TimeSpan? waitedTimeout = null;

        bool result = RenderFailureRecovery.WaitForPreviousProcessExit(
            ["--restart-after", "777"],
            TimeSpan.FromSeconds(30),
            (id, timeout) => {
                waitedId = id;
                waitedTimeout = timeout;
                return false;
            }
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result, Is.False);
            Assert.That(waitedId, Is.EqualTo(777));
            Assert.That(waitedTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
        }
    }

    [Test]
    public void WaitForPreviousProcessExit_ExitedProcess_ReturnsWithoutWaiting() {
        int exitedId;
        using (Process process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true })!) {
            exitedId = process.Id;
            process.WaitForExit();
        }
        Stopwatch stopwatch = Stopwatch.StartNew();

        bool result = RenderFailureRecovery.WaitForPreviousProcessExit(
            ["--restart-after", exitedId.ToString()],
            TimeSpan.FromSeconds(30)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result, Is.True);
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }
    }

    [Test]
    public void WaitForPreviousProcessExit_NonexistentProcess_ReturnsWithoutWaiting() {
        Stopwatch stopwatch = Stopwatch.StartNew();

        bool result = RenderFailureRecovery.WaitForPreviousProcessExit(
            ["--restart-after", int.MaxValue.ToString()],
            TimeSpan.FromSeconds(30)
        );

        using (Assert.EnterMultipleScope()) {
            Assert.That(result, Is.True);
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }
    }

    // 重啟程序

    [Test]
    public void Restart_StartsNewProcessThenTerminatesCurrentProcess() {
        RecoveryHarness harness = new(tempDirectory, ["--data-root", @"D:\data"]);

        bool ran = harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(ran, Is.True);
            Assert.That(harness.Events, Is.EqualTo(new[] {
                "log:render-failure.restart:ui-thread-hang",
                "start:" + ExecutablePath + " --data-root D:\\data --restart-after 4242",
                "log:render-failure.restart-started",
                "terminate"
            }));
        }
    }

    [Test]
    public void Restart_CalledAgain_RunsOnlyOnce() {
        RecoveryHarness harness = new(tempDirectory, []);

        bool first = harness.Recovery.Restart("exception");
        bool second = harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(first, Is.True);
            Assert.That(second, Is.False);
            Assert.That(harness.Events.Count(value => value == "terminate"), Is.EqualTo(1));
            Assert.That(harness.Events.Count(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.EqualTo(1));
        }
    }

    [Test]
    public void Restart_ActiveOperations_WaitsUntilTheyEnd() {
        int polls = 0;
        RecoveryHarness harness = new(tempDirectory, [], hasActiveOperations: () => ++polls <= 3);

        harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Events.Count(value => value == "sleep:00:00:01"), Is.EqualTo(3));
            Assert.That(harness.Events, Does.Not.Contain("log:render-failure.active-operations-timeout"));
            Assert.That(harness.Events.IndexOf("terminate"), Is.GreaterThan(harness.Events.LastIndexOf("sleep:00:00:01")));
        }
    }

    [Test]
    public void Restart_ActiveOperationsNeverEnd_ContinuesAfterTimeout() {
        RecoveryHarness harness = new(tempDirectory, [], hasActiveOperations: () => true);

        harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(
                harness.Events.Count(value => value == "sleep:00:00:01"),
                Is.EqualTo((int)(RenderFailureRecovery.ActiveOperationsTimeout / RenderFailureRecovery.ActiveOperationsPollInterval))
            );
            Assert.That(harness.Events, Does.Contain("log:render-failure.active-operations-timeout"));
            Assert.That(harness.Events, Does.Contain("terminate"));
        }
    }

    [Test]
    public void Restart_ReachedLimitInWindow_TerminatesWithoutStartingNewProcess() {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        for (int i = 0; i < RenderFailureRecovery.MaxRestartsInWindow; i++) {
            new RecoveryHarness(tempDirectory, [], now: () => now).Recovery.Restart("ui-thread-hang");
            now += TimeSpan.FromMinutes(1);
        }
        RecoveryHarness limited = new(tempDirectory, [], now: () => now);

        limited.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(limited.Events, Does.Contain("log:render-failure.restart-limit"));
            Assert.That(limited.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.False);
            Assert.That(limited.Events, Does.Contain("terminate"));
        }
    }

    [Test]
    public void Restart_PreviousRestartsOutsideWindow_StartsNewProcess() {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        for (int i = 0; i < RenderFailureRecovery.MaxRestartsInWindow; i++) {
            new RecoveryHarness(tempDirectory, [], now: () => now).Recovery.Restart("ui-thread-hang");
        }
        now += RenderFailureRecovery.RestartWindow + TimeSpan.FromSeconds(1);
        RecoveryHarness later = new(tempDirectory, [], now: () => now);

        later.Recovery.Restart("ui-thread-hang");

        Assert.That(later.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public void Restart_ClockMovedBackward_DoesNotCountFutureRestarts() {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        for (int i = 0; i < RenderFailureRecovery.MaxRestartsInWindow; i++) {
            new RecoveryHarness(tempDirectory, [], now: () => now).Recovery.Restart("ui-thread-hang");
        }
        now -= TimeSpan.FromHours(1);
        RecoveryHarness afterRollback = new(tempDirectory, [], now: () => now);

        afterRollback.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(afterRollback.Events, Does.Not.Contain("log:render-failure.restart-limit"));
            Assert.That(afterRollback.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.True);
            Assert.That(ReadRestartHistory(), Is.EqualTo(new[] { now }));
        }
    }

    [Test]
    public void Restart_HistoryHasFutureAndValidRestarts_CountsOnlyValidOnesAndDropsFutureOnes() {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        DateTimeOffset[] history = [
            now - TimeSpan.FromMinutes(2),
            now + TimeSpan.FromMinutes(5),
            now - TimeSpan.FromMinutes(1),
            now + TimeSpan.FromHours(1)
        ];
        Directory.CreateDirectory(Path.Combine(tempDirectory, "logs"));
        File.WriteAllLines(
            Path.Combine(tempDirectory, "logs", "render-failure-restarts.txt"),
            history.Select(value => value.ToString("O", CultureInfo.InvariantCulture))
        );
        RecoveryHarness harness = new(tempDirectory, [], now: () => now);

        harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Events, Does.Not.Contain("log:render-failure.restart-limit"));
            Assert.That(harness.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.True);
            Assert.That(ReadRestartHistory(), Is.EqualTo(new[] { history[0], history[2], now }));
        }
    }

    [Test]
    public void Restart_ThreeValidRestartsAmongFutureOnes_ReachesLimit() {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-17T10:00:00Z");
        DateTimeOffset[] history = [
            now - TimeSpan.FromMinutes(3),
            now + TimeSpan.FromMinutes(5),
            now - TimeSpan.FromMinutes(2),
            now
        ];
        Directory.CreateDirectory(Path.Combine(tempDirectory, "logs"));
        File.WriteAllLines(
            Path.Combine(tempDirectory, "logs", "render-failure-restarts.txt"),
            history.Select(value => value.ToString("O", CultureInfo.InvariantCulture))
        );
        RecoveryHarness harness = new(tempDirectory, [], now: () => now);

        harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Events, Does.Contain("log:render-failure.restart-limit"));
            Assert.That(harness.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.False);
        }
    }

    [Test]
    public void Restart_StartFails_LogsFailureAndStillTerminates() {
        RecoveryHarness harness = new(tempDirectory, [], startFails: true);

        harness.Recovery.Restart("exception");

        using (Assert.EnterMultipleScope()) {
            Assert.That(
                harness.Events.Any(value => value.StartsWith("log:render-failure.restart-failed:", StringComparison.Ordinal)),
                Is.True
            );
            Assert.That(harness.Events.Last(), Is.EqualTo("terminate"));
        }
    }

    [Test]
    public void Restart_HiddenWindow_PassesStartMinimized() {
        RecoveryHarness harness = new(tempDirectory, [], isHiddenOrMinimized: () => true);

        harness.Recovery.Restart("exception");

        Assert.That(
            harness.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal) && value.EndsWith("--start-minimized", StringComparison.Ordinal)),
            Is.True
        );
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Restart_MainWindowNotCreated_StartMinimizedFollowsOriginalArgument(bool originallyMinimized) {
        string[] arguments = originallyMinimized ? ["--data-root", @"D:\data", "--start-minimized"] : ["--data-root", @"D:\data"];
        RecoveryHarness harness = new(tempDirectory, arguments, isHiddenOrMinimized: () => null);

        harness.Recovery.Restart("exception");

        string started = harness.Events.Single(value => value.StartsWith("start:", StringComparison.Ordinal));
        using (Assert.EnterMultipleScope()) {
            Assert.That(started.EndsWith("--start-minimized", StringComparison.Ordinal), Is.EqualTo(originallyMinimized));
            Assert.That(harness.Events, Does.Contain("terminate"));
        }
    }

    [Test]
    public void Restart_VisibleWindow_DropsOriginalStartMinimized() {
        RecoveryHarness harness = new(tempDirectory, ["--start-minimized"], isHiddenOrMinimized: () => false);

        harness.Recovery.Restart("exception");

        Assert.That(
            harness.Events,
            Does.Contain("start:" + ExecutablePath + " --restart-after 4242")
        );
    }

    [Test]
    public void Restart_ShutdownRequested_TerminatesWithoutStartingNewProcess() {
        RecoveryHarness harness = new(tempDirectory, [], isShutdownRequested: () => true);

        bool ran = harness.Recovery.Restart("ui-thread-hang");

        using (Assert.EnterMultipleScope()) {
            Assert.That(ran, Is.True);
            Assert.That(harness.Events, Is.EqualTo(new[] {
                "log:render-failure.restart:ui-thread-hang",
                "log:render-failure.shutdown-requested",
                "terminate"
            }));
            Assert.That(File.Exists(Path.Combine(tempDirectory, "logs", "render-failure-restarts.txt")), Is.False);
        }
    }

    [Test]
    public void Restart_ShutdownRequestedWhileWaitingForOperations_TerminatesWithoutStartingNewProcess() {
        bool shuttingDown = false;
        RecoveryHarness harness = new(
            tempDirectory,
            [],
            hasActiveOperations: () => {
                bool active = !shuttingDown;
                shuttingDown = true;
                return active;
            },
            isShutdownRequested: () => shuttingDown
        );

        harness.Recovery.Restart("exception");

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Events, Does.Contain("log:render-failure.shutdown-requested"));
            Assert.That(harness.Events.Any(value => value.StartsWith("start:", StringComparison.Ordinal)), Is.False);
            Assert.That(harness.Events.Last(), Is.EqualTo("terminate"));
        }
    }

    private List<DateTimeOffset> ReadRestartHistory() {
        return [.. File.ReadAllLines(Path.Combine(tempDirectory, "logs", "render-failure-restarts.txt"))
            .Select(line => DateTimeOffset.Parse(line, CultureInfo.InvariantCulture))];
    }

    private sealed class RecoveryHarness {
        public RecoveryHarness(
            string dataRoot,
            IReadOnlyList<string> arguments,
            Func<bool>? hasActiveOperations = null,
            Func<bool?>? isHiddenOrMinimized = null,
            Func<DateTimeOffset>? now = null,
            bool startFails = false,
            Func<bool>? isShutdownRequested = null
        ) {
            Recovery = new RenderFailureRecovery(
                dataRoot,
                arguments,
                text => Events.Add("log:" + text),
                hasActiveOperations ?? (() => false),
                isHiddenOrMinimized ?? (() => false),
                now,
                delay => Events.Add("sleep:" + delay),
                (path, startArguments) => {
                    if (startFails) {
                        throw new InvalidOperationException("start failed");
                    }

                    Events.Add("start:" + path + " " + string.Join(' ', startArguments));
                },
                () => Events.Add("terminate"),
                _ => false,
                ExecutablePath,
                ProcessId,
                isShutdownRequested
            );
        }

        public RenderFailureRecovery Recovery { get; }

        public List<string> Events { get; } = [];
    }
}
