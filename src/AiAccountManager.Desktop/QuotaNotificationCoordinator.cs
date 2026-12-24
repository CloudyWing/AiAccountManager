using System.Threading.Channels;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Notifications;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Components.Dashboard;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>序列化額度狀態事件並評估目前帳號通知。</summary>
public sealed class QuotaNotificationCoordinator : BackgroundService {
    private static readonly Action<ILogger, Exception?> LogEvaluationFailure = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogEvaluationFailure)), "無法評估額度通知，將在下次狀態更新時重試。"
    );
    private static readonly Action<ILogger, string, string, string, bool, bool, NotificationDecisionOutcome, Exception?> LogDecision =
        LoggerMessage.Define<string, string, string, bool, bool, NotificationDecisionOutcome>(LogLevel.Information,
            new EventId(2, nameof(LogDecision)),
            "額度通知決策：Provider={Provider} Window={Window} Cycle={Cycle} DedupHit={DedupHit} Sent={Sent} Outcome={Outcome}");
    private readonly Channel<bool> queue = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true
    });
    private readonly AsyncLocal<bool> reading = new();
    private readonly Lock evaluationGate = new();
    private readonly CodexQuotaService codex;
    private readonly ClaudeQuotaService claude;
    private readonly AgyQuotaService agy;
    private readonly CodexDesktopSwitchService codexSwitch;
    private readonly ClaudeDesktopSwitchService claudeSwitch;
    private readonly SettingsService settings;
    private readonly DashboardOverviewReader reader;
    private readonly LowQuotaNotificationEvaluator evaluator;
    private readonly ILogger<QuotaNotificationCoordinator> logger;
    private CancellationTokenSource? evaluation;

    /// <summary>初始化額度通知生命週期。</summary>
    /// <param name="codex">Codex 額度服務。</param>
    /// <param name="claude">Claude 額度服務。</param>
    /// <param name="agy">Antigravity 額度服務。</param>
    /// <param name="codexSwitch">Codex Desktop 帳號切換服務。</param>
    /// <param name="claudeSwitch">Claude Desktop 帳號切換服務。</param>
    /// <param name="settings">設定服務。</param>
    /// <param name="reader">安全快照讀取器。</param>
    /// <param name="evaluator">通知評估器。</param>
    /// <param name="logger">日誌。</param>
    public QuotaNotificationCoordinator(CodexQuotaService codex, ClaudeQuotaService claude, AgyQuotaService agy,
        CodexDesktopSwitchService codexSwitch, ClaudeDesktopSwitchService claudeSwitch, SettingsService settings,
        DashboardOverviewReader reader, LowQuotaNotificationEvaluator evaluator,
        ILogger<QuotaNotificationCoordinator> logger) {
        this.codex = codex;
        this.claude = claude;
        this.agy = agy;
        this.codexSwitch = codexSwitch;
        this.claudeSwitch = claudeSwitch;
        this.settings = settings;
        this.reader = reader;
        this.evaluator = evaluator;
        this.logger = logger;
    }

    /// <summary>要求重新評估目前額度。</summary>
    public void RequestEvaluation() => queue.Writer.TryWrite(true);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        codex.StateChanged += OnStateChanged;
        claude.StateChanged += OnStateChanged;
        agy.StateChanged += OnStateChanged;
        codexSwitch.StateChanged += OnStateChanged;
        claudeSwitch.StateChanged += OnStateChanged;
        settings.StateChanged += OnStateChanged;
        RequestEvaluation();
        try {
            await foreach (bool _ in queue.Reader.ReadAllAsync(stoppingToken)) {
                using CancellationTokenSource currentEvaluation = CancellationTokenSource
                    .CreateLinkedTokenSource(stoppingToken);
                CancellationToken evaluationToken = currentEvaluation.Token;
                lock (evaluationGate) {
                    evaluation = currentEvaluation;
                }

                try {
                    AppSettings? current = settings.Settings;
                    if (current?.LowQuotaNotificationsEnabled != true) {
                        continue;
                    }
                    reading.Value = true;
                    NotificationSnapshot? codexSnapshot = await ReadSnapshotAsync(reader.ReadCodexNotificationAsync, evaluationToken);
                    NotificationSnapshot? claudeSnapshot = await ReadSnapshotAsync(reader.ReadClaudeNotificationAsync, evaluationToken);
                    IReadOnlyList<NotificationSnapshot> agySnapshots = await ReadSnapshotsAsync(reader.ReadAgyNotificationsAsync, evaluationToken);
                    List<NotificationSnapshot> snapshots = [];
                    if (codexSnapshot is not null) { snapshots.Add(codexSnapshot); }
                    if (claudeSnapshot is not null) { snapshots.Add(claudeSnapshot); }
                    snapshots.AddRange(agySnapshots);
                    current = settings.Settings;
                    IReadOnlyList<NotificationDecision> decisions = await evaluator.EvaluateAsync(
                        snapshots, current?.LowQuotaNotificationsEnabled == true, current?.LowQuotaThresholdPercent ?? 0, evaluationToken
                    );
                    foreach (NotificationDecision decision in decisions) {
                        LogDecision(logger, decision.Provider, decision.WindowKey, decision.Cycle, decision.DedupHit,
                            decision.Sent, decision.Outcome, null);
                    }
                } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                    break;
                } catch (OperationCanceledException) when (evaluationToken.IsCancellationRequested) {
                    // 評估期間狀態已改變，下一輪以新的狀態重新評估。
                } catch (Exception exception) {
                    LogEvaluationFailure(logger, exception);
                } finally {
                    reading.Value = false;
                    lock (evaluationGate) {
                        evaluation = null;
                    }
                }
            }
        } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
        } finally {
            codex.StateChanged -= OnStateChanged;
            claude.StateChanged -= OnStateChanged;
            agy.StateChanged -= OnStateChanged;
            codexSwitch.StateChanged -= OnStateChanged;
            claudeSwitch.StateChanged -= OnStateChanged;
            settings.StateChanged -= OnStateChanged;
        }
    }

    private async Task<NotificationSnapshot?> ReadSnapshotAsync(Func<CancellationToken, Task<NotificationSnapshot?>> read, CancellationToken token) {
        try {
            return await read(token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception exception) {
            LogEvaluationFailure(logger, exception);
            return null;
        }
    }

    private async Task<IReadOnlyList<NotificationSnapshot>> ReadSnapshotsAsync(
        Func<CancellationToken, Task<IReadOnlyList<NotificationSnapshot>>> read,
        CancellationToken token
    ) {
        try {
            return await read(token);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            throw;
        } catch (Exception exception) {
            LogEvaluationFailure(logger, exception);
            return [];
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) {
        if (reading.Value) {
            return;
        }

        // 排入與取消在同一個鎖內完成，否則剛排入的評估可能已經開始而被取消，之後無人接手。
        lock (evaluationGate) {
            RequestEvaluation();
            // 事件可能來自 UI 執行緒，取消後的續行不在此執行。
            _ = evaluation?.CancelAsync();
        }
    }
}
