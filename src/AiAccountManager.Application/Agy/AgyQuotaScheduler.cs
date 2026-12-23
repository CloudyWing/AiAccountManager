using System.Threading.Channels;
using CloudyWing.AiAccountManager.Application.Settings;

namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 依設定的刷新間隔，查詢 Antigravity 額度。
/// </summary>
public sealed class AgyQuotaScheduler : IDisposable {
    private readonly SettingsService settingsService;
    private readonly AgyQuotaService quotaService;
    private readonly Channel<bool> settingsChanges = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false
    });
    private int currentIntervalMinutes;
    private CancellationTokenSource? stoppingCancellation;
    private Task? loopTask;

    /// <summary>
    /// 建立 Antigravity 額度排程器。
    /// </summary>
    /// <param name="settingsService">提供刷新間隔的設定服務。</param>
    /// <param name="quotaService">執行額度查詢的服務。</param>
    public AgyQuotaScheduler(SettingsService settingsService, AgyQuotaService quotaService) {
        this.settingsService = settingsService;
        this.quotaService = quotaService;
        settingsService.StateChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 取得目前生效的刷新間隔分鐘數。
    /// </summary>
    /// <value>尚未啟動時為 0。</value>
    public int CurrentIntervalMinutes => Volatile.Read(ref currentIntervalMinutes);

    /// <summary>
    /// 啟動背景排程迴圈，並先刷新一次。
    /// </summary>
    /// <returns>已啟動的工作。</returns>
    /// <exception cref="InvalidOperationException">排程器已在執行。</exception>
    public Task StartAsync() {
        if (loopTask is not null) {
            throw new InvalidOperationException("The Antigravity quota scheduler is already running.");
        }

        stoppingCancellation = new CancellationTokenSource();
        CancellationToken stoppingToken = stoppingCancellation.Token;
        // 迴圈需在執行緒集區執行，不依賴呼叫端的內容脈絡；否則從 UI 執行緒啟動時，每次續行都排回 Dispatcher。
        loopTask = Task.Run(() => ExecuteLoopAsync(stoppingToken));
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止背景排程迴圈並等待目前查詢結束。
    /// </summary>
    /// <param name="cancellationToken">放棄等待的權杖。</param>
    public async Task StopAsync(CancellationToken cancellationToken) {
        CancellationTokenSource? cancellation = stoppingCancellation;
        if (cancellation is null || loopTask is null) {
            return;
        }

        cancellation.Cancel();
        try {
            await loopTask.WaitAsync(cancellationToken);
        } catch (OperationCanceledException exception) when (loopTask.IsCanceled
            && exception.CancellationToken == cancellation.Token
            && !cancellationToken.IsCancellationRequested
        ) {
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        settingsService.StateChanged -= OnSettingsChanged;
        settingsChanges.Writer.TryComplete();
        stoppingCancellation?.Cancel();
        stoppingCancellation?.Dispose();
    }

    private async Task ExecuteLoopAsync(CancellationToken stoppingToken) {
        try {
            await RefreshAsync(AgyRefreshTrigger.Scheduled, stoppingToken);
        } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
            return;
        }

        while (!stoppingToken.IsCancellationRequested) {
            int intervalMinutes = settingsService.Settings?.QuotaRefreshIntervalMinutes
                ?? AppSettings.Defaults.QuotaRefreshIntervalMinutes;
            if (intervalMinutes is not (1 or 5 or 15 or 30)) {
                intervalMinutes = AppSettings.Defaults.QuotaRefreshIntervalMinutes;
            }

            Volatile.Write(ref currentIntervalMinutes, intervalMinutes);
            using CancellationTokenSource waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            using PeriodicTimer timer = new(TimeSpan.FromMinutes(intervalMinutes));
            Task<bool> tick = timer.WaitForNextTickAsync(waitCancellation.Token).AsTask();
            Task<bool> settingsChanged = settingsChanges.Reader.WaitToReadAsync(waitCancellation.Token).AsTask();
            Task winner = await Task.WhenAny(tick, settingsChanged);
            if (winner == settingsChanged) {
                // 設定變更只重建計時器，不立即刷新。
                waitCancellation.Cancel();
                try {
                    _ = await tick;
                } catch (OperationCanceledException) when (waitCancellation.IsCancellationRequested) {
                }

                while (settingsChanges.Reader.TryRead(out _)) {
                }

                continue;
            }

            bool hasTick;
            try {
                hasTick = await tick;
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                return;
            }

            waitCancellation.Cancel();
            try {
                _ = await settingsChanged;
            } catch (OperationCanceledException) when (waitCancellation.IsCancellationRequested) {
            }

            if (!hasTick) {
                return;
            }

            try {
                await RefreshAsync(AgyRefreshTrigger.Scheduled, stoppingToken);
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                return;
            }
        }
    }

    /// <summary>
    /// 重新整理 Antigravity 額度。查詢失敗時不擲出例外，結果由額度服務記錄。
    /// </summary>
    /// <remarks>
    /// 可與排程同時呼叫，兩者的查詢由 <see cref="AgyQuotaService" /> 依序執行。
    /// </remarks>
    /// <param name="trigger">刷新的觸發來源。</param>
    /// <param name="cancellationToken">取消重新整理的權杖。</param>
    /// <exception cref="OperationCanceledException">呼叫端取消時。</exception>
    public async Task RefreshAsync(AgyRefreshTrigger trigger, CancellationToken cancellationToken) {
        try {
            _ = await quotaService.RefreshAsync(trigger, cancellationToken);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception) {
            // 失敗狀態與退避由服務記錄；協調器停止接受作業而取消的本輪也在此結束。排程器只進入下一個間隔。
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e) {
        _ = settingsChanges.Writer.TryWrite(true);
    }
}
