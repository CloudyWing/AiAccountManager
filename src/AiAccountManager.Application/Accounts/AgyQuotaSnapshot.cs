namespace CloudyWing.AiAccountManager.Application.Accounts;

/// <summary>
/// 保存目前登入的 Antigravity（agy）帳號各組模型的額度快照。
/// </summary>
/// <param name="RetrievedAtUtc">agy 輸出的擷取時間。</param>
/// <param name="Groups">agy 回報的額度組別，組名取自 agy 輸出。</param>
public sealed record AgyQuotaSnapshot(
    DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<AgyQuotaSnapshot.Group> Groups
) {
    /// <summary>
    /// 表示共用同一組額度的模型群組。
    /// </summary>
    /// <param name="Name">agy 回報的組別名稱。</param>
    /// <param name="FiveHour">5 小時視窗。</param>
    /// <param name="Weekly">每週視窗。</param>
    public sealed record Group(string Name, Window FiveHour, Window Weekly);

    /// <summary>
    /// 表示單一額度視窗。
    /// </summary>
    /// <param name="RemainingPercent">
    /// 剩餘百分比，範圍為 0 到 100。<paramref name="IsFull" /> 為 <see langword="true" /> 時必為 100，
    /// 為 <see langword="false" /> 時必為 0 到 99。
    /// </param>
    /// <param name="IsFull">剩餘額度為 100% 時為 <see langword="true" />。</param>
    /// <param name="ResetsAtUtc">重置時間；agy 未提供有效時間時為 <see langword="null" />。</param>
    public sealed record Window(int RemainingPercent, bool IsFull, DateTimeOffset? ResetsAtUtc);

    /// <summary>
    /// 定義額度畫面可呈現的查詢狀態。
    /// </summary>
    public enum RefreshStatus {
        /// <summary>尚無有效查詢結果。</summary>
        Unknown,

        /// <summary>正在查詢額度。</summary>
        Refreshing,

        /// <summary>最近一次查詢取得完整額度資料。</summary>
        Fresh,

        /// <summary>有先前成功快照，但最近一次查詢失敗。</summary>
        Stale,

        /// <summary>找不到 agy CLI。</summary>
        NotInstalled,

        /// <summary>額度查詢發生錯誤。</summary>
        Error,

        /// <summary>輸出缺少必要額度欄位或格式無法辨識。</summary>
        Incomplete
    }

    /// <summary>
    /// 提供額度快照與狀態。
    /// </summary>
    /// <param name="Snapshot">最近一次成功的額度快照。</param>
    /// <param name="Status">目前顯示狀態。</param>
    /// <param name="LastAttemptAtUtc">最近一次查詢嘗試時間。</param>
    /// <param name="Message">可供使用者採取行動的狀態說明。</param>
    /// <param name="FailureCount">連續失敗次數。</param>
    /// <param name="RetryAtUtc">排程刷新最早可再次查詢的時間。</param>
    public sealed record View(
        AgyQuotaSnapshot? Snapshot,
        RefreshStatus Status,
        DateTimeOffset? LastAttemptAtUtc,
        string? Message,
        int FailureCount = 0,
        DateTimeOffset? RetryAtUtc = null
    );
}
