using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudyWing.AiAccountManager.Desktop.Updates;

/// <summary>
/// 更新來源變更後重新檢查更新。
/// </summary>
/// <remarks>
/// 套件不監看來源變更，且作業進行中呼叫檢查會直接返回，因此由這裡等待作業結束後補做。
/// 事件處理常式只喚醒背景工作，不直接呼叫套件。
/// </remarks>
public sealed partial class UpdateFeedChangeHandler : IDisposable {
    private const int MaxRetryCount = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly SettingsService settings;
    private readonly IUpdateService updates;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;
    private readonly SemaphoreSlim signal = new(0);
    private readonly CancellationTokenSource stopping = new();
    private readonly AsyncLocal<object?> currentAttempt = new();
    private long handledVersion;
    private int disposed;

    /// <summary>
    /// 建立處理物件並開始監看。
    /// </summary>
    /// <param name="settings">設定服務。</param>
    /// <param name="updates">更新服務。</param>
    /// <param name="timeProvider">重試間隔使用的時間來源。</param>
    /// <param name="logger">記錄器。</param>
    public UpdateFeedChangeHandler(
        SettingsService settings,
        IUpdateService updates,
        TimeProvider timeProvider,
        ILogger<UpdateFeedChangeHandler>? logger = null
    ) {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.settings = settings;
        this.updates = updates;
        this.timeProvider = timeProvider;
        this.logger = logger ?? NullLogger<UpdateFeedChangeHandler>.Instance;
        handledVersion = settings.UpdateFeedVersion;
        settings.StateChanged += OnChanged;
        updates.StateChanged += OnChanged;
        _ = Task.Run(RunAsync);
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (Interlocked.Exchange(ref disposed, 1) == 1) {
            return;
        }

        settings.StateChanged -= OnChanged;
        updates.StateChanged -= OnChanged;
        // 背景工作可能仍在使用權杖與號誌，只要求停止，不在此釋放。
        stopping.Cancel();
    }

    private void OnChanged(object? sender, EventArgs e) => signal.Release();

    private async Task RunAsync() {
        CancellationToken cancellationToken = stopping.Token;
        try {
            while (true) {
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
                await CheckPendingAsync(cancellationToken).ConfigureAwait(false);
            }
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // 正在結束程式。
        }
    }

    private async Task CheckPendingAsync(CancellationToken cancellationToken) {
        int retries = 0;
        while (true) {
            long version = settings.UpdateFeedVersion;
            if (version == handledVersion) {
                return;
            }

            UpdatePhase phase = updates.State.Phase;
            if (phase is UpdatePhase.NotInstalled or UpdatePhase.ManagedByStore) {
                handledVersion = version;
                return;
            }

            // 離開這些階段時更新服務會發出事件，屆時再處理。
            if (phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Applying) {
                return;
            }

            try {
                if (await TryCheckAsync(cancellationToken).ConfigureAwait(false)) {
                    handledVersion = version;
                    retries = 0;
                    continue;
                }
            } catch (Exception exception) when (!cancellationToken.IsCancellationRequested) {
                LogCheckFailed(exception);
            }

            if (retries == MaxRetryCount) {
                handledVersion = version;
                LogCheckSkipped();
                return;
            }

            retries++;
            await Task.Delay(RetryDelay, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    // 套件先改變狀態、後釋放作業鎖，檢查可能沒有執行就返回，且回傳值無法分辨，因此以期間出現的狀態判定。
    // 定時檢查可能同時進行且仍使用舊來源；套件在執行檢查的流程內同步發出事件，以執行內容分辨是不是這次檢查發出的。
    private async Task<bool> TryCheckAsync(CancellationToken cancellationToken) {
        bool executed = false;
        object attempt = new();

        void Observe(object? sender, EventArgs e) {
            if (!ReferenceEquals(currentAttempt.Value, attempt)) {
                return;
            }

            UpdateState state = updates.State;
            // 來源無法解析時不經過 Checking，直接為檢查失敗。
            if (state.Phase == UpdatePhase.Checking
                || (state.Phase == UpdatePhase.Failed && state.FailureKind == UpdateFailureKind.Check)) {
                Volatile.Write(ref executed, true);
            }
        }

        updates.StateChanged += Observe;
        currentAttempt.Value = attempt;
        try {
            await updates.CheckAsync(cancellationToken).ConfigureAwait(false);
        } finally {
            currentAttempt.Value = null;
            updates.StateChanged -= Observe;
        }

        return Volatile.Read(ref executed);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "更換更新來源後的檢查失敗。")]
    private partial void LogCheckFailed(Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "更換更新來源後沒有執行檢查，請手動檢查更新。")]
    private partial void LogCheckSkipped();
}
