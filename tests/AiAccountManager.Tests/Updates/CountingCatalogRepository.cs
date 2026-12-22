using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Codex;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 計算帳號清單載入次數的儲存庫。
/// </summary>
internal sealed class CountingCatalogRepository : IAccountCatalogRepository {
    private readonly IAccountCatalogRepository inner;

    public CountingCatalogRepository(IAccountCatalogRepository inner) {
        this.inner = inner;
    }

    public int LoadCount { get; private set; }

    public Task<IAccountCatalogRepository.Snapshot> LoadAsync(CancellationToken cancellationToken) {
        LoadCount++;
        return inner.LoadAsync(cancellationToken);
    }

    public Task<IAccountCatalogRepository.SaveResult> SaveAsync(
        IReadOnlyList<CodexAccountProfile> accounts,
        string expectedSha256,
        CancellationToken cancellationToken
    ) => inner.SaveAsync(accounts, expectedSha256, cancellationToken);
}
