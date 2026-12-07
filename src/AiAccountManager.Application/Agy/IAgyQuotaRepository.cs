using CloudyWing.AiAccountManager.Application.Accounts;

namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 定義保存 agy 額度快照的契約。
/// </summary>
public interface IAgyQuotaRepository {
    /// <summary>
    /// 載入最近一次保存的額度結果。
    /// </summary>
    /// <param name="cancellationToken">取消讀取作業的權杖。</param>
    /// <returns>額度資料及其版本；檔案不存在時為 <see langword="null" />。</returns>
    Task<Snapshot?> LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 以 expected hash 保存額度快照。
    /// </summary>
    /// <param name="view">額度資料與最後一次查詢狀態。</param>
    /// <param name="expectedSha256">讀取額度資料時取得的版本雜湊；檔案不存在時為 <see langword="null" />。</param>
    /// <param name="cancellationToken">取消寫入作業的權杖。</param>
    /// <returns>保存結果及更新後的資料。</returns>
    Task<SaveResult> SaveAsync(
        AgyQuotaSnapshot.View view,
        string? expectedSha256,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// 載入結果及內容雜湊。
    /// </summary>
    /// <param name="View">額度檢視；檔案存在但內容無效（損毀、不符 schema、過大）時為 <see langword="null" />。</param>
    /// <param name="Sha256">檔案內容的 SHA-256，內容無效時仍提供，讓呼叫端可覆寫該檔。</param>
    public sealed record Snapshot(AgyQuotaSnapshot.View? View, string Sha256);

    /// <summary>
    /// 描述額度資料保存結果。
    /// </summary>
    /// <param name="Saved">本次寫入是否成功。</param>
    /// <param name="Snapshot">成功時更新後的資料。</param>
    /// <param name="Conflict">資料已被其他操作更新時為 <see langword="true" />。</param>
    public sealed record SaveResult(bool Saved, Snapshot? Snapshot, bool Conflict);
}
