namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 定義執行 agy 額度查詢後的結果類別。
/// </summary>
public enum AgyUsageOutcome {
    /// <summary>命令成功並回傳輸出。</summary>
    Success,

    /// <summary>找不到 agy CLI。</summary>
    NotInstalled,

    /// <summary>命令執行失敗或輸出超過上限。</summary>
    Failed,

    /// <summary>命令在時限內未結束。</summary>
    TimedOut
}

/// <summary>
/// 描述一次 agy 額度查詢的結果。
/// </summary>
/// <param name="Outcome">結果類別。</param>
/// <param name="Output">命令標準輸出全文；只有 <see cref="AgyUsageOutcome.Success" /> 時有值。</param>
public sealed record AgyUsageResult(AgyUsageOutcome Outcome, string? Output);

/// <summary>
/// 定義執行 <c>agy usage --json</c> 並取得原始輸出的契約。
/// </summary>
public interface IAgyUsageClient {
    /// <summary>
    /// 執行一次額度查詢。
    /// </summary>
    /// <param name="cancellationToken">取消查詢的權杖。</param>
    /// <returns>查詢結果與命令輸出。</returns>
    Task<AgyUsageResult> QueryAsync(CancellationToken cancellationToken);
}
