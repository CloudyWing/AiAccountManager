namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 時間只在呼叫 <see cref="Advance"/> 時前進的時間來源。
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider {
    private readonly Lock syncRoot = new();
    private readonly List<ManualTimer> timers = [];
    private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() {
        lock (syncRoot) {
            return now;
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => GetUtcNow().Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        ManualTimer timer = new(this, callback, state);
        lock (syncRoot) {
            timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// 判斷是否有尚未到期、到期時間距現在恰為指定長度的計時器。
    /// </summary>
    public bool HasPendingTimer(TimeSpan remaining) {
        lock (syncRoot) {
            return timers.Exists(timer => timer.DueAt == now + remaining);
        }
    }

    public void Advance(TimeSpan duration) {
        DateTimeOffset target;
        lock (syncRoot) {
            target = now + duration;
        }

        while (true) {
            ManualTimer? next;
            lock (syncRoot) {
                next = timers.Where(timer => timer.DueAt <= target).MinBy(timer => timer.DueAt);
                if (next is null) {
                    now = target;
                    return;
                }

                now = next.DueAt!.Value;
                next.DueAt = next.Period > TimeSpan.Zero ? now + next.Period : null;
            }

            next.Fire();
        }
    }

    private sealed class ManualTimer : ITimer {
        private readonly ManualTimeProvider owner;
        private readonly TimerCallback callback;
        private readonly object? state;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) {
            this.owner = owner;
            this.callback = callback;
            this.state = state;
        }

        public DateTimeOffset? DueAt { get; set; }

        public TimeSpan Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period) {
            lock (owner.syncRoot) {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner.now + dueTime;
                Period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
            }

            return true;
        }

        public void Fire() => callback(state);

        public void Dispose() {
            lock (owner.syncRoot) {
                DueAt = null;
                owner.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync() {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
