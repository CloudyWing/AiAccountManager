using System.Windows.Threading;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 在 UI 執行緒以外定期探測 Dispatcher，連續多個週期都沒有回應時視為 UI 執行緒卡死並觸發一次回呼。
/// </summary>
/// <remarks>
/// <para>
/// 探測以 <see cref="DispatcherPriority.Send"/> 投遞的工作項目確認，不以視窗訊息判定存活，因為 UI 執行緒卡在
/// 同步等待時，視窗訊息的存活檢查仍可能有回應。
/// </para>
/// <para>
/// 計時只計算連續未回應的探測週期數，不讀取時鐘，因此系統睡眠期間最多累計一個週期。
/// 觸發一次後即停止，不會重複觸發。本類別在專屬背景執行緒執行，不存取任何 UI 物件。
/// </para>
/// </remarks>
public sealed class UiThreadWatchdog : IDisposable {
    /// <summary>預設觸發所需的連續未回應週期數，搭配預設週期約為 60 秒的清醒時間。</summary>
    public const int DefaultMissThreshold = 12;

    /// <summary>預設的探測週期。</summary>
    public static readonly TimeSpan DefaultProbeInterval = TimeSpan.FromSeconds(5);

    private readonly Func<ProbeResult> probe;
    private readonly Action onUnresponsive;
    private readonly TimeSpan interval;
    private readonly int missThreshold;
    private readonly Func<TimeSpan, bool> waitForStop;
    private readonly ManualResetEventSlim stopSignal = new(false);
    private int started;
    private Thread? thread;

    /// <summary>
    /// 建立監看器。
    /// </summary>
    /// <param name="probe">執行一個探測週期並回報結果，可由 <see cref="CreateDispatcherProbe"/> 建立。</param>
    /// <param name="onUnresponsive">連續未回應達門檻時呼叫，只會呼叫一次。</param>
    /// <param name="interval">探測週期，未提供時使用 <see cref="DefaultProbeInterval"/>。</param>
    /// <param name="missThreshold">觸發所需的連續未回應週期數，未提供時使用 <see cref="DefaultMissThreshold"/>。</param>
    /// <param name="waitForStop">等待一個週期，要求停止時回傳 <see langword="true"/>，未提供時以內部停止訊號等待。</param>
    /// <exception cref="ArgumentNullException"><paramref name="probe"/> 或 <paramref name="onUnresponsive"/> 為 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentOutOfRangeException">週期不大於零，或門檻小於 1。</exception>
    public UiThreadWatchdog(
        Func<ProbeResult> probe,
        Action onUnresponsive,
        TimeSpan? interval = null,
        int missThreshold = DefaultMissThreshold,
        Func<TimeSpan, bool>? waitForStop = null
    ) {
        this.probe = probe ?? throw new ArgumentNullException(nameof(probe));
        this.onUnresponsive = onUnresponsive ?? throw new ArgumentNullException(nameof(onUnresponsive));
        this.interval = interval ?? DefaultProbeInterval;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(this.interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(missThreshold, 1);
        this.missThreshold = missThreshold;
        this.waitForStop = waitForStop ?? (timeout => stopSignal.Wait(timeout));
    }

    /// <summary>
    /// 建立以 Dispatcher 為對象的探測。每個週期最多只有一個探測在佇列中，UI 執行緒卡住期間不會堆疊探測。
    /// </summary>
    /// <param name="dispatcher">要探測的 Dispatcher。</param>
    /// <returns>每次呼叫執行一個探測週期的函式，只能由單一執行緒呼叫。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dispatcher"/> 為 <see langword="null"/>。</exception>
    public static Func<ProbeResult> CreateDispatcherProbe(Dispatcher dispatcher) {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ProbeToken? outstanding = null;
        return () => {
            if (dispatcher.HasShutdownStarted) {
                return ProbeResult.Stopped;
            }

            ProbeResult result = ProbeResult.Responded;
            if (outstanding is not null) {
                if (outstanding.Answered) {
                    outstanding = null;
                } else {
                    result = ProbeResult.Unresponsive;
                }
            }

            if (outstanding is null) {
                ProbeToken token = new();
                outstanding = token;
                _ = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(token.MarkAnswered));
            }

            return result;
        };
    }

    /// <summary>
    /// 在專屬背景執行緒啟動監看，重複呼叫不會啟動第二條執行緒。
    /// </summary>
    public void Start() {
        if (Interlocked.Exchange(ref started, 1) != 0) {
            return;
        }

        thread = new Thread(RunGuarded) {
            IsBackground = true,
            Name = nameof(UiThreadWatchdog)
        };
        thread.Start();
    }

    private void RunGuarded() {
        try {
            Run();
        } catch (Exception) {
            // 監看器是輔助機制，自身失敗時停止即可，不能讓未處理例外使程序崩潰。
        }
    }

    /// <summary>
    /// 在目前執行緒執行監看迴圈，直到觸發、探測回報停止或要求停止為止。
    /// </summary>
    public void Run() {
        int misses = 0;
        while (!stopSignal.IsSet) {
            ProbeResult result = probe();
            if (result == ProbeResult.Stopped) {
                return;
            }

            if (result == ProbeResult.Responded) {
                misses = 0;
            } else {
                misses++;
                if (misses >= missThreshold) {
                    onUnresponsive();
                    return;
                }
            }

            if (waitForStop(interval)) {
                return;
            }
        }
    }

    /// <summary>
    /// 要求停止監看並等待背景執行緒結束。
    /// </summary>
    public void Dispose() {
        stopSignal.Set();
        Thread? worker = thread;
        bool finished = worker is null;
        if (worker is not null && worker != Thread.CurrentThread) {
            finished = worker.Join(TimeSpan.FromSeconds(1));
        }

        if (finished) {
            stopSignal.Dispose();
        }
    }

    /// <summary>單一探測週期的結果。</summary>
    public enum ProbeResult {
        /// <summary>上一個探測已被處理，或尚無未完成的探測。</summary>
        Responded,

        /// <summary>上一個探測在一個週期內仍未被處理。</summary>
        Unresponsive,

        /// <summary>Dispatcher 已開始關閉，不再探測。</summary>
        Stopped
    }

    private sealed class ProbeToken {
        private volatile bool answered;

        public bool Answered => answered;

        public void MarkAnswered() => answered = true;
    }
}
