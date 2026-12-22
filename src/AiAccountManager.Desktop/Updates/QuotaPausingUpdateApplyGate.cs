using CloudyWing.AiAccountManager.Application.Codex;
using CloudyWing.AiAccountManager.Application.Updates;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Desktop.Updates;

/// <summary>
/// 套用更新的閘門。在套件的忙碌閘門之外，暫停額度排程並凍結更新來源設定。
/// </summary>
public sealed class QuotaPausingUpdateApplyGate : IUpdateApplyGate {
    private readonly BusyCoordinatorUpdateApplyGate inner;
    private readonly CodexQuotaScheduler quotaScheduler;
    private readonly UpdateFeedApplyCoordinator feedCoordinator;

    /// <summary>
    /// 建立閘門。
    /// </summary>
    /// <param name="coordinator">服務容器中的作業協調器。</param>
    /// <param name="quotaScheduler">套用期間要暫停的額度排程器。</param>
    /// <param name="feedCoordinator">協調更新來源與套用交接的物件。</param>
    /// <param name="logger">套件閘門的記錄器。</param>
    public QuotaPausingUpdateApplyGate(
        IBusyCoordinator coordinator,
        CodexQuotaScheduler quotaScheduler,
        UpdateFeedApplyCoordinator feedCoordinator,
        ILogger<BusyCoordinatorUpdateApplyGate>? logger = null
    ) {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(quotaScheduler);
        ArgumentNullException.ThrowIfNull(feedCoordinator);
        inner = new BusyCoordinatorUpdateApplyGate(
            coordinator,
            new BusyCoordinatorUpdateApplyGateOptions { WaitForBusyOperations = true },
            logger
        );
        this.quotaScheduler = quotaScheduler;
        this.feedCoordinator = feedCoordinator;
    }

    /// <inheritdoc/>
    public event EventHandler? AvailabilityChanged {
        add => inner.AvailabilityChanged += value;
        remove => inner.AvailabilityChanged -= value;
    }

    /// <inheritdoc/>
    public UpdateApplyAvailability GetAvailability() => inner.GetAvailability();

    /// <inheritdoc/>
    public async ValueTask<UpdateApplyGateResult> EnterAsync(CancellationToken cancellationToken) {
        IDisposable pause = quotaScheduler.Pause();
        IAsyncDisposable? exclusive = null;
        bool entered = false;
        try {
            UpdateApplyGateResult result = await inner.EnterAsync(cancellationToken).ConfigureAwait(false);
            if (!result.IsGranted) {
                return result;
            }

            exclusive = result.Lease;
            cancellationToken.ThrowIfCancellationRequested();
            // 進行中的設定保存先完成，之後的來源變更由 SettingsService 拒絕。
            using (await feedCoordinator.EnterAsync(cancellationToken).ConfigureAwait(false)) {
                feedCoordinator.BeginApply();
            }

            entered = true;
            return UpdateApplyGateResult.Granted(new ApplyLease(feedCoordinator, exclusive, pause));
        } finally {
            if (!entered) {
                try {
                    if (exclusive is not null) {
                        await exclusive.DisposeAsync().ConfigureAwait(false);
                    }
                } finally {
                    pause.Dispose();
                }
            }
        }
    }

    private sealed class ApplyLease : IAsyncDisposable {
        private readonly UpdateFeedApplyCoordinator feedCoordinator;
        private readonly IAsyncDisposable? exclusive;
        private readonly IDisposable pause;
        private int disposed;

        public ApplyLease(UpdateFeedApplyCoordinator feedCoordinator, IAsyncDisposable? exclusive, IDisposable pause) {
            this.feedCoordinator = feedCoordinator;
            this.exclusive = exclusive;
            this.pause = pause;
        }

        public async ValueTask DisposeAsync() {
            if (Interlocked.Exchange(ref disposed, 1) == 1) {
                return;
            }

            try {
                await feedCoordinator.CancelApplyAsync().ConfigureAwait(false);
            } finally {
                try {
                    if (exclusive is not null) {
                        await exclusive.DisposeAsync().ConfigureAwait(false);
                    }
                } finally {
                    pause.Dispose();
                }
            }
        }
    }
}
