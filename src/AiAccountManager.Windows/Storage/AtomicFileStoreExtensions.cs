using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Windows.Storage;

/// <summary>
/// 提供以預期雜湊檢查衝突的寫入語意。
/// </summary>
internal static class AtomicFileStoreExtensions {
    /// <summary>
    /// 僅在現有檔案符合預期時寫入。
    /// </summary>
    /// <param name="store">原子檔案儲存體。</param>
    /// <param name="relativePath">相對於資料目錄的路徑。</param>
    /// <param name="expectedSha256">預期的現有雜湊值；<see langword="null" /> 代表檔案必須尚未存在。</param>
    /// <param name="content">要寫入的內容。</param>
    /// <param name="validate">驗證內容的函式。</param>
    /// <param name="cancellationToken">取消作業的權杖。</param>
    /// <returns>寫入結果；狀態為 <see cref="AtomicWriteStatus.Saved" /> 或 <see cref="AtomicWriteStatus.Conflict" />。</returns>
    /// <exception cref="InvalidDataException">新內容未通過驗證。</exception>
    public static async Task<AtomicWriteResult> SaveExpectedAsync(
        this AtomicFileStore store,
        string relativePath,
        string? expectedSha256,
        byte[] content,
        Func<byte[], bool> validate,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(validate);

        // 套件的 ExpectedSha256 為 null 代表無條件覆寫，因此 null 必須改用 CreateOnly。
        AtomicWriteOptions options = new() {
            CreateOnly = expectedSha256 is null,
            ExpectedSha256 = expectedSha256,
            Validate = validate
        };
        AtomicWriteResult result = await store.WriteAsync(relativePath, content, options, cancellationToken);
        if (result.Status == AtomicWriteStatus.ValidationFailed) {
            throw new InvalidDataException("新資料未通過 schema 驗證。");
        }

        return result;
    }
}
