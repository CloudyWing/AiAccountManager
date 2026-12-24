using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 在背景重新整理全部 Claude、Codex 帳號與 Antigravity 的額度，同時只執行一輪。
/// </summary>
/// <remarks>
/// 以背景服務註冊只為了在程式結束時取消並等待進行中的一輪，啟動時不查詢。
/// </remarks>
public sealed partial class QuotaRefreshService : IHostedService, IDisposable {
    private readonly ClaudeQuotaScheduler claude;
    private readonly CodexQuotaScheduler codex;
    private readonly AgyQuotaScheduler agy;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopping = new();
    private Task current = Task.CompletedTask;
    private bool isStopped;

    /// <summary>
    /// 建立服務。
    /// </summary>
    /// <param name="claude">Claude 額度排程器。</param>
    /// <param name="codex">Codex 額度排程器。</param>
    /// <param name="agy">Antigravity 額度排程器。</param>
    /// <param name="logger">記錄器。</param>
    public QuotaRefreshService(
        ClaudeQuotaScheduler claude,
        CodexQuotaScheduler codex,
        AgyQuotaScheduler agy,
        ILogger<QuotaRefreshService>? logger = null
    ) {
        ArgumentNullException.ThrowIfNull(claude);
        ArgumentNullException.ThrowIfNull(codex);
        ArgumentNullException.ThrowIfNull(agy);
        this.claude = claude;
        this.codex = codex;
        this.agy = agy;
        this.logger = logger ?? NullLogger<QuotaRefreshService>.Instance;
    }

    /// <summary>
    /// 取得一個值，用以指出是否有一輪重新整理正在進行。
    /// </summary>
    public bool IsRefreshing {
        get {
            lock (gate) {
                return !current.IsCompleted;
            }
        }
    }

    /// <summary>
    /// 在背景開始一輪重新整理，不等待完成。各來源的結果與失敗由各自的額度服務呈現。
    /// </summary>
    /// <returns>已開始時為 <see langword="true"/>；前一輪尚未結束或程式正在結束時為 <see langword="false"/>。</returns>
    public bool TryStart() {
        lock (gate) {
            if (isStopped || !current.IsCompleted) {
                return false;
            }

            CancellationToken cancellationToken = stopping.Token;
            // 由選單在 UI 執行緒啟動，須移到執行緒集區，否則關閉時續行會等待已停止的 UI 執行緒。
            current = Task.Run(() => RefreshAsync(cancellationToken), CancellationToken.None);
            return true;
        }
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// 取消進行中的一輪並等待結束，之後不再接受新的一輪。
    /// </summary>
    /// <param name="cancellationToken">放棄等待的權杖。</param>
    public async Task StopAsync(CancellationToken cancellationToken) {
        Task running;
        lock (gate) {
            isStopped = true;
            running = current;
        }

        await stopping.CancelAsync();
        // 逾時未結束時放棄等待，不讓例外中斷其他背景服務的停止。
        await running.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (gate) {
            isStopped = true;
        }

        // 沒有經過 StopAsync 時背景工作可能仍在使用權杖，只要求停止，不釋放來源。
        stopping.Cancel();
    }

    private Task RefreshAsync(CancellationToken cancellationToken) {
        return Task.WhenAll(
            RefreshSourceAsync("Claude", claude.RefreshAllAsync, cancellationToken),
            RefreshSourceAsync("Codex", codex.RefreshAllAsync, cancellationToken),
            RefreshSourceAsync(
                "Antigravity",
                token => agy.RefreshAsync(AgyRefreshTrigger.Manual, token),
                cancellationToken
            )
        );
    }

    private async Task RefreshSourceAsync(
        string source,
        Func<CancellationToken, Task> refresh,
        CancellationToken cancellationToken
    ) {
        try {
            await refresh(cancellationToken);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // 正在結束程式。
        } catch (Exception exception) {
            LogRefreshFailed(source, exception);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "由系統匣重新整理 {Source} 額度失敗。")]
    private partial void LogRefreshFailed(string source, Exception exception);
}
