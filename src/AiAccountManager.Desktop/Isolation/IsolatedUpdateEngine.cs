using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Updates;

namespace CloudyWing.AiAccountManager.Desktop.Isolation;

/// <summary>
/// 資料目錄被導向時使用的更新引擎：一律視為未安裝，不連線到發佈來源，也不讀寫已安裝版本的更新資料夾。
/// </summary>
public sealed class IsolatedUpdateEngine : IUpdateEngine {
    private const string UnsupportedMessage = "資料目錄被導向時不支援更新。";

    /// <inheritdoc/>
    public bool IsInstalled => false;

    /// <inheritdoc/>
    public string CurrentVersion => ApplicationVersion.FromAssembly(typeof(IsolatedUpdateEngine).Assembly);

    /// <inheritdoc/>
    public bool HasPendingUpdate => false;

    /// <inheritdoc/>
    public Task<UpdateOffer?> CheckAsync(UpdateSourceSelection source, CancellationToken cancellationToken)
        => Task.FromResult<UpdateOffer?>(null);

    /// <inheritdoc/>
    public Task DownloadAsync(UpdateOffer offer, IProgress<int> progress, CancellationToken cancellationToken)
        => throw new InvalidOperationException(UnsupportedMessage);

    /// <inheritdoc/>
    public void ApplyAndRestart(UpdateOffer offer) => throw new InvalidOperationException(UnsupportedMessage);

    /// <inheritdoc/>
    public void ApplyOnExit(UpdateOffer? offer) => throw new InvalidOperationException(UnsupportedMessage);
}
