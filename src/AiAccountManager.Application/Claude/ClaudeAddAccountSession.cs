using System.Text.Json.Serialization;
using CloudyWing.AiAccountManager.Application.Accounts;

namespace CloudyWing.AiAccountManager.Application.Claude;

/// <summary>
/// 記錄「新增帳號」流程的進度，使流程可跨頁面與重新啟動繼續或還原。
/// </summary>
/// <param name="SessionId">流程識別碼。</param>
/// <param name="ClearTransactionId">清除登入資料交易的識別碼，取消時用以還原清除前的狀態。</param>
/// <param name="InstallationId">流程所屬 Desktop 安裝識別碼。</param>
/// <param name="DataRootFingerprint">清除前經定位器重驗的資料根指紋。</param>
/// <param name="RootBinding">流程固定的受保護來源綁定，Cookie 檔缺少期間用以重建安裝描述。</param>
/// <param name="OriginalProfileId">開始時目前帳號已保存且已更新保存資料的 profile 識別碼；沒有可用快照時為 null。</param>
/// <param name="OriginalProfileRevision">更新保存資料後的原帳號 profile 版次；與 <c>OriginalProfileId</c> 同為 null 或同為非 null。</param>
/// <param name="Alias">開始時輸入的帳號別名。</param>
/// <param name="CurrentStage">目前流程階段。</param>
/// <param name="RecoveryFromStage">進入待復原前最後完成或開始的階段。</param>
/// <param name="StartedAtUtc">流程開始時間。</param>
/// <param name="UpdatedAtUtc">流程狀態最近更新時間。</param>
/// <param name="FailureCode">安全且穩定的失敗代碼。</param>
/// <param name="ProvenanceSchemaVersion">流程來源證據版本，目前固定為 1。</param>
/// <param name="PendingCleanups">
/// 先前流程結束後仍未刪除備份目錄的清除交易清單；舊格式日誌沒有此欄位，視為空清單。
/// </param>
public sealed record ClaudeAddAccountSession(
    Guid SessionId,
    Guid ClearTransactionId,
    string InstallationId,
    string DataRootFingerprint,
    ClaudeDesktopRootBinding RootBinding,
    Guid? OriginalProfileId,
    long? OriginalProfileRevision,
    string? Alias,
    ClaudeAddAccountSession.Stage CurrentStage,
    ClaudeAddAccountSession.Stage? RecoveryFromStage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? FailureCode,
    int ProvenanceSchemaVersion = 1,
    IReadOnlyList<ClaudeAddAccountSession.PendingClearCleanup>? PendingCleanups = null
) {
    /// <summary>
    /// 流程已結束但清除交易的備份目錄尚未刪除時，終態日誌記錄的失敗代碼。
    /// </summary>
    internal const string ClearCleanupPendingFailureCode = "clear_cleanup_pending";

    /// <summary>
    /// 日誌可保存的待清理交易筆數上限。
    /// </summary>
    public const int MaximumPendingCleanups = 32;

    /// <summary>
    /// 記錄一筆尚未刪除備份目錄的清除交易，保留以其所屬 Desktop 安裝清理所需的資料。
    /// </summary>
    /// <param name="TransactionId">清除登入資料交易的識別碼。</param>
    /// <param name="DataRootFingerprint">交易建立時經定位器重驗的資料根指紋。</param>
    /// <param name="RootBinding">交易所屬 Desktop 安裝的受保護來源綁定。</param>
    public sealed record PendingClearCleanup(
        Guid TransactionId,
        string DataRootFingerprint,
        ClaudeDesktopRootBinding RootBinding
    ) {
        /// <summary>
        /// 由記錄的來源綁定重建 Desktop 安裝描述，不經定位器。
        /// </summary>
        /// <returns>帶有已驗證來源綁定的安裝描述。</returns>
        public IClaudeDesktopInstallationLocator.Installation CreateInstallation() {
            ClaudeDesktopRootBinding.Observation source = RootBinding.Source;
            return new(
                source.InstallationId,
                source.Kind,
                source.DataRoot,
                DataRootFingerprint,
                source.AppUserModelId,
                source.ExecutablePath,
                null,
                RootBinding
            );
        }
    }

    /// <summary>
    /// 定義新增帳號流程 journal 的階段。
    /// </summary>
    public enum Stage {
        /// <summary>已寫入流程紀錄並準備清除交易，Desktop 檔案尚未變動。</summary>
        Prepared,

        /// <summary>正在套用清除。</summary>
        ClearApplyStarted,

        /// <summary>清除已套用。</summary>
        Cleared,

        /// <summary>正在啟動 Desktop。</summary>
        LaunchStarted,

        /// <summary>等待使用者在 Desktop 登入。</summary>
        AwaitingSignIn,

        /// <summary>「完成並保存」進行中。</summary>
        Completing,

        /// <summary>「取消」進行中。</summary>
        CancelStarted,

        /// <summary>清除或還原中斷，需以「取消」復原。</summary>
        RecoveryRequired,

        /// <summary>終態：帳號已保存。</summary>
        Completed,

        /// <summary>終態：流程已取消。</summary>
        Cancelled,

        /// <summary>取消或清除失敗復原時，清除前的登入資料已還原，尚待提交清除交易並寫入終態。</summary>
        Restored
    }

    /// <summary>
    /// 取得流程是否已進入終態。
    /// </summary>
    /// <value>已完成或已取消時為 <see langword="true" />。</value>
    [JsonIgnore]
    public bool IsTerminal => CurrentStage is Stage.Completed or Stage.Cancelled;

    /// <summary>
    /// 取得原帳號是否有可用的已保存快照。
    /// </summary>
    /// <value>開始時已更新原帳號保存資料時為 <see langword="true" />。</value>
    [JsonIgnore]
    public bool HasOriginalSnapshot => OriginalProfileId is not null;

    /// <summary>
    /// 由流程固定的來源綁定重建 Desktop 安裝描述，不經定位器。
    /// </summary>
    /// <returns>帶有已驗證來源綁定的安裝描述。</returns>
    public IClaudeDesktopInstallationLocator.Installation CreateInstallation() {
        return new PendingClearCleanup(ClearTransactionId, DataRootFingerprint, RootBinding).CreateInstallation();
    }

    /// <summary>
    /// 收集此流程結束後仍須清理的清除交易，含本筆流程待清理的交易與先前流程留下的清單。
    /// </summary>
    /// <returns>依「本筆交易、先前清單」順序排列的待清理交易；沒有時為空清單。</returns>
    public IReadOnlyList<PendingClearCleanup> CollectPendingCleanups() {
        List<PendingClearCleanup> pending = [];
        if (FailureCode == ClearCleanupPendingFailureCode) {
            pending.Add(new(ClearTransactionId, DataRootFingerprint, RootBinding));
        }

        if (PendingCleanups is not null) {
            pending.AddRange(PendingCleanups);
        }

        return pending;
    }
}
