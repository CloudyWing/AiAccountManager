using System.Windows.Threading;
using CloudyWing.AiAccountManager.Desktop;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
public sealed class UiThreadWatchdogTests {
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    // 計數與觸發

    [Test]
    public void Run_MissesReachThreshold_TriggersOnceAndStops() {
        Harness harness = new([
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive
        ], missThreshold: 3);

        harness.Watchdog.Run();

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Triggered, Is.EqualTo(1));
            Assert.That(harness.ProbeCount, Is.EqualTo(3));
            Assert.That(harness.Waits, Is.EqualTo(new[] { Interval, Interval }));
        }
    }

    [Test]
    public void Run_MissesBelowThreshold_DoesNotTrigger() {
        Harness harness = new([
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Stopped
        ], missThreshold: 3);

        harness.Watchdog.Run();

        Assert.That(harness.Triggered, Is.Zero);
    }

    [Test]
    public void Run_ResponseBetweenMisses_ResetsCount() {
        Harness harness = new([
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Responded,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Stopped
        ], missThreshold: 3);

        harness.Watchdog.Run();

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Triggered, Is.Zero);
            Assert.That(harness.ProbeCount, Is.EqualTo(6));
        }
    }

    [Test]
    public void Run_SleepSpanningOneCycle_CountsAtMostOneMiss() {
        // 系統睡眠不影響計數：計時只看探測週期，睡眠醒來後最多多出一個未回應的週期。
        Harness harness = new([
            UiThreadWatchdog.ProbeResult.Responded,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Responded,
            UiThreadWatchdog.ProbeResult.Stopped
        ], missThreshold: 3);

        harness.Watchdog.Run();

        Assert.That(harness.Triggered, Is.Zero);
    }

    [Test]
    public void Run_ProbeReportsStopped_ExitsWithoutTrigger() {
        Harness harness = new([UiThreadWatchdog.ProbeResult.Stopped], missThreshold: 1);

        harness.Watchdog.Run();

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Triggered, Is.Zero);
            Assert.That(harness.Waits, Is.Empty);
        }
    }

    [Test]
    public void Run_StopRequestedDuringWait_ExitsWithoutTrigger() {
        Harness harness = new([
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive,
            UiThreadWatchdog.ProbeResult.Unresponsive
        ], missThreshold: 3) { StopAfterWaits = 1 };

        harness.Watchdog.Run();

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Triggered, Is.Zero);
            Assert.That(harness.ProbeCount, Is.EqualTo(1));
        }
    }

    [Test]
    public void Constructor_InvalidArguments_Throws() {
        using (Assert.EnterMultipleScope()) {
            Assert.Throws<ArgumentNullException>(() => new UiThreadWatchdog(null!, () => { }));
            Assert.Throws<ArgumentNullException>(() => new UiThreadWatchdog(() => UiThreadWatchdog.ProbeResult.Responded, null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new UiThreadWatchdog(
                () => UiThreadWatchdog.ProbeResult.Responded,
                () => { },
                interval: TimeSpan.Zero
            ));
            Assert.Throws<ArgumentOutOfRangeException>(() => new UiThreadWatchdog(
                () => UiThreadWatchdog.ProbeResult.Responded,
                () => { },
                missThreshold: 0
            ));
        }
    }

    // Dispatcher 探測

    [Test]
    public void CreateDispatcherProbe_RespondingDispatcher_ReportsResponded() {
        using DispatcherThread ui = new();
        Func<UiThreadWatchdog.ProbeResult> probe = UiThreadWatchdog.CreateDispatcherProbe(ui.Dispatcher);

        UiThreadWatchdog.ProbeResult first = probe();
        ui.Drain();
        UiThreadWatchdog.ProbeResult second = probe();

        using (Assert.EnterMultipleScope()) {
            Assert.That(first, Is.EqualTo(UiThreadWatchdog.ProbeResult.Responded));
            Assert.That(second, Is.EqualTo(UiThreadWatchdog.ProbeResult.Responded));
        }
    }

    [Test]
    public void CreateDispatcherProbe_BlockedDispatcher_ReportsUnresponsiveWithoutStackingProbes() {
        using DispatcherThread ui = new();
        using ManualResetEventSlim release = new(false);
        using ManualResetEventSlim entered = new(false);
        _ = ui.Dispatcher.BeginInvoke(new Action(() => {
            entered.Set();
            release.Wait();
        }));
        Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True);
        Func<UiThreadWatchdog.ProbeResult> probe = UiThreadWatchdog.CreateDispatcherProbe(ui.Dispatcher);

        UiThreadWatchdog.ProbeResult first = probe();
        UiThreadWatchdog.ProbeResult second = probe();
        UiThreadWatchdog.ProbeResult third = probe();
        release.Set();
        ui.Drain();
        UiThreadWatchdog.ProbeResult recovered = probe();

        using (Assert.EnterMultipleScope()) {
            Assert.That(first, Is.EqualTo(UiThreadWatchdog.ProbeResult.Responded));
            Assert.That(second, Is.EqualTo(UiThreadWatchdog.ProbeResult.Unresponsive));
            Assert.That(third, Is.EqualTo(UiThreadWatchdog.ProbeResult.Unresponsive));
            Assert.That(recovered, Is.EqualTo(UiThreadWatchdog.ProbeResult.Responded));
        }
    }

    [Test]
    public void CreateDispatcherProbe_ShutdownStarted_ReportsStopped() {
        DispatcherThread ui = new();
        Func<UiThreadWatchdog.ProbeResult> probe = UiThreadWatchdog.CreateDispatcherProbe(ui.Dispatcher);

        ui.Dispose();

        Assert.That(probe(), Is.EqualTo(UiThreadWatchdog.ProbeResult.Stopped));
    }

    private sealed class Harness {
        private readonly Queue<UiThreadWatchdog.ProbeResult> results;

        public Harness(IEnumerable<UiThreadWatchdog.ProbeResult> results, int missThreshold) {
            this.results = new Queue<UiThreadWatchdog.ProbeResult>(results);
            Watchdog = new UiThreadWatchdog(
                NextProbe,
                () => Triggered++,
                Interval,
                missThreshold,
                Wait
            );
        }

        public UiThreadWatchdog Watchdog { get; }

        public int Triggered { get; private set; }

        public int ProbeCount { get; private set; }

        public List<TimeSpan> Waits { get; } = [];

        public int? StopAfterWaits { get; init; }

        private UiThreadWatchdog.ProbeResult NextProbe() {
            ProbeCount++;
            return results.Dequeue();
        }

        private bool Wait(TimeSpan interval) {
            Waits.Add(interval);
            return Waits.Count >= StopAfterWaits;
        }
    }

    private sealed class DispatcherThread : IDisposable {
        private readonly Thread thread;

        public DispatcherThread() {
            Dispatcher? created = null;
            using ManualResetEventSlim ready = new(false);
            thread = new Thread(() => {
                created = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.That(ready.Wait(TimeSpan.FromSeconds(10)), Is.True);
            Dispatcher = created!;
        }

        public Dispatcher Dispatcher { get; }

        public void Drain() {
            DispatcherOperation operation = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { }));
            Assert.That(operation.Wait(TimeSpan.FromSeconds(10)), Is.EqualTo(DispatcherOperationStatus.Completed));
        }

        public void Dispose() {
            Dispatcher.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(10));
        }
    }
}
