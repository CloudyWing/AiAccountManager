namespace CloudyWing.AiAccountManager.Application.Updates;

/// <summary>
/// 協調更新來源提交與更新套用交接。
/// </summary>
public sealed class UpdateFeedApplyCoordinator {
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool applying;

    /// <summary>
    /// 取得更新來源的提交鎖。
    /// </summary>
    /// <param name="cancellationToken">取消等待的權杖。</param>
    /// <returns>釋放時歸還提交鎖的物件。</returns>
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken) {
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    internal bool IsApplying => applying;

    /// <summary>
    /// 凍結更新來源。呼叫前須持有 <see cref="EnterAsync"/> 取得的提交鎖。
    /// </summary>
    public void BeginApply() => applying = true;

    /// <summary>
    /// 解除更新來源的凍結。
    /// </summary>
    /// <returns>解除完成的工作。</returns>
    public async Task CancelApplyAsync() {
        using IDisposable lease = await EnterAsync(CancellationToken.None);
        applying = false;
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable {
        private SemaphoreSlim? gate = gate;

        public void Dispose() => Interlocked.Exchange(ref gate, null)?.Release();
    }
}
