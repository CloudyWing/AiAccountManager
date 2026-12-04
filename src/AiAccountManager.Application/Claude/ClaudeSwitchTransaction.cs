using System.Text.Json.Serialization;
using CloudyWing.AiAccountManager.Application.Accounts;

namespace CloudyWing.AiAccountManager.Application.Claude;

/// <summary>
/// 記錄 Claude Desktop 帳號切換及其可復原階段。
/// </summary>
/// <param name="TransactionId">交易識別碼。</param>
/// <param name="SourceProfileId">切換來源 profile 識別碼。</param>
/// <param name="TargetProfileId">切換目標 profile 識別碼。</param>
/// <param name="SourceProfileRevision">切換開始時的來源 profile 版次。</param>
/// <param name="TargetProfileRevision">切換開始時的目標 profile 版次。</param>
/// <param name="InstallationId">交易所屬 Desktop 安裝識別碼。</param>
/// <param name="CurrentStage">目前交易階段。</param>
/// <param name="StartedAtUtc">交易開始時間。</param>
/// <param name="UpdatedAtUtc">交易狀態最近更新時間。</param>
/// <param name="FailureCode">安全且穩定的失敗代碼。</param>
/// <param name="RecoveryFromStage">進入待復原前最後完成或開始的階段。</param>
/// <param name="ProvenanceSchemaVersion">交易來源證據版本；0 表示舊交易未提供來源證據。</param>
/// <param name="RootBinding">交易固定的受保護來源綁定；舊交易為 null。</param>
/// <param name="SwitchFailureCode">
/// 正向切換失敗當下的原始失敗代碼。復原失敗時 <c>FailureCode</c> 會改為復原步驟代碼，原始代碼保留於此；舊交易為 null。
/// </param>
/// <param name="RestoreVerified">
/// 復原已完成並驗證：history 與 auth 已還原、Desktop 已重新啟動且身分確認為來源帳號，只剩清理交易暫存與寫入
/// <c>RolledBack</c>。清理刪除交易目錄後才中斷時，據此判定不必再還原；只在清理期間為 true，其餘時間省略。
/// </param>
/// <param name="AuthRestoreCookiesOnly">
/// 本次復原的 auth 還原範圍已選定為只還原 Cookie 與 sidecar、保留 live config。選定後的重試在無法驗證目前身分時
/// 維持此範圍，避免把已確認為來源帳號的 config 當成外部改寫覆蓋；改為整批還原或復原完成時清除，其餘時間省略。
/// </param>
public sealed record ClaudeSwitchTransaction(
    Guid TransactionId,
    Guid SourceProfileId,
    Guid TargetProfileId,
    long SourceProfileRevision,
    long TargetProfileRevision,
    string InstallationId,
    ClaudeSwitchTransaction.Stage CurrentStage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? FailureCode,
    ClaudeSwitchTransaction.Stage? RecoveryFromStage = null,
    int ProvenanceSchemaVersion = 0,
    ClaudeDesktopRootBinding? RootBinding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SwitchFailureCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool RestoreVerified = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool AuthRestoreCookiesOnly = false
) {
    /// <summary>
    /// 定義 durable switch journal 的交易階段。
    /// </summary>
    public enum Stage {
        /// <summary>已寫入交易紀錄，尚未提交任何 Desktop 檔案。</summary>
        Prepared,

        /// <summary>Desktop 已正常關閉。</summary>
        DesktopClosed,

        /// <summary>來源認證快照已在關閉後更新。</summary>
        SourceCaptured,

        /// <summary>目標 auth 與 Cookie 回復材料已備妥。</summary>
        TargetBackedUp,

        /// <summary>Application journal 已保存 history preparation transaction ID，尚未開始 live apply。</summary>
        HistoryPreparationStarted,

        /// <summary>目標 Code index 已備份並完成 staging。</summary>
        HistoryPrepared,

        /// <summary>已寫入 journal，正在套用目標 Code index。</summary>
        HistoryApplyStarted,

        /// <summary>目標 Code index 已套用來源集合。</summary>
        HistoryApplied,

        /// <summary>已寫入 journal，正在套用目標 auth 與 Cookie。</summary>
        TargetAuthApplyStarted,

        /// <summary>目標 auth 與 Cookie 已套用。</summary>
        TargetAuthApplied,

        /// <summary>已寫入 journal，正在啟動目標 Claude Desktop。</summary>
        TargetLaunchStarted,

        /// <summary>Desktop 已重新啟動。</summary>
        TargetLaunched,

        /// <summary>目標 Desktop 身分已重新驗證。</summary>
        TargetVerified,

        /// <summary>目標身份已提交，只待清理本交易的 history 暫存。</summary>
        CommittedCleanupPending,

        /// <summary>需要完成或重試復原。</summary>
        RecoveryRequired,

        /// <summary>交易已提交。</summary>
        Committed,

        /// <summary>交易已回復至來源 profile。</summary>
        RolledBack
    }
}
