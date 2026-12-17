# 設計文件：Claude 新增帳號（本機清除登入資料）

- lineSlug：`claude-add-account`
- 需求摘要：`C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\handoff\claude-add-account\requirement-summary.md`
- 盤點報告：`C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\report\claude-add-account\survey-impact-scope.md`
- 程式碼基準：分支 `fix/claude-switch-stale-token`，HEAD `562a193`
- UI 基準：app-name `desktop`；baseline-path `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-style-baseline.md`；sample-path `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-component-sample.html`；用途為實作基準版

路徑縮寫（全文適用）：

| 縮寫 | 絕對路徑 |
| --- | --- |
| `APP` | `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude` |
| `ACC` | `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Accounts` |
| `WIN` | `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Windows\Claude` |
| `UI` | `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop` |
| `TST` | `C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude` |
| `CTS` | `C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Components.Tests\Claude` |
| `BASE` | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-style-baseline.md` |

## 1. 需求摘要

Claude Desktop 新版登出時會作廢該帳號在本工具快照中的登入資料，因此工具不能再要求使用者「在 Desktop 登出後登入另一個帳號」。本線在 Claude 頁新增「新增帳號」流程，以本機清除 `config.json` 的 `oauth:tokenCache`、`oauth:tokenCacheV2`、`lastKnownAccountUuid` 與 Cookie 資料庫及其 sidecar 讓 Desktop 回到登入畫面，不呼叫登出。流程由工具關閉與啟動 Desktop，使用者登入後按「完成並保存」，工具關閉 Desktop 並保存帳號；流程中可「取消」，原帳號有可用快照時還原原帳號。

功能面新增需求 #1 至 #5：一鍵流程、清除前處理目前帳號（已保存且驗證通過者自動重新保存，否則先取得確認）、取消並還原、重新登入已保存帳號時更新同一筆、流程不改動任何帳號的 Code Session 索引。程式面需求 #6 移除引導使用者在 Desktop 登出的文字，改為引導「新增帳號」。

技術脈絡：既有保存流程（`ClaudeAccountService.CaptureCurrentProfileAsync`）只檢查而不關閉 Desktop；既有切換（`ClaudeDesktopSwitchService.SwitchAsync`）要求目前身分為已保存且已驗證的帳號，且生產設定一定覆蓋目標帳號的 Session 清單；Cookie 檔不存在時安裝定位器回 `data-layout-unknown`。本設計因此新增獨立的流程服務與流程 journal，取消時以清除交易的備份還原，不經過 `SwitchAsync`。

驗收方向：從只有一個已保存帳號的狀態，以「新增帳號」加入第二個帳號，兩個帳號雙向切換皆成功，過程中未在 Claude Desktop 按登出。

## 2. 系統設計

### 2.1 元件拆分與模組邊界

| 元件 | 層 | 新增或修改 | 職責 |
| --- | --- | --- | --- |
| `ClaudeAddAccountSession` | Application（`APP\ClaudeAddAccountSession.cs`） | 新增 | 流程 journal 的 record 與 `Stage` 列舉，跨頁面與重新啟動保存流程狀態 |
| `ClaudeAddAccountService` | Application（`APP\ClaudeAddAccountService.cs`） | 新增 | 流程編排：`StartAsync`、`CompleteAsync`、`CancelAsync`，每個入口各自取得一次 `ClaudeOperationGate` 租約 |
| `IClaudeAccountRepository` | Application | 修改 | 新增流程 journal 的 `LoadAddAccountSessionAsync`、`SaveAddAccountSessionAsync` |
| `WindowsClaudeAccountRepository` | Windows | 修改 | 以 DPAPI 保護的獨立檔 `claude-profiles/add-account-session.json` 實作上述兩個方法 |
| `IClaudeDesktopProfileStore` | Application | 修改 | 新增 `PrepareClearAuthAsync`，以既有 durable 交易準備「移除三個認證鍵、刪除 Cookie 資料庫與 sidecar」的變更 |
| `WindowsClaudeDesktopProfileStore` | Windows | 修改 | 實作 `PrepareClearAuthAsync`；`ReplaceAuthFields` 改為可輸出不含三個認證鍵的 config |
| `ClaudeAccountService` | Application | 修改 | 拆出保存核心 `CaptureResolvedCoreAsync`；`PageState` 新增流程狀態；保存與清單變更在流程進行中擋下 |
| `ClaudeDesktopSwitchService` | Application | 修改 | 預覽在流程進行中擋下（新 `PreviewOutcome.AddAccountInProgress`）；需求 #6 訊息改寫 |
| `ClaudeQuotaService` | Application | 修改 | 需求 #6 訊息改寫 |
| `ClaudeAddAccountDialog.razor` | Desktop（`UI\Components\Claude\ClaudeAddAccountDialog.razor`） | 新增 | 流程對話框，三種模式：確認清除、處理中、等待登入 |
| `ClaudePage.razor` | Desktop | 修改（`[REWRITE]` 保存卡片） | 以「新增帳號」區塊取代保存卡片；持有對話框模式；流程進行中覆蓋身分橫幅訊息 |
| `ClaudeRemoveAccountDialog.razor` | Desktop | 修改 | 需求 #6 訊息改寫 |
| `Program.cs` | Desktop | 修改 | 註冊 `ClaudeAddAccountService` 為 singleton |

模組邊界：

- `ClaudeAddAccountService` 不參考 `ClaudeDesktopSwitchService` 與 `ClaudeSessionHistorySyncService`，建構子也不注入兩者。需求 #5 由相依性結構保證。
- 保存一律經 `ClaudeAccountService.CaptureResolvedCoreAsync`。流程服務不自行組 `ClaudeAccountProfile` 或呼叫 `SaveProfileAsync`，需求 #4 的「同身分更新同一筆」沿用 `ClaudeAccountService.cs:272-365` 的判定。
- Cookie 檔缺少期間（清除後到使用者登入後 Desktop 重建 Cookie 為止），流程服務不呼叫 `IClaudeDesktopInstallationLocator` 的任何方法。這段期間需要的 `Installation` 一律以 journal 的 `RootBinding` 重建（見 2.4）。

### 2.2 介面定義

#### `ClaudeAddAccountSession`（`APP\ClaudeAddAccountSession.cs`）

```csharp
public sealed record ClaudeAddAccountSession(
    Guid SessionId,
    Guid ClearTransactionId,
    Guid? CancelTransactionId,
    string InstallationId,
    string DataRootFingerprint,
    ClaudeDesktopRootBinding RootBinding,
    Guid? OriginalProfileId,
    long? OriginalProfileRevision,
    bool ClearTransactionCommitted,
    string? Alias,
    ClaudeAddAccountSession.Stage CurrentStage,
    ClaudeAddAccountSession.Stage? RecoveryFromStage,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? FailureCode,
    int ProvenanceSchemaVersion = 1
) {
    public enum Stage {
        Prepared,           // journal 已寫入，清除交易已準備，live 檔未變動
        ClearApplyStarted,  // 正在套用清除
        Cleared,            // 清除已套用
        LaunchStarted,      // 正在啟動 Desktop
        AwaitingSignIn,     // 等待使用者在 Desktop 登入
        Completing,         // 「完成並保存」進行中
        CancelStarted,      // 「取消」進行中
        RecoveryRequired,   // 清除或還原中斷，需以「取消」復原
        Completed,          // 終態：已保存
        Cancelled           // 終態：已取消
    }

    public bool IsTerminal => CurrentStage is Stage.Completed or Stage.Cancelled;

    public bool HasOriginalSnapshot => OriginalProfileId is not null;

    public IClaudeDesktopInstallationLocator.Installation CreateInstallation();
}
```

- `OriginalProfileId` 與 `OriginalProfileRevision`：開始時目前帳號已保存且驗證通過，並在清除前完成重新保存時填入；兩者同為 null 或同為非 null。非 null 代表「原帳號有可用快照」（需求 #3）。
- `ClearTransactionCommitted`：原帳號沒有可用快照時，清除套用後立即 `CommitTransactionAsync` 並設為 true；有可用快照時保留交易備份作為取消的還原材料，直到完成或取消才提交。
- `Alias`：開始時輸入的別名，長度上限 80，供重新啟動後的「完成並保存」沿用。
- `CreateInstallation()` 回傳 `new Installation(RootBinding.Source.InstallationId, RootBinding.Source.Kind, RootBinding.Source.DataRoot, DataRootFingerprint, RootBinding.Source.AppUserModelId, RootBinding.Source.ExecutablePath, Observation: null, Binding: RootBinding)`，與 `WindowsClaudeDesktopInstallationLocator.CreateInstallation(source, binding)`（`WIN\WindowsClaudeDesktopInstallationLocator.cs:441-450`）的輸出欄位一致。`DataRootFingerprint` 取自清除前經定位器重驗的 `Installation.DataRootFingerprint`。

#### `IClaudeAccountRepository` 新增成員

```csharp
Task<ClaudeAddAccountSession?> LoadAddAccountSessionAsync(CancellationToken cancellationToken);

Task SaveAddAccountSessionAsync(ClaudeAddAccountSession session, CancellationToken cancellationToken);
```

- 檔案：`claude-profiles/add-account-session.json`，外層比照 switch journal 的 `ProtectedJournalDocument`（`WIN\WindowsClaudeAccountRepository.cs:762-775`），以 `DpapiSecretProtector` 保護整份 payload，schema 版本 1，大小上限沿用 `MaximumTransactionBytes`。
- 驗證：`SessionId`、`ClearTransactionId` 非空；`ProvenanceSchemaVersion == 1`；`RootBinding` 通過既有 `IsValidBinding` 且 `InstallationId` 等於 `RootBinding.Source.InstallationId`；`OriginalProfileId` 與 `OriginalProfileRevision` 同為 null 或同為非 null，revision 大於 0；`Alias` 長度不超過 80；時間為 UTC 且 `UpdatedAtUtc >= StartedAtUtc`。
- 覆寫限制：既有檔非終態時，`SessionId`、`ClearTransactionId`、`RootBinding`、`OriginalProfileId`、`OriginalProfileRevision` 必須相同，`CancelTransactionId` 只能由 null 變為非 null，否則丟 `InvalidDataException`。既有檔為終態時可寫入新的 `SessionId`。寫入使用 `AtomicJsonFileStore.WriteAsync` 的 expected SHA-256，衝突時丟 `IOException`。

#### `IClaudeDesktopProfileStore.PrepareClearAuthAsync`

```csharp
Task PrepareClearAuthAsync(
    IClaudeDesktopInstallationLocator.Installation installation,
    Guid transactionId,
    CancellationToken cancellationToken
);
```

- 前置檢查依序為：`ValidateInstallation`；`installation.Binding` 非 null；`EnsureDesktopNotRunningAsync`；`ReadLocalStateKeyDigestAsync` 結果等於 `installation.Binding.LocalStateEncryptedKeySha256`。
- Cookie 位置取 `LocateSnapshotCookieFiles(root, installation.Binding.Source.CookieRelativePath)`（`WIN\WindowsClaudeDesktopProfileStore.cs:571-590`），只刪檔，不刪 `Network` 目錄。
- 以 `CreateTransaction(installation, transactionId).Prepare` 寫入五個 `FileChange`：`config.json` 為移除三個認證鍵後的內容；Cookie 資料庫、`Cookies-journal`、`Cookies-wal`、`Cookies-shm` 的 `Content` 皆為 null（刪除；不存在的檔案維持不存在）。
- 套用、還原與提交沿用既有 `ApplyRestoreAsync`、`RestoreTransactionAsync`、`CommitTransactionAsync`，不新增成員。
- `ReplaceAuthFields(byte[] configBytes, ClaudeAccountProfile.DesktopSnapshot snapshot)` 改為委派給 `ReplaceAuthFields(byte[] configBytes, string? tokenCacheJson, string? tokenCacheV2Json, string? lastKnownAccountUuid)`；清除時三個參數皆為 null，輸出保留其餘屬性的原值與順序。

#### `ClaudeAddAccountService`（`APP\ClaudeAddAccountService.cs`）

建構子注入 `IClaudeAccountRepository`、`IClaudeDesktopInstallationLocator`、`IClaudeDesktopProcessController`、`IClaudeDesktopProfileStore`、`IClaudeOAuthClient`、`IIdentityFingerprinter`、`ClaudeAccountService`、`ClaudeOperationGate`、`IClock`；內部以 `new ClaudeDesktopIdentityReader(profileStore, oauthClient, identityFingerprinter, accountRepository)` 建立身分讀取器（比照 `APP\ClaudeDesktopSwitchService.cs:57`）。關閉逾時常數 `CloseTimeout = TimeSpan.FromSeconds(20)`。

```csharp
public event EventHandler? StateChanged;

public Task<StartResult> StartAsync(string? alias, bool reloginConfirmed, CancellationToken cancellationToken);
public Task<CompleteResult> CompleteAsync(CancellationToken cancellationToken);
public Task<CancelResult> CancelAsync(CancellationToken cancellationToken);

public enum StartOutcome { Started, ConfirmationRequired, Blocked, Failed }
public sealed record StartResult(StartOutcome Outcome, string Message, string? OriginalDisplayName);

public enum CompleteOutcome { Saved, SignInIncomplete, NotSaved, Blocked }
public sealed record CompleteResult(CompleteOutcome Outcome, ClaudeAccountProfile? Profile, string Message);

public enum CancelOutcome { RestoredOriginal, RestoredUnverified, LeftSignedOut, DesktopStillRunning, RecoveryRequired, Blocked }
public sealed record CancelResult(CancelOutcome Outcome, string Message);
```

#### `ClaudeAccountService` 修改點

- 新增 `internal Task<CaptureResult> CaptureResolvedCoreAsync(IClaudeAccountRepository.Snapshot catalog, IClaudeDesktopInstallationLocator.Installation installation, string? alias, CancellationToken operationCancellationToken)`，內容為現行 `CaptureCurrentProfileAsync` 第 158 行至第 434 行（以 `installation` 取代 `locateResult.Installation`）。呼叫端必須已持有 `ClaudeOperationGate` 租約。
- 新增 `internal Task<IClaudeDesktopInstallationLocator.LocateResult> ResolveStoppedSourceAsync(ClaudeDesktopRootBinding.Observation? observation, IReadOnlyList<ClaudeAccountProfile> profiles, CancellationToken cancellationToken)`：`observation` 非 null 時呼叫 `ResolveObservationAfterStopAsync(observation)`，否則沿用現行以已保存 binding 解析的邏輯（`ClaudeAccountService.cs:618-652`）。現行 private 版本改為呼叫此方法並傳入 `pendingObservation`。
- `public CaptureCurrentProfileAsync` 保留，第 105-156 行的前置檢查不變，改為呼叫 `CaptureResolvedCoreAsync`；另在待復原檢查之後加入「流程 journal 非終態時回 `CaptureOutcome.AddAccountInProgress`」。
- `CaptureOutcome` 新增 `AddAccountInProgress`。
- `PageState` 新增第六個參數 `ClaudeAddAccountSession? AddAccountSession`（非終態才填入，終態視為 null）與屬性 `bool AddAccountInProgress => AddAccountSession is not null`。`LoadPageStateCoreAsync` 以 `LoadAddAccountSessionAsync` 載入；`HasSameObservableState` 加入此欄位比較。
- `SaveMetadataAsync`（別名、排序、移除）在流程 journal 非終態時回 `MetadataResult(false, "新增帳號進行中，完成或取消後才能變更帳號清單。")`。
- 新增 `internal void PublishPageState(PageState pageState)`，供流程服務在完成或取消後更新快取並觸發 `StateChanged`（內部呼叫既有 `SetPageState`）。
- `LoadPageStateCoreAsync` 由 private 改為 internal，供流程服務在已持有租約時載入頁面狀態。`ClaudeOperationGate` 不可重入，流程服務不得在租約內呼叫 `GetPageStateAsync`。
- 頁面狀態訊息調整（流程以外也會顯示於身分橫幅）：`LoadPageStateCoreAsync` 第 587-589 行 Desktop 執行中時覆寫為「已辨識 Claude Desktop，請先正常結束後再保存帳號。」的分支刪除，改為一律使用 `identity.Message`；第 575 行改為「請先開啟 Claude Desktop 供辨識。」；保存核心第 167 行改為「Claude Desktop 仍在執行，帳號沒有保存，請重試。」。公開 `CaptureCurrentProfileAsync` 前置檢查的第 133、152 行只在外部直接呼叫時出現，維持原文。

#### `ClaudeDesktopSwitchService` 修改點

- `BuildPreviewCoreAsync` 在待復原檢查（`APP\ClaudeDesktopSwitchService.cs:563-571`）之後載入流程 journal，非終態時回 `SwitchPreview.Failed(PreviewOutcome.AddAccountInProgress, ...)`，訊息「新增帳號進行中，完成或取消後才能切換帳號。」。`SwitchAsync` 第 104-122 行重建預覽時因 `CanProceed == false` 一併擋下，不另加檢查。
- `PreviewOutcome` 新增 `AddAccountInProgress`。

#### `ClaudeAddAccountDialog.razor`（`UI\Components\Claude\ClaudeAddAccountDialog.razor`）

```csharp
public enum DialogMode { ConfirmRelogin, Working, AwaitingSignIn, Interrupted }

[Parameter] public bool Visible { get; set; }
[Parameter] public DialogMode Mode { get; set; }
[Parameter] public string? ConfirmMessage { get; set; }
[Parameter] public string? ProgressMessage { get; set; }
[Parameter] public string? StatusMessage { get; set; }
[Parameter] public Severity StatusSeverity { get; set; } = Severity.Info;
[Parameter] public bool IsSubmitting { get; set; }
[Parameter] public EventCallback OnConfirmRelogin { get; set; }
[Parameter] public EventCallback OnComplete { get; set; }
[Parameter] public EventCallback OnCancel { get; set; }
```

- 外殼整段複用 `BASE#常用模式範例/對話框外殼（aam-dialog）` 的 `CodexLoginDialog` 骨架：`MudDialog Visible="@Visible" Options="@DialogOptions" ActionsClass="aam-dialog-actions" TitleClass="aam-dialog-title" ContentClass="aam-dialog-content"`，`TitleContent` 為 `MudText Typo.h6`「新增 Claude 帳號」，內容 `MudStack Spacing="3"`。
- `DialogOptions`：`CloseButton = false`、`CloseOnEscapeKey = false`、`BackdropClick = false`、`MaxWidth = MaxWidth.Small`、`FullWidth = true`（D4、D11 已確認）。不綁定 `VisibleChanged`，對話框只由頁面狀態關閉。
- 內容順序為說明文字在前、`MudProgressLinear Indeterminate="true" Color="Color.Primary"` 在後（D6 已確認），進度條只在 `Working` 與 `AwaitingSignIn` 顯示。
- 流程中的錯誤以對話框內 `MudAlert Severity="@StatusSeverity" Variant="Variant.Outlined"` 顯示，寫法沿用 `UI\Components\Claude\ClaudeSwitchConfirmationDialog.razor:60-63` 的 `StatusMessage`。
- 按鈕（依模式）：

| 模式 | 說明文字 | 按鈕（由左至右） |
| --- | --- | --- |
| `ConfirmRelogin` | `MudAlert Severity.Warning Variant.Outlined` 內顯示 `ConfirmMessage` | 「清除並繼續」`Color.Error` `Variant.Text`（`BASE` 已統一慣例「移除與刪除確認按鈕」）呼叫 `OnConfirmRelogin`；「取消」`Color.Error` `Variant.Text`（D1 已確認）呼叫 `OnCancel` |
| `Working` | `ProgressMessage` | 「取消」與「完成並保存」皆停用 |
| `AwaitingSignIn` | 「請在 Claude Desktop 登入要加入的帳號，完成後按「完成並保存」。」 | 「取消」`Color.Error` `Variant.Text` 呼叫 `OnCancel`；「完成並保存」`Color.Primary` `Variant.Filled`（D2 已確認）呼叫 `OnComplete`；`IsSubmitting` 時兩者停用，按鈕文字分別改為「正在取消…」「正在保存…」 |
| `Interrupted` | 「新增帳號沒有完成。按「取消」還原 Claude Desktop 的登入資料。」 | 「取消」可用；「完成並保存」停用 |

### 2.3 資料流向

```mermaid
sequenceDiagram
    participant P as ClaudePage
    participant S as ClaudeAddAccountService
    participant A as ClaudeAccountService
    participant R as IClaudeAccountRepository
    participant D as IClaudeDesktopProcessController
    participant F as IClaudeDesktopProfileStore
    P->>S: StartAsync(alias, reloginConfirmed)
    S->>S: 定位安裝、讀取並驗證目前身分
    alt 需確認且未確認
        S-->>P: ConfirmationRequired（未變動任何檔案）
    end
    S->>D: CloseGracefullyAsync(20 秒)
    opt 目前帳號已保存且驗證通過
        S->>A: CaptureResolvedCoreAsync（重新保存原帳號）
    end
    S->>R: SaveAddAccountSession(Prepared)
    S->>F: PrepareClearAuthAsync → ApplyRestoreAsync
    opt 原帳號沒有可用快照
        S->>F: CommitTransactionAsync
    end
    S->>D: LaunchAsync
    S->>R: SaveAddAccountSession(AwaitingSignIn)
    P->>S: CompleteAsync
    S->>D: CloseGracefullyAsync
    S->>A: CaptureResolvedCoreAsync（保存新帳號）
    S->>F: CommitTransactionAsync（未提交時）
    S->>R: SaveAddAccountSession(Completed)
    P->>S: CancelAsync
    S->>D: CloseGracefullyAsync
    alt 原帳號有可用快照
        S->>F: RestoreTransactionAsync(replaceExternalLiveChanges: true) → Commit
        S->>D: LaunchAsync，驗證身分為原帳號
    else 沒有可用快照
        S->>F: PrepareClearAuthAsync(新交易) → Apply → Commit
        S->>D: LaunchAsync
    end
    S->>R: SaveAddAccountSession(Cancelled)
```

### 2.4 流程步驟（三個入口）

每個入口開頭取得 `ClaudeOperationGate.EnterAsync` 租約，結束時釋放，入口之間不持有租約。進入 `ClearApplyStarted` 之後的回復步驟使用 `CancellationToken.None`，比照 `RollBackAfterFailureAsync`。

#### StartAsync

1. 別名正規化（`Trim`，空白視為 null），超過 80 字元回 `Blocked`「帳號別名最多 80 個字元。」。
2. 載入 catalog、switch journal、流程 journal。switch journal 待復原或 `CommittedCleanupPending` 回 `Blocked`「有尚未完成的帳號切換，完成復原或清理後才能新增帳號。」；流程 journal 非終態回 `Blocked`「新增帳號已在進行中。」。
3. 定位安裝。`ObserveRunningAsync` 找到執行中 Desktop 時記下 `observation` 與 `desktopWasRunning = true`，以 observation 的 installation 讀身分；否則以 `ResolveStoppedSourceAsync(null, catalog.Profiles)` 定位。都找不到時回 `Blocked`「請先開啟 Claude Desktop，再按「新增帳號」。」。
4. 讀取程序狀態，`Unknown` 回 `Blocked`「目前無法確認 Claude Desktop 的狀態，請稍後重試。」。
5. `identityReader.ReadAsync(installation, catalog.Profiles)` 判定路徑：
   - 路徑 A：`Status == Verified` 且 `MatchedProfile` 非 null。
   - `Status == Unknown`（身分讀取或 profile API 失敗）：回 `Blocked`「目前無法驗證 Claude Desktop 帳號，請稍後重試。」，不提供清除。
   - 路徑 B：其餘狀態（`Verified` 但沒有對應保存、`ReauthenticationRequired`、`Mismatch`，含 Desktop 未登入）。`reloginConfirmed == false` 時回 `ConfirmationRequired`，訊息見 2.6，`OriginalDisplayName` 為 `MaskedEmail`；此時尚未關閉 Desktop、尚未寫入任何檔案。
6. Desktop 執行中時 `CloseGracefullyAsync(installation, CloseTimeout)`，回 false 回 `Failed`「Claude Desktop 未能正常關閉，沒有清除登入資料。」。
7. 取得停止後的安裝：有 observation 時 `ResolveStoppedSourceAsync(observation, catalog.Profiles)`，否則沿用步驟 3 的結果。
8. 路徑 A：呼叫 `CaptureResolvedCoreAsync(catalog, stoppedInstallation, null)`。結果不是 `Saved`，或保存的 `ProfileId` 不等於步驟 5 的 `MatchedProfile.ProfileId`，回 `Failed`「無法重新保存目前帳號，沒有清除登入資料。」並在 `desktopWasRunning` 時 `LaunchAsync`。成功時記下 `OriginalProfileId` 與新 revision，binding 取該 profile snapshot 的 `RootBinding`（重新以 `ResolveBoundAsync` 取得帶 `Binding` 的 installation）。
9. 路徑 B 取得 binding：`stoppedInstallation.Binding` 非 null 時沿用；否則逐一載入已保存 profile 的 snapshot，取 `ClaudeDesktopIdentityReader.HasSameSource` 成立且 Local State key 摘要相同者的 `RootBinding` 並以 `ResolveBoundAsync` 重驗；仍沒有時呼叫 `CaptureStableSnapshotAsync(stoppedInstallation)`，取 `lease.Snapshot.RootBinding`（store 以觀察來源與無條件讀取的 Local State key 摘要建立，`WIN\WindowsClaudeDesktopProfileStore.cs:149-157`），以 `stoppedInstallation with { Binding = rootBinding }` 作為後續 installation，釋放 lease 並清空 snapshot bytes。
10. 產生 `SessionId`、`ClearTransactionId`，寫入 journal `Prepared`（含 `DataRootFingerprint`、`Alias`、`OriginalProfileId`、`OriginalProfileRevision`）。
11. `PrepareClearAuthAsync(installation, ClearTransactionId)` → 寫 `ClearApplyStarted` → `ApplyRestoreAsync(installation, ClearTransactionId)` → 寫 `Cleared`。路徑 B 隨即 `CommitTransactionAsync` 並寫 `ClearTransactionCommitted = true`。
12. 步驟 11 任一步丟例外：`RestoreTransactionAsync(installation, ClearTransactionId, replaceExternalLiveChanges: false, CancellationToken.None)` → `CommitTransactionAsync` → 寫 `Cancelled`（`FailureCode = "clear_failed"`）→ `desktopWasRunning` 時 `LaunchAsync` → 回 `Failed`「無法清除 Claude Desktop 的登入資料，已還原原本的狀態。」。還原也失敗時寫 `RecoveryRequired`（`RecoveryFromStage` 為失敗當下階段），回 `Failed`「清除登入資料沒有完成。請在新增帳號視窗按「取消」還原。」。
13. 寫 `LaunchStarted` → `LaunchAsync(installation)` → 寫 `AwaitingSignIn`。`LaunchAsync` 丟例外時仍寫 `AwaitingSignIn`，回 `Started` 並附訊息「Claude Desktop 沒有自動開啟，請自行開啟 Claude Desktop 並登入要加入的帳號。」。
14. 觸發 `StateChanged`，回 `Started`。

#### CompleteAsync

1. 載入流程 journal，`CurrentStage` 不是 `AwaitingSignIn` 或 `Completing` 時回 `Blocked`「目前沒有等待保存的新增帳號流程。」。寫 `Completing`。
2. `installation = session.CreateInstallation()`；讀程序狀態，`Running` 時 `CloseGracefullyAsync(installation, CloseTimeout)`，回 false 時寫回 `AwaitingSignIn` 並回 `NotSaved`「Claude Desktop 未能正常關閉，帳號沒有保存，請重試。」。`Unknown` 同樣回 `NotSaved`「目前無法確認 Claude Desktop 已關閉，帳號沒有保存，請重試。」。
3. `ResolveBoundAsync(session.RootBinding)`。`FailureCode == "data-layout-unknown"`（Cookie 尚未重建）時 `LaunchAsync`，寫回 `AwaitingSignIn`，回 `SignInIncomplete`「尚未偵測到 Claude Desktop 完成登入。請登入後再按「完成並保存」。」。其他失敗（`local-state-changed`、`data-root-changed`、`source-changed`、`desktop-not-stopped` 等，再次登入也不會消失）寫回 `AwaitingSignIn`，不啟動 Desktop，回 `NotSaved`「Claude Desktop 的資料與開始新增時不同，帳號沒有保存。請按「取消」結束新增流程。」。
4. `identityReader.ReadAsync(resolved, catalog.Profiles)`，`Status` 不是 `Verified`（未登入、`ReauthenticationRequired`、`Mismatch`）時同步驟 3 的處置與訊息；`Unknown` 時寫回 `AwaitingSignIn`，回 `NotSaved`「目前無法驗證 Claude Desktop 帳號，帳號沒有保存，請重試。」，不啟動 Desktop。
5. `CaptureResolvedCoreAsync(catalog, resolved, session.Alias)`。不是 `Saved` 時寫回 `AwaitingSignIn`，回 `NotSaved`，訊息為 `CaptureResult.Message`。
6. `ClearTransactionCommitted == false` 時 `CommitTransactionAsync(resolved, ClearTransactionId)`；提交失敗不影響保存結果，寫入 `FailureCode = "clear_cleanup_pending"` 後仍進入終態，交易目錄留待下次流程開始前重試清理（見 2.5 的「殘留交易」）。
7. 寫 `Completed`，以 `ClaudeAccountService.GetPageStateAsync` 的同一份載入邏輯（租約內呼叫 `LoadPageStateCoreAsync`）更新頁面狀態並 `PublishPageState`，觸發 `StateChanged`，回 `Saved`「已保存 {帳號顯示名稱}。」。Desktop 維持關閉，依需求 #1 字面。

#### CancelAsync

1. 載入流程 journal，沒有非終態 journal 時回 `Blocked`「目前沒有進行中的新增帳號流程。」。
2. `installation = session.CreateInstallation()`。
3. 依 `CurrentStage` 分派：
   - `Prepared`：live 檔尚未變動，不呼叫 `RestoreTransactionAsync`（交易目錄可能尚未建立，`DurableFileTransaction.RestoreAsync` 在目錄不存在時丟 `IOException`，`WIN\WindowsClaudeHistoryCleanupFileSystem.cs:245-247`）。呼叫 `CommitTransactionAsync` 清理可能已建立的交易目錄；目錄不存在時 `Cleanup` 的行為由 T042 的 `CancelAsync_PreparedWithoutTransactionDirectory_Cancels` 與 T010 的 `CommitTransactionAsync_MissingDirectory_*` 測試確認，丟例外時捕捉並視為已清理。程序狀態為 `NotRunning` 時 `LaunchAsync`，寫 `Cancelled`，回 `RestoredOriginal`「已取消新增帳號，Claude Desktop 的登入資料沒有變動。」。
   - `ClearApplyStarted`、`RecoveryRequired` 且 `RecoveryFromStage` 屬於清除階段：Desktop 執行中時先關閉，`RestoreTransactionAsync(..., replaceExternalLiveChanges: true)` → `CommitTransactionAsync` → `LaunchAsync` → 寫 `Cancelled`，回 `RestoredOriginal`「新增帳號沒有完成，已還原 Claude Desktop 原本的登入資料。」。
   - `Cleared`、`LaunchStarted`、`AwaitingSignIn`、`Completing`、`CancelStarted`、`RecoveryRequired` 且 `RecoveryFromStage` 屬於取消階段：進入步驟 4。
4. 寫 `CancelStarted`。讀程序狀態，`Running` 時 `CloseGracefullyAsync`；回 false 時寫回原階段，回 `DesktopStillRunning`「Claude Desktop 未能正常關閉。請結束 Claude Desktop 後再按「取消」。」。`Unknown` 同樣處置。
5. 原帳號有可用快照（`HasOriginalSnapshot`，此時 `ClearTransactionCommitted == false`）：
   1. `RestoreTransactionAsync(installation, ClearTransactionId, replaceExternalLiveChanges: true, CancellationToken.None)` → `CommitTransactionAsync`。
   2. `LaunchAsync(installation)` → `identityReader.ReadAsync(installation, catalog.Profiles)`。
   3. 身分為 `Verified` 且 `MatchedProfile.ProfileId == OriginalProfileId`：寫 `Cancelled`，回 `RestoredOriginal`「已取消新增帳號，Claude Desktop 已切回 {原帳號顯示名稱}。」。
   4. 身分讀取結果為 `ReauthenticationRequired` 或 `FailureDetail == ClaudeDesktopIdentityReader.RejectedDetail`：寫 `Cancelled`，回 `RestoredUnverified`「已還原原帳號，但原帳號保存的登入資料已失效。請用「新增帳號」重新登入這個帳號。」。
   5. 其餘（含啟動例外與身分不符）：寫 `Cancelled`，回 `RestoredUnverified`「已還原原帳號的登入資料，但無法確認 Claude Desktop 已登入原帳號。請按「重新讀取身分」確認。」。
6. 原帳號沒有可用快照：
   1. 首次進入時產生 `CancelTransactionId` 並寫入 journal；續行時沿用。
   2. `PrepareClearAuthAsync(installation, CancelTransactionId)` → `ApplyRestoreAsync` → `CommitTransactionAsync`，使流程中登入的任何帳號也被清除。交易 `Prepare` 在交易目錄已存在時載入既有內容（`WIN\WindowsClaudeHistoryCleanupFileSystem.cs:91-95`），因此中斷後重跑為續行。
   3. `LaunchAsync`，寫 `Cancelled`，回 `LeftSignedOut`「已取消新增帳號。原帳號沒有可用的保存資料，請在 Claude Desktop 登入原帳號後，用「新增帳號」保存。」。
7. 步驟 5-1 或 6-2 丟例外：`ApplyRestoreAsync` 尚未開始前的例外寫回 `AwaitingSignIn`；之後的例外寫 `RecoveryRequired`（`RecoveryFromStage = CancelStarted`），回 `RecoveryRequired`「取消沒有完成，請再按一次「取消」。」。
8. 進入終態後更新頁面狀態並觸發 `StateChanged`（同 CompleteAsync 步驟 7）。

### 2.5 互斥與既有交易的共存

| 機制 | 位置 | 處置 |
| --- | --- | --- |
| switch journal 待復原或待清理時開始新增 | `ClaudeAddAccountService.StartAsync` 步驟 2 | 擋下 |
| 流程進行中預覽切換 | `ClaudeDesktopSwitchService.BuildPreviewCoreAsync` | `PreviewOutcome.AddAccountInProgress` |
| 流程進行中保存目前帳號 | `ClaudeAccountService.CaptureCurrentProfileAsync` | `CaptureOutcome.AddAccountInProgress`（流程內部呼叫 `CaptureResolvedCoreAsync`，不經此檢查） |
| 流程進行中別名、排序、移除 | `ClaudeAccountService.SaveMetadataAsync` | 擋下，保護 `OriginalProfileId` 在取消前仍存在 |
| 額度查詢 | `ClaudeQuotaService.RefreshAsync` | 不擋。只讀已保存快照，各自取得單次租約 |
| 殘留交易 | 清除交易提交失敗（`FailureCode = "clear_cleanup_pending"`） | 下一次 `StartAsync` 在步驟 2 之後讀取前一筆終態 journal，`FailureCode == "clear_cleanup_pending"` 時以其 `CreateInstallation()` 重試 `CommitTransactionAsync`，失敗只記錄不擋下 |
| 應用程式關閉 | `ExclusiveOperationCoordinator.StopAccepting` 取消租約 | 已寫入的 `Stage` 保留，下次進入 Claude 頁時以 `Interrupted` 或 `AwaitingSignIn` 模式顯示對話框 |

### 2.6 使用者可見文字

| 位置 | 文字 |
| --- | --- |
| 新增帳號區塊標題 | 新增帳號 |
| 新增帳號區塊說明 | 加入另一個 Claude 帳號，或重新登入已失效的帳號。 |
| 新增按鈕 | 新增帳號；處理中為「正在準備…」 |
| 確認清除（有顯示名稱） | {顯示名稱} 尚未保存或登入已失效，清除後要重新登入這個帳號。 |
| 確認清除（沒有顯示名稱） | 目前 Claude Desktop 的帳號尚未保存或登入已失效，清除後要重新登入這個帳號。 |
| 處理中（開始） | 正在關閉 Claude Desktop 並清除登入資料。 |
| 處理中（完成） | 正在關閉 Claude Desktop 並保存帳號。 |
| 處理中（取消） | 正在關閉 Claude Desktop 並還原原帳號。 |
| 身分橫幅（流程進行中覆蓋 `CurrentIdentity.Message`） | 新增帳號進行中，完成或取消後會更新目前身分。 |
| 空狀態說明 | 按下方「新增帳號」加入第一個帳號。 |

停用原因（`AddAccountDisabledReason`，以 `Typo.caption` `mud-text-secondary` 顯示於按鈕下方）：

| 條件 | 文字 |
| --- | --- |
| `isBusy` | 請等目前作業完成後再新增帳號。 |
| `IsRecoveryRequired` | 請先完成待復原的切換，才能新增帳號。 |
| `IsCleanupPending` | 請先重試清理暫存資料，才能新增帳號。 |
| `CurrentIdentity.Status` 為 `UnsupportedInstallation` | 目前 Claude Desktop 安裝不受支援，無法新增帳號。 |
| `CurrentIdentity.Status` 為 `AmbiguousInstallation` | 目前找到多個安裝位置，無法安全新增帳號。 |

`CanStartAddAccount = hasLoadedPage && !isBusy && !IsRecoveryRequired && !IsCleanupPending && pageState?.AddAccountInProgress != true && CurrentIdentity.Status is not (UnsupportedInstallation or AmbiguousInstallation)`。Desktop 執行中不再是停用條件，由流程自行關閉。

### 2.7 版面資訊層級

本線為「版面規劃」，無 Demo；版面依據為需求摘要的區塊清單與 `BASE`。視覺數值不寫入本文件，取自 `BASE` 的「已統一慣例」與 confirmed-choices D1、D2、D4、D6、D8、D11（來源為使用者於本線對話的逐題選定）。

| 區塊 | 層級 | 位置 | 理由 |
| --- | --- | --- | --- |
| 帳號清單與切換（既有） | P0 主要動作區 | 維持身分橫幅之下、頁面主體 | 使用者進入 Claude 頁的主要目的是切換帳號 |
| 新增帳號區塊 | P1 次要資訊區 | 頁面底部，取代原保存卡片的位置，沿用 `add-account-card` 虛線卡 | 只在偶爾加入帳號或重新登入失效帳號時使用，使用頻率低於切換 |
| 新增流程進行中的狀態與操作 | 流程進行中提升為進頁即見 | 模態對話框 `ClaudeAddAccountDialog`，流程以外不顯示 | 流程跨越使用者在 Desktop 登入的時間，回到工具時必須立即看到「完成並保存」與「取消」；清除後 Desktop 處於未登入，誤離開流程會使使用者不知道如何回到原帳號 |

**本次未變更**：頁首、頁面訊息區、身分橫幅的結構與動作、帳號卡片、切換確認對話框、移除確認對話框的結構。

**需你確認**：

| 項目 | 為何需要你決定 |
| --- | --- |
| D5 對話框內容區 `MudStack` 間距 | 待決策項 D5 未確認；本設計取 `Spacing="3"`，來源為整段複用 D11 已確認比照的 `CodexLoginDialog` 骨架 |
| 「確認清除」模式的兩顆按鈕同為 `Color.Error` `Variant.Text` | 兩者分別取自已統一慣例與 D1，外觀相同只靠文字區分；要改用其他樣式屬於元件樣式選擇，不可自由裁量 |

互動六態：

| 狀態 | 呈現 |
| --- | --- |
| 載入中 | 沿用頁面既有載入卡；對話框在 `pageState` 載入後才依 `AddAccountSession` 決定顯示 |
| 空資料 | 沿用空狀態卡，說明改為「按下方「新增帳號」加入第一個帳號。」 |
| 錯誤 | 流程進行中顯示於對話框內 `StatusMessage` Alert；流程結束（完成、取消、開始失敗）顯示於頁面訊息區 `operationMessage`（D8） |
| 停用 | 新增按鈕停用時以 caption 顯示 2.6 的停用原因；對話框按鈕依模式停用 |
| 提交中 | `isBusy` 期間 `RunPageActionAsync` 擋下重複呼叫；對話框 `IsSubmitting` 停用兩顆按鈕並改顯示進行中文字 |
| 大量資料 | 對話框內容只有固定文字與單則 Alert，不含清單；帳號清單沿用既有捲動 |

響應式：桌面 WPF 承載，沿用 `MudDialog` `MaxWidth.Small` `FullWidth` 與頁面既有單欄堆疊，不新增斷點。

輸入控制項：本線唯一的輸入控制項是別名 `MudTextField`，沿用既有新增卡片。`BASE` 元件契約只涵蓋日期、時間、日期時間與下拉選單，本線不使用這四類控制項；涉及別名欄位的 T-code 仍附元件沿用標註，contract-source 指向 `BASE` 的新增帳號卡骨架。

### 2.8 空白情境明文表態

#### 開始新增（StartAsync，需求 #1、#2）

| 情境 | 決策 |
| --- | --- |
| 無資料 | 沒有任何已保存帳號且 Desktop 未執行：無法定位安裝，回 `Blocked`「請先開啟 Claude Desktop，再按「新增帳號」。」。沒有已保存帳號但 Desktop 執行中：以觀察結果建立 binding，走路徑 B（需確認）。Desktop 未登入任何帳號：走路徑 B。不產生補償資料 |
| 資料異常 | `config.json` 重複屬性、Cookie sidecar 不合規、兩種 Cookie 路徑並存、Local State key 摘要與 binding 不符：`PrepareClearAuthAsync` 丟例外，live 檔未變動，回 `Failed` 並在 Desktop 原本執行中時重新啟動。重新保存原帳號時的 `BindingMismatch`、`Conflict`：不清除，回 `Failed` |
| 外部呼叫失敗 | profile API 失敗（身分 `Unknown`）：回 `Blocked`，不提供清除。`CloseGracefullyAsync` 逾時：回 `Failed`，不清除。`LaunchAsync` 失敗：流程仍進入 `AwaitingSignIn`，提示自行開啟 Desktop。不重試 |
| 併發衝突 | `ClaudeOperationGate` 序列化同程序內所有 Claude 作業；journal 以 expected SHA-256 寫入，衝突丟 `IOException`（`Prepared` 之前發生時 live 檔未變動）；每次 live 變動前交易 guard 重查 Desktop 未執行，使用者在清除期間開啟 Desktop 時交易丟例外並走 2.4 StartAsync 步驟 12 |

#### 完成並保存（CompleteAsync，需求 #1、#4）

| 情境 | 決策 |
| --- | --- |
| 無資料 | 沒有非終態 journal：回 `Blocked`。使用者尚未登入（Cookie 未重建或沒有帳號 UUID）：回 `SignInIncomplete`，重新啟動 Desktop，維持 `AwaitingSignIn` |
| 資料異常 | 保存核心回 `BindingMismatch`（多筆同身分、來源不同）：回 `NotSaved` 並沿用保存核心訊息，維持 `AwaitingSignIn`，使用者可取消。登入的帳號已在清單：保存核心更新同一筆（需求 #4），不另行處理 |
| 外部呼叫失敗 | profile API 失敗：回 `NotSaved`，不啟動 Desktop，可重試。關閉逾時：回 `NotSaved`，可重試。清除交易提交失敗：保存結果不變，記 `clear_cleanup_pending`，下一次開始時重試清理 |
| 併發衝突 | catalog SHA-256 衝突：保存核心回 `Conflict`，維持 `AwaitingSignIn`。保存期間 Desktop 被重新啟動：保存核心既有的程序狀態檢查回 `DesktopRunning`，維持 `AwaitingSignIn` |

#### 取消（CancelAsync，需求 #3、#5）

| 情境 | 決策 |
| --- | --- |
| 無資料 | 沒有非終態 journal：回 `Blocked`。原帳號沒有可用快照：清除流程中登入的任何帳號後啟動 Desktop，回 `LeftSignedOut` 並告知自行登入 |
| 資料異常 | 交易目錄遺失或 manifest 不符（`RestoreTransactionAsync` 丟例外）：寫 `RecoveryRequired`，回 `RecoveryRequired`，保留交易資料不清理 |
| 外部呼叫失敗 | 關閉逾時：回 `DesktopStillRunning`，請使用者結束 Desktop 後重按「取消」。啟動或身分驗證失敗：還原已完成，回 `RestoredUnverified` 並說明如何確認 |
| 併發衝突 | 使用者在流程中登入其他帳號屬外部改寫，`replaceExternalLiveChanges: true` 覆蓋為清除前內容；交易 guard 在每次 live 變動前重查 Desktop 未執行 |

#### 移除引導登出的文字（需求 #6）

| 情境 | 決策 |
| --- | --- |
| 無資料 | 不涉及資料讀寫，刻意排除，見 §8 |
| 資料異常 | 刻意排除，見 §8 |
| 外部呼叫失敗 | 刻意排除，見 §8 |
| 併發衝突 | 刻意排除，見 §8 |

### 2.9 需求 #6 的逐處判定

判定準則：訊息要求使用者「在 Claude Desktop 登入某個帳號」，而該帳號不是 Desktop 目前登入的帳號時，執行它必須先在 Desktop 登出，改為引導「新增帳號」；訊息要求「重新保存」時，新 UI 沒有獨立的保存入口，同樣改為引導「新增帳號」。對象是 Desktop 目前帳號且只需在 Desktop 完成登入時，不需要登出，維持原文。

| 位置 | 原文 | 判定 | 新文字 | T-code |
| --- | --- | --- | --- | --- |
| `UI\Components\Pages\ClaudePage.razor:186-208` | 保存卡片標題、說明「在 Claude Desktop 登入要加入的帳號並正常結束程式，再保存目前帳號。」 | 改（需求 #6 指名） | 2.6 新增帳號區塊 | T020 |
| `APP\ClaudeDesktopSwitchService.cs:16-17` | 目標帳號保存的登入資料已失效，請在 Claude Desktop 登入此帳號後重新保存。在 Claude Desktop 登出會使保存的登入資料失效。 | 改（需求 #6 指名） | 目標帳號保存的登入資料已失效，請用「新增帳號」重新登入此帳號。 | T050 |
| `APP\ClaudeDesktopSwitchService.cs:1231` | 目標帳號保存的登入資料已失效，已還原原帳號。請在 Claude Desktop 登入目標帳號後重新保存。 | 改（需求 #6 指名） | 目標帳號保存的登入資料已失效，已還原原帳號。請用「新增帳號」重新登入目標帳號。 | T050 |
| `APP\ClaudeDesktopSwitchService.cs:15` | 目標帳號與保存時的身分不一致，請重新保存。 | 改（目標帳號、重新保存） | 目標帳號與保存時的身分不一致，請用「新增帳號」重新登入此帳號。 | T050 |
| `APP\ClaudeDesktopSwitchService.cs:154、657、662、668` | 目標帳號的登入資料已遺失或失效，請重新保存此帳號。 | 改（目標帳號、重新保存） | 目標帳號的登入資料已遺失或失效，請用「新增帳號」重新登入此帳號。（154 保留後句「未修改 Claude Desktop 資料。」） | T050 |
| `APP\ClaudeDesktopSwitchService.cs:636、641` | 來源帳號的資料與目前安裝不符，請重新保存來源帳號。 | 改（重新保存） | 來源帳號的資料與目前安裝不符，請用「新增帳號」重新登入來源帳號。 | T050 |
| `APP\ClaudeQuotaService.cs:185` | 此帳號的登入資料已遺失或失效，請在 Claude Desktop 重新登入並重新保存帳號。 | 改（已保存帳號，可能不是目前帳號） | 此帳號的登入資料已遺失或失效，請用「新增帳號」重新登入此帳號。 | T051 |
| `APP\ClaudeQuotaService.cs:197、253、291` | 登入已失效，請在 Claude Desktop 重新登入並重新保存帳號。 | 改（同上） | 登入已失效，請用「新增帳號」重新登入此帳號。 | T051 |
| `UI\Components\Pages\ClaudePage.razor:869` | 此帳號需要重新驗證，請在 Claude Desktop 登入後重新保存。 | 改（已保存帳號） | 此帳號需要重新驗證，請用「新增帳號」重新登入此帳號。 | T052 |
| `UI\Components\Pages\ClaudePage.razor:134` | 請先在 Claude Desktop 登入，再保存目前帳號。 | 改（保存入口移除） | 按下方「新增帳號」加入第一個帳號。 | T020 |
| `UI\Components\Pages\ClaudePage.razor:894-920` `CaptureDisabledReason` | 含「請先正常結束 Claude Desktop，再保存目前帳號。」等 | 刪除（保存入口移除） | 由 `AddAccountDisabledReason` 取代 | T020 |
| `UI\Components\Claude\ClaudeRemoveAccountDialog.razor:9` | …之後無法再切換到這個帳號，需重新登入並保存。Claude Desktop 目前的登入狀態與 Code Session 不受影響。 | 改（保存入口移除） | …之後無法再切換到這個帳號，要再加入時請用「新增帳號」。Claude Desktop 目前的登入狀態與 Code Session 不受影響。 | T053 |
| `APP\ClaudeAccountService.cs:587-589` | 已辨識 Claude Desktop，請先正常結束後再保存帳號。（Desktop 執行中時覆寫身分橫幅訊息） | 刪除（保存入口移除，Desktop 執行中可直接新增） | 改用 `identity.Message` | T016 |
| `APP\ClaudeAccountService.cs:575` | 請先開啟 Claude Desktop 供辨識，再正常結束後保存帳號。 | 改（保存入口移除） | 請先開啟 Claude Desktop 供辨識。 | T016 |
| `APP\ClaudeAccountService.cs:167` | 請先正常結束 Claude Desktop，再保存目前帳號。（保存核心內） | 改（流程內顯示於對話框） | Claude Desktop 仍在執行，帳號沒有保存，請重試。 | T016 |
| `APP\ClaudeAccountService.cs:133、152` | 公開 `CaptureCurrentProfileAsync` 前置檢查訊息 | 維持（只在外部直接呼叫時出現，見 B1） | 不變 | 無 |
| `APP\ClaudeDesktopIdentityReader.cs:100、209、221` | 請在 Claude Desktop 重新登入。等 | 維持（目前帳號，不需登出） | 不變 | 無，見 §8 |
| `UI\Components\Pages\ClaudePage.razor:734、913` | 請先在 Claude Desktop（完成／重新）登入，再重新讀取身分。 | 維持（目前帳號，不需登出） | 不變 | 無，見 §8 |
| `APP\ClaudeAccountService.cs:601` | 無法驗證 Claude Desktop 身分，請確認已登入後重新讀取。 | 維持（目前帳號） | 不變 | 無，見 §8 |
| `UI\Components\Pages\ClaudePage.razor:15` | 切換 Claude Desktop 登入帳號，… | 維持（頁面用途說明，非引導） | 不變 | 無，見 §8 |

`ClaudePage.razor:913` 位於 `CaptureDisabledReason` 內，隨 T020 一併刪除。

## 3. 技術選型

| 項目 | 選定方案 | 理由 |
| --- | --- | --- |
| 清除登入資料 | `IClaudeDesktopProfileStore.PrepareClearAuthAsync` 搭配既有 `DurableFileTransaction`（刪除型 `FileChange`、備份、guard） | 沿用已有測試的備份、套用、還原與外部改寫偵測；中斷時可由交易目錄續行或還原 |
| 取消時還原原帳號 | 原帳號有可用快照時，以清除交易的備份 `RestoreTransactionAsync(replaceExternalLiveChanges: true)` 還原 | 這是切換失敗回復使用的同一個還原機制；不需定位器，Cookie 缺少時仍可執行；不觸及 Code Session 索引（需求 #5）；還原內容即為清除前已重新保存的位元組 |
| 流程狀態保存 | 獨立 journal 檔 `claude-profiles/add-account-session.json`，DPAPI 保護 | 流程跨越使用者登入時間，必須跨頁面與重新啟動；switch journal 的 `IsValidTransaction` 要求來源與目標 profile，無法描述沒有目標帳號的流程 |
| Cookie 缺少期間取得安裝描述 | `ClaudeAddAccountSession.CreateInstallation()` 由 journal 的 `RootBinding` 與 `DataRootFingerprint` 重建 | 定位器在 Cookie 缺少時回 `data-layout-unknown`；process controller 的 `HasSourceEvidence`、profile store 的 `ValidateInstallation` 與交易建構子的根目錄身分核對都不經定位器 |
| 作業閘門 | 三個入口各自取得單次租約 | 跨登入時間持有租約會阻擋額度刷新、更新套用與 WebView 重建，且關閉主視窗時會被取消 |

排除的替代方案：

- 排除以 `ClaudeDesktopSwitchService.SwitchAsync` 切回原帳號：Desktop 未登入時預覽在 `ClaudeDesktopSwitchService.cs:617-626` 擋下，且生產設定一定覆蓋目標帳號的 Session 清單，違反需求 #5。
- 排除呼叫 Claude 登出 API 或在 Desktop 內登出：會作廢原帳號保存的登入資料，需求摘要已列為排除項目。
- 排除以 `PrepareRestoreAsync` 套用原帳號 profile snapshot 作為取消：需要 profile snapshot 的 `RootBinding` 與 installation 的 binding 逐字相等，路徑 B 沒有快照，且清除交易的備份已含相同內容。
- 排除跨入口持有 `ClaudeOperationGate` 租約：理由見上表。
- 排除修改定位器使其容許 Cookie 缺少：Cookie 缺少期間以 journal binding 重建安裝描述即可，修改定位器會放寬所有既有呼叫端的資料根完整性檢查。
- 排除以空的 SQLite 資料庫取代刪除 Cookie：實機只驗證過刪除，空資料庫的行為沒有證據。

技術風險：

| 風險 | 影響 | 處置 |
| --- | --- | --- |
| Desktop 改版新增其他登入資料位置 | 清除後 Desktop 仍保持登入 | 需求摘要假設清單已記載；完成時以身分讀取確認，同帳號登入時保存核心更新同一筆 |
| Desktop 啟動到登入畫面時是否立即重建 Cookie 不明 | 影響 Cookie 缺少期間的長短 | 設計不依賴答案：Cookie 缺少期間不呼叫定位器，完成時以 `ResolveBoundAsync` 成功作為登入完成的條件之一 |
| 清除交易備份在流程期間存放未加密的 config 與 Cookie 於 Desktop 資料根 | 與切換交易相同的暴露面 | 路徑 B 清除後立即提交；路徑 A 在完成或取消時提交；提交失敗於下一次開始時重試 |
| `RestoreTransactionAsync(replaceExternalLiveChanges: true)` 會把整份 `config.json` 還原為清除前內容 | 流程期間 Desktop 寫入的非認證設定被還原 | 與切換失敗回復的既有行為相同，列入 §7 |

## 4. 分階段實作步驟

相依關係：Phase 1 阻塞全部。Phase 2 阻塞 Phase 3、Phase 4。Phase 3 與 Phase 4 修改同一個服務與頁面，依序執行。Phase 5 修改 `ClaudePage.razor`，在 Phase 2 之後執行，與 Phase 3、Phase 4 無邏輯相依。Phase 6 在 Phase 3、Phase 4 之後執行。同一 Phase 內標 `[P]` 的任務可並行。

| Phase | 目標 | 涉及檔案 | 預期產出 |
| --- | --- | --- | --- |
| 1 | 流程 journal、repository、清除交易準備、保存核心拆分與測試替身 | `ACC`、`APP`、`WIN`、`TST` | 新契約可編譯，repository 與 profile store 的單元測試通過 |
| 2 `[REWRITE]` | 以「新增帳號」區塊取代保存卡片，完成開始流程到等待登入的垂直切片 | `APP`、`UI`、`TST`、`CTS` | 按「新增帳號」後 Desktop 被關閉、清除並重新啟動，對話框顯示等待登入 |
| 3 | 完成並保存 | `APP`、`UI`、`TST` | 登入後按「完成並保存」，新帳號出現在清單且已驗證 |
| 4 | 取消與中斷復原 | `APP`、`UI`、`TST` | 取消後依原帳號是否有可用快照還原或停在未登入；中斷流程可由「取消」復原 |
| 5 | 移除引導登出的文字 | `APP`、`UI`、`TST`、`CTS` | 2.9 判定為「改」的訊息全部更新 |
| 6 | 使用者文件 | `C:\Workspace\Demo\AiAccountManager\README.md` | README 功能段落描述新增帳號流程 |

### Phase 1 — 流程 journal 與清除交易

- 目標：建立 2.2 的 `ClaudeAddAccountSession`、repository 兩個方法、`PrepareClearAuthAsync`、`CaptureResolvedCoreAsync` 與 `ResolveStoppedSourceAsync(observation, ...)`，以及兩套測試替身。
- 既有行為處置立場：`CaptureCurrentProfileAsync` 的公開行為不變（並存）。公開方法的觸發條件是外部直接呼叫的保存，本設計後的生產程式碼沒有 UI 入口呼叫它，保留作為 §7 B1 決定前的保存 API 與既有 24 處測試的入口；`CaptureResolvedCoreAsync` 的觸發條件是流程服務在已持有租約時呼叫。
- `ReplaceAuthFields` 拆出參數版本後，既有 `PrepareRestoreAsync` 的輸出位元組不變。

### Phase 2 — 開始新增與等待登入 [REWRITE]

- 目標：`ClaudeAddAccountService.StartAsync`、2.5 的互斥接線、`PageState.AddAccountSession`、`ClaudeAddAccountDialog`、頁面新增帳號區塊與對話框模式切換、DI 註冊。
- 頁面流程：按「新增帳號」→ `RunPageActionAsync(PageAction.StartAddAccount)` → `StartAsync(newAlias, reloginConfirmed: false)`；回 `ConfirmationRequired` 時 `addDialogMode = ConfirmRelogin` 並顯示 `ConfirmMessage`；按「清除並繼續」→ `StartAsync(newAlias, reloginConfirmed: true)`；按確認模式的「取消」只關閉對話框，不呼叫服務。`Started` 後清空 `newAlias` 並 `ReloadPageStateAsync`。`Blocked`、`Failed` 關閉對話框並以 `operationMessage`（`Severity.Error`）顯示。
- 對話框顯示條件：`pageState?.AddAccountSession is not null || addDialogMode == ConfirmRelogin || (isBusy && activeAction == PageAction.StartAddAccount)`。模式：`isBusy` 且 `activeAction` 為三個流程動作之一時為 `Working`；`AddAccountSession.CurrentStage` 為 `AwaitingSignIn` 或 `Completing` 時為 `AwaitingSignIn`；其餘非終態階段為 `Interrupted`。
- `PageAction` 新增 `StartAddAccount`、`CompleteAddAccount`、`CancelAddAccount`，`ActiveActionText` 與例外訊息 switch 補上三個分支，文字取 2.6 的處理中文字與「無法完成新增帳號作業，請重新載入後再試。」。
- `ClaudeAddAccountService.StateChanged` 由頁面訂閱並在 `DisposeAsync` 解除，處理方式比照既有 `Accounts.StateChanged`。
- `CanEditCatalog` 與 `CanRequestSwitch` 加上 `pageState?.AddAccountInProgress != true`；`SwitchDisabledReason` 與 `CatalogDisabledReason` 在流程進行中回「新增帳號進行中，完成或取消後才能切換帳號。」與「新增帳號進行中，完成或取消後才能變更帳號清單。」。

#### P2 移除清單（既有元素，全部刪除）

| 元素 | 原因 |
| --- | --- |
| `ClaudePage.razor:186-208` 保存卡片的標題「保存目前 Desktop 帳號」、說明「在 Claude Desktop 登入要加入的帳號並正常結束程式，再保存目前帳號。」與按鈕文字「保存目前 Desktop 帳號」「正在保存…」 | 由新增帳號區塊取代（需求 #6、版面 P1） |
| `ClaudePage.razor:465-482` 頁面方法 `CaptureCurrentProfileAsync` | 保存入口改由流程完成 |
| `ClaudePage.razor:889-892` `CanCaptureCurrentProfile` | 由 `CanStartAddAccount` 取代 |
| `ClaudePage.razor:894-920` `CaptureDisabledReason`（含「請先正常結束 Claude Desktop，再保存目前帳號。」「請先在 Claude Desktop 重新登入，再重新讀取身分。」） | 由 `AddAccountDisabledReason` 取代；Desktop 執行中不再是停用條件 |
| `PageAction.Capture` 及 `ActiveActionText`（276 行）、例外訊息 switch（586 行）中的 `Capture` 分支 | 動作不存在 |
| `ClaudePage.razor:134` 空狀態說明「請先在 Claude Desktop 登入，再保存目前帳號。」 | 改為引導新增帳號 |
| `ClaudeComponentRenderTests.cs:535` 斷言「請先正常結束 Claude Desktop，再保存目前帳號。」 | 對應文字已刪除，改斷言新行為 |

### Phase 3 — 完成並保存

- 目標：`CompleteAsync`（2.4）與頁面 `CompleteAddAccountAsync`：`Saved` 時清空對話框狀態、`operationMessage = result.Message`、`Severity.Success`、`ReloadPageStateAsync`；`SignInIncomplete`、`NotSaved`、`Blocked` 時對話框維持顯示，`addStatusMessage = result.Message`，`addStatusSeverity` 依序為 `Warning`、`Error`、`Error`。
- 既有行為處置立場：需求 #4 由保存核心既有判定承擔，無取代或並存的既有路徑。

### Phase 4 — 取消與中斷復原

- 目標：`CancelAsync`（2.4）與頁面 `CancelAddAccountAsync`：終態結果（`RestoredOriginal`、`RestoredUnverified`、`LeftSignedOut`）關閉對話框並以 `operationMessage` 顯示，Severity 依序為 `Success`、`Warning`、`Info`；`DesktopStillRunning`、`RecoveryRequired`、`Blocked` 對話框維持顯示並以 `addStatusMessage`（`Warning`、`Error`、`Error`）顯示。
- 既有行為處置立場：需求 #3 原文「以既有切換機制還原」由 `RestoreTransactionAsync` 承擔，`SwitchAsync` 與 `RecoverPendingSwitchAsync` 不變，與本流程並存。`SwitchAsync` 的觸發條件是使用者在帳號卡片按切換；本流程取消的觸發條件是流程 journal 非終態時按「取消」。兩者因 2.5 的互斥不會同時存在。

### Phase 5 — 移除引導登出的文字

- 目標：2.9 判定為「改」的訊息與其測試斷言。
- 既有行為處置立場：取代。舊訊息字串全部移除，負向驗證見 §6。

### Phase 6 — 使用者文件

- 目標：依 §5「使用者文件」子節更新 README 功能段落，依 `workflow-orchestration` skill `references/doc-sync.md`「草稿原則」撰寫。

## 5. 影響範圍

### 需修改的既有檔案

| 檔案 | 修改內容 |
| --- | --- |
| `APP\IClaudeAccountRepository.cs` | 新增 `LoadAddAccountSessionAsync`、`SaveAddAccountSessionAsync` |
| `WIN\WindowsClaudeAccountRepository.cs` | 實作流程 journal 讀寫與驗證 |
| `APP\IClaudeDesktopProfileStore.cs` | 新增 `PrepareClearAuthAsync` |
| `WIN\WindowsClaudeDesktopProfileStore.cs` | 實作 `PrepareClearAuthAsync`；`ReplaceAuthFields` 參數化 |
| `APP\ClaudeAccountService.cs` | 保存核心拆分、`ResolveStoppedSourceAsync` 參數化、`PageState` 新欄位、`CaptureOutcome.AddAccountInProgress`、清單變更互斥、`PublishPageState` |
| `APP\ClaudeDesktopSwitchService.cs` | `PreviewOutcome.AddAccountInProgress` 與預覽互斥；需求 #6 訊息 |
| `APP\ClaudeQuotaService.cs` | 需求 #6 訊息 |
| `UI\Components\Pages\ClaudePage.razor` | 新增帳號區塊、對話框接線、`PageAction` 調整、互斥停用、身分橫幅覆蓋、需求 #6 訊息 |
| `UI\Components\Claude\ClaudeRemoveAccountDialog.razor` | 需求 #6 訊息 |
| `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Program.cs` | 註冊 `services.AddSingleton<ClaudeAddAccountService>()` |
| `TST\ClaudeTestDoubles.cs` | `ClaudeTestAccountRepository` 與 `ClaudeTestProfileStore` 實作新成員 |
| `TST\ClaudeComponentRenderTests.cs` | `FakeClaudeAccountRepository`、`FakeDesktopProfileStore` 實作新成員；`CreatePageServices` 註冊 `ClaudeAddAccountService`；更新與新增轉譯測試 |
| `TST\ClaudeAccountServiceTests.cs` | 流程互斥與保存核心測試 |
| `TST\ClaudeDesktopSwitchServiceTests.cs` | 預覽互斥測試；170、990、1010、1071 行字串斷言 |
| `TST\WindowsClaudeDesktopProfileStoreTests.cs` | `PrepareClearAuthAsync` 測試 |
| `TST\ClaudeAccountRepositoryTests.cs` | 流程 journal 讀寫測試 |
| `TST\ClaudeQuotaServiceTests.cs` | 需求 #6 訊息斷言 |
| `CTS\ClaudeRemoveAccountDialogTests.cs` | 第 36 行附近斷言新文字 |
| `C:\Workspace\Demo\AiAccountManager\README.md` | 見「使用者文件」子節 |

### 需新增的檔案

| 檔案 | 用途 |
| --- | --- |
| `APP\ClaudeAddAccountSession.cs` | 流程 journal record 與 `Stage` |
| `APP\ClaudeAddAccountService.cs` | 流程服務 |
| `UI\Components\Claude\ClaudeAddAccountDialog.razor` | 流程對話框 |
| `TST\ClaudeAddAccountServiceTests.cs` | 流程服務單元測試 |
| `CTS\ClaudeAddAccountDialogTests.cs` | 對話框 bUnit 測試 |

### 需修改的設定

無。不新增環境變數或設定檔；新 journal 檔位於既有 `claude-profiles` 資料目錄，執行時建立。

### 使用者文件

| 文件路徑 | 章節標題 | 影響原因 | 寫入深度 | 處置 |
| --- | --- | --- | --- | --- |
| `C:\Workspace\Demo\AiAccountManager\README.md` | 功能 | 第 20 行「保存前要求 Desktop 已正常結束」不再成立；需寫明以「新增帳號」加入帳號，工具會關閉、清除登入資料並重新啟動 Desktop，不需在 Desktop 登出〔需求 #1、#6〕 | 操作 | T060 |
| `C:\Workspace\Demo\AiAccountManager\README.md` | 功能 | 第 21 行只描述切換時覆蓋 Session 索引；需寫明新增帳號流程不變更任何帳號的 Session 索引〔需求 #5〕 | 操作 | T060 |
| `C:\Workspace\Demo\AiAccountManager\CHANGELOG.md` | 不適用 | 追加式文件，屬 `references/doc-sync.md`「適用範圍」排除類別，新增條目由發版流程處理 | 不適用 | 不需要：追加式文件由發版流程建立條目 |
| `C:\Workspace\Demo\AiAccountManager\docs\packaging.md` | 不適用 | 盤點報告第 9 節確認無 Claude 帳號操作描述 | 不適用 | 不需要：無相關段落 |

README 第 20 行與第 21 行同屬「功能」章節，以一條 T-code 處理。README 不含其他文件可作為權威的細部規則，深度依 `doc-placement` L2 標為 `操作`。

## 6. 驗證步驟

建置與測試環境（每個 Phase 共用，依 `C:\Workspace\Demo\AiAccountManager\AGENTS.local.md`）：

```powershell
$repo = 'C:\Workspace\Demo\AiAccountManager'
$sdkDir = Join-Path $repo '.local\ai-sessions\scratch\sdk-11'
New-Item -ItemType Directory -Force -Path $sdkDir | Out-Null
Set-Content -LiteralPath (Join-Path $sdkDir 'global.json') -Value '{"sdk":{"version":"11.0.101","rollForward":"disable"}}' -Encoding utf8NoBOM
$env:NUGET_PACKAGES = Join-Path $env:LOCALAPPDATA 'AiAccountManager\NuGet'
$env:DOTNET_CLI_HOME = Join-Path $repo '.local\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
Set-Location -LiteralPath $sdkDir
dotnet build "$repo\AiAccountManager.slnx" -c Release
dotnet test "$repo\tests\AiAccountManager.Tests\AiAccountManager.Tests.csproj" -c Release --no-build
dotnet test "$repo\tests\AiAccountManager.Components.Tests\AiAccountManager.Components.Tests.csproj" -c Release --no-build
```

建置的通過條件為 0 個錯誤，警告只有既有的 2 個 NU1903。下列各 Phase 的單一測試以 `--filter "FullyQualifiedName~<類別或方法>"` 執行。動態驗證只到淺層探針（單元測試與 `HtmlRenderer`／bUnit 轉譯）；需要實際 Claude Desktop 的關閉、清除、登入與雙向切換屬完整煙霧，於交付節點由 `integration-verify` 執行。

### Phase 1

- 正向：`ClaudeAccountRepositoryTests` 新測試 `SaveAddAccountSessionAsync_RoundTripsProtectedSession` 讀回欄位相等，檔案內容不含 `RootBinding.Source.DataRoot` 明文；`SaveAddAccountSessionAsync_RejectsReplacingPendingSessionWithDifferentId` 丟 `InvalidDataException`；`SaveAddAccountSessionAsync_AllowsNewSessionAfterTerminal` 成功。
- 正向：`WindowsClaudeDesktopProfileStoreTests` 新測試 `PrepareClearAuthAsync_ApplyRemovesAuthKeysAndCookieFiles` 套用後 `config.json` 不含三個認證鍵且其餘屬性原值保留，`Network\Cookies`、`Cookies-journal`、`Cookies-wal`、`Cookies-shm` 皆不存在，`Network` 目錄仍存在；`PrepareClearAuthAsync_RestoreTransactionRestoresOriginalBytes` 還原後五個檔案與清除前位元組相等；`PrepareClearAuthAsync_RestoreAfterCookiesRecreated_ReplacesExternalChanges` 在套用清除後另寫入新的 `config.json` 認證鍵與新的 `Network\Cookies`（模擬使用者在 Desktop 登入），以 `RestoreTransactionAsync(..., replaceExternalLiveChanges: true)` 還原後五個檔案與清除前位元組相等，清除前不存在的 sidecar 仍不存在；`CommitTransactionAsync_MissingDirectory_DoesNotThrowOrIsCaught` 確認交易目錄不存在時 `CommitTransactionAsync` 的行為，結果寫入測試名稱對應的斷言；`PrepareClearAuthAsync_RejectsRunningDesktop` 丟 `DesktopNotStoppedException` 且 live 檔未變動；`PrepareClearAuthAsync_RejectsMissingBinding` 丟 `InvalidDataException`。
- 正向：既有 `RestoreAsync_*` 與 `PrepareRestoreAsync_*` 全部通過，代表 `ReplaceAuthFields` 參數化未改變還原輸出。
- 負向：`rg -n "PrepareClearAuthAsync" C:\Workspace\Demo\AiAccountManager\tests` 在 `ClaudeTestDoubles.cs` 與 `ClaudeComponentRenderTests.cs` 各至少 1 筆命中（兩套替身皆已實作，未遺漏造成編譯失敗）。
- 負向：`ClaudeAccountServiceTests` 既有保存測試全部通過，未因保存核心拆分改變結果。

### Phase 2

- 正向：`ClaudeAddAccountServiceTests` 新測試：
  - `StartAsync_VerifiedSavedIdentity_ResavesClearsAndLaunches`：`ClaudeTestProcessController.Operations` 依序為 close、launch；原 profile revision 加 1；journal 階段為 `AwaitingSignIn`、`OriginalProfileId` 為原 profile、`ClearTransactionCommitted == false`。
  - `StartAsync_UnsavedIdentityWithoutConfirmation_ReturnsConfirmationRequiredWithoutChanges`：`CloseCallCount == 0`、journal 為 null、profile store 沒有任何交易操作。
  - `StartAsync_UnsavedIdentityConfirmed_CommitsClearTransactionImmediately`：`OriginalProfileId == null`、`ClearTransactionCommitted == true`。
  - `StartAsync_IdentityUnknown_Blocks`、`StartAsync_PendingSwitchJournal_Blocks`、`StartAsync_CloseTimeout_FailsWithoutClearing`、`StartAsync_ClearApplyFails_RestoresAndCancels`、`StartAsync_LaunchFails_StillAwaitsSignIn`。
- 正向：`ClaudeAccountServiceTests` 新測試 `SaveMetadataAsync_PendingAddAccountSession_Blocks`、`CaptureCurrentProfileAsync_PendingAddAccountSession_ReturnsAddAccountInProgress`；`ClaudeDesktopSwitchServiceTests` 新測試 `PreviewSwitchAsync_PendingAddAccountSession_ReturnsAddAccountInProgress`。
- 正向：`ClaudeComponentRenderTests` 新測試 `ClaudePage_ShowsAddAccountCard` 斷言 HTML 含「新增帳號」「加入另一個 Claude 帳號，或重新登入已失效的帳號。」「帳號別名（選填）」；`ClaudePage_PendingAddAccountSession_ShowsDialog` 斷言含「新增 Claude 帳號」「完成並保存」「請在 Claude Desktop 登入要加入的帳號」；`ClaudePage_ShowsReadOnlyIdentityWhileDesktopRunsAndDisablesCapture` 改名為 `ClaudePage_DesktopRunning_KeepsAddAccountEnabled` 並斷言新增按鈕未停用。
- 正向：`CTS\ClaudeAddAccountDialogTests.cs` 測試 `AwaitingSignIn_RendersCancelBeforeComplete`、`ConfirmRelogin_ShowsWarningAndClearButton`、`Submitting_DisablesBothButtons`、`EscapeKey_DoesNotClose`（比照 `C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Components.Tests\Codex\CodexDialogTests.cs` 的寫法）。
- 負向（逐項對照 P2 移除清單）：

```powershell
rg -n "保存目前 Desktop 帳號" C:\Workspace\Demo\AiAccountManager\src
rg -n "在 Claude Desktop 登入要加入的帳號並正常結束程式" C:\Workspace\Demo\AiAccountManager\src
rg -n "CanCaptureCurrentProfile|CaptureDisabledReason|PageAction\.Capture" C:\Workspace\Demo\AiAccountManager\src
rg -n "再保存目前帳號|再保存帳號" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop C:\Workspace\Demo\AiAccountManager\tests
rg -n "請先在 Claude Desktop 登入，再保存目前帳號" C:\Workspace\Demo\AiAccountManager\src
rg -n "Accounts\.CaptureCurrentProfileAsync" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop
rg -n "再正常結束後保存帳號|請先正常結束 Claude Desktop，再保存目前帳號" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAccountService.cs
```

  前六條命令皆無命中。第七條只命中第 152 行附近的公開 `CaptureCurrentProfileAsync` 前置檢查（「請先開啟 Claude Desktop 供辨識，再正常結束後保存帳號。」），`LoadPageStateCoreAsync` 與保存核心內不得命中。`rg -n "請先正常結束後再保存帳號" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAccountService.cs` 只命中第 133 行附近的公開方法前置檢查 1 筆。`rg -n "正在保存…" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor` 無命中（「正在保存…」只出現在 `ClaudeAddAccountDialog.razor`）。

### Phase 3

- 正向：`ClaudeAddAccountServiceTests` 新測試 `CompleteAsync_NewIdentity_SavesVerifiedProfileAndCommitsClearTransaction`（清單多 1 筆，`Status == Verified`，journal 為 `Completed`，交易提交 1 次）；`CompleteAsync_ExistingIdentity_UpdatesSameProfile`（筆數不變，revision 加 1，需求 #4）；`CompleteAsync_CookiesMissing_ReturnsSignInIncompleteAndRelaunches`；`CompleteAsync_IdentityUnknown_ReturnsNotSavedWithoutLaunch`；`CompleteAsync_UsesAliasFromSession`。
- 正向（需求 #5）：`CompleteAsync_DoesNotTouchSessionHistory`，以 `ClaudeTestHistoryStore` 確認流程期間沒有任何 history 操作。
- 負向：`rg -n "ClaudeSessionHistorySyncService|IClaudeSessionHistoryStore|ClaudeDesktopSwitchService" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountService.cs` 無命中。
- 負向：`CompleteAsync_ExistingIdentity_UpdatesSameProfile` 斷言 catalog 中該 `AccountUuid` 只有 1 筆。

### Phase 4

- 正向：`ClaudeAddAccountServiceTests` 新測試 `CancelAsync_WithOriginalSnapshot_RestoresClearTransactionAndVerifiesOriginal`（profile store 收到 `RestoreTransactionAsync(..., true)`，身分為原帳號，回 `RestoredOriginal`）；`CancelAsync_WithoutOriginalSnapshot_ClearsAgainAndLeavesSignedOut`（第二個交易 id 寫入 journal，回 `LeftSignedOut`）；`CancelAsync_OriginalRejected_ReturnsRestoredUnverified`；`CancelAsync_DesktopCannotClose_KeepsStage`；`CancelAsync_InterruptedDuringClear_RestoresOriginalFiles`；`CancelAsync_ResumeAfterRecoveryRequired_ReusesCancelTransactionId`；`CancelAsync_PreparedWithoutTransactionDirectory_Cancels`。
- 正向（需求 #5）：`CancelAsync_DoesNotTouchSessionHistory`。
- 正向：`ClaudeComponentRenderTests` 新測試 `ClaudePage_InterruptedAddAccountSession_ShowsInterruptedDialog` 斷言含「新增帳號沒有完成」。
- 負向：`CancelAsync_WithOriginalSnapshot_RestoresClearTransactionAndVerifiesOriginal` 斷言 `ClaudeTestProfileStore.Operations` 不含 `PrepareRestoreAsync`（取消不經 profile snapshot 套用）。
- 負向：`rg -n "SwitchAsync|PreviewSwitchAsync" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountService.cs` 無命中。

### Phase 5

- 正向：`ClaudeDesktopSwitchServiceTests.cs` 990、1010、1071 行改斷言 2.9 的新完整字串；170 行改斷言 `Does.Contain("請用「新增帳號」重新登入此帳號")`；`ClaudeQuotaServiceTests` 新增 `RefreshAsync_RejectedToken_GuidesAddAccount` 斷言「登入已失效，請用「新增帳號」重新登入此帳號。」；`CTS\ClaudeRemoveAccountDialogTests.cs` 斷言含「要再加入時請用「新增帳號」」與「Claude Desktop 目前的登入狀態與 Code Session 不受影響」。
- 負向：

```powershell
rg -n "登出" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Claude C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor
rg -n "重新保存" C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components
rg -n "在 Claude Desktop 重新登入並重新保存" C:\Workspace\Demo\AiAccountManager\src
rg -n "在 Claude Desktop 登入此帳號後|在 Claude Desktop 登入目標帳號後|在 Claude Desktop 登入後重新保存" C:\Workspace\Demo\AiAccountManager\src
rg -n "需重新登入並保存" C:\Workspace\Demo\AiAccountManager\src C:\Workspace\Demo\AiAccountManager\tests
```

  五條命令皆無命中。第二條若命中位於程式碼註解（例如 `ClaudeDesktopSwitchService.cs:517`），逐筆確認不屬於使用者可見字串並在結案報告列出。

### Phase 6

- 正向：`rg -n "新增帳號" C:\Workspace\Demo\AiAccountManager\README.md` 在「功能」章節至少 1 筆命中；同段寫明新增帳號不變更 Session 索引。
- 負向：`rg -n "保存前要求 Desktop 已正常結束" C:\Workspace\Demo\AiAccountManager\README.md` 無命中；`rg -n "登出" C:\Workspace\Demo\AiAccountManager\README.md` 只命中第 63 行附近的 Windows 解除安裝說明。

## 7. 已知盲點與未涵蓋情境

| 編號 | 類型 | 內容 | 原因 | 本設計的處置 |
| --- | --- | --- | --- | --- |
| B1 | 業務語意缺口 | Desktop 已登入且驗證通過、但帳號尚未保存（含第一次使用、沒有任何已保存帳號）時，新設計沒有「不清除就保存目前帳號」的入口，使用者必須確認清除後重新登入同一帳號才能保存。同理，在 Desktop 直接重新登入目前帳號後，也只能經清除流程更新其快照 | 需求摘要寫明新增帳號區塊「取代」保存卡片的入口，未說明是否仍保留不清除的保存路徑 | 依需求字面移除入口；`ClaudeAccountService.CaptureCurrentProfileAsync` 保留，使用者決定保留路徑時只需在頁面加入口，不需改服務 |
| B2 | 範圍取捨 | 需求 #3 原帳號「沒有可用快照」時取消後停在未登入。清除交易的備份其實含原帳號清除前的登入資料，技術上也能還原尚未保存的原帳號 | 需求字面以「可用快照」為還原條件 | 依字面：路徑 B 清除後立即提交交易，取消時再清除一次並停在未登入 |
| B3 | 範圍取捨 | 「完成並保存」後 Desktop 維持關閉，或重新啟動並登入新帳號 | 需求 #1 只寫「工具關閉 Desktop 並保存目前帳號」 | 依字面維持關閉 |
| B4 | 純技術 | Desktop 啟動到登入畫面時是否立即重建 `Network\Cookies`；登入後是否一定寫回 `lastKnownAccountUuid` | 只有 2026-12-17 一次實機驗證的結果（登入後保存成功） | Cookie 缺少期間不呼叫定位器；完成時以 `ResolveBoundAsync` 成功與身分 `Verified` 為登入完成條件，否則回 `SignInIncomplete` |
| B5 | 純技術 | 取消時 `RestoreTransactionAsync(replaceExternalLiveChanges: true)` 把整份 `config.json` 還原為清除前內容，流程期間 Desktop 寫入的非認證設定一併還原 | 交易以檔案為單位 | 與切換失敗回復的既有行為相同，不另行處理 |
| B6 | 純技術 | 流程期間 MSIX 套件更新使 `PackageFullName` 改變，journal 重建的安裝描述與實際程序不符 | 本線不處理套件更新 | process controller 回 `Unknown` 時入口回 `NotSaved` 或 `DesktopStillRunning`，使用者結束 Desktop 後可重試；完成時 `ResolveBoundAsync` 會更新套件名稱 |
| B7 | 妥協確認 | 2.7「需你確認」的 D5 取值與確認模式兩顆按鈕同樣式 | D5 未確認；按鈕樣式屬元件樣式選擇 | D5 取 `Spacing="3"`（複用骨架）；兩顆按鈕各取已統一慣例與 D1 |
| B8 | 範圍取捨 | 2.9 判定為「維持」的目前帳號重新登入訊息（`ClaudeDesktopIdentityReader.cs:100、209、221`、`ClaudePage.razor:734`、`ClaudeAccountService.cs:601`）是否也改為引導「新增帳號」 | 這些訊息不需要在 Desktop 登出，但使用者照做後已保存的快照仍是舊的，需再經新增帳號流程更新（與 B1 相關） | 依準則維持原文；若 B1 決定保留不清除的保存路徑，這些訊息可改為引導該路徑 |

上表的業務語意缺口與範圍取捨保留未決，交協調者依「升級兩道篩」判斷。設計依需求字面撰寫，未以假設補齊。

## 8. 刻意排除的範圍

- 不呼叫 Claude 的登出 API（需求摘要排除項目）。
- Codex 頁不變動（需求摘要排除項目）。
- 不變更「同一台機器只支援一份 Claude Desktop 安裝」的限制（需求摘要排除項目）。
- 需求 #6 的空白情境四列：本項只改使用者可見字串，不涉及資料讀取、外部呼叫或併發，四種情境皆不適用。
- 2.9 判定為「維持」的訊息：對象是 Desktop 目前帳號且只需在 Desktop 完成登入，不引導登出（見 B8）。
- `ClaudePage.razor:15` 頁面副標：描述頁面用途，不是處置引導。
- Dashboard 的「需要重新登入」「額度需要重新登入」狀態標籤（`DashboardPage.razor:461、473`）：屬狀態名稱，不指定在 Desktop 執行的動作。
- `CHANGELOG.md` 條目：追加式文件，由發版流程建立。
- 定位器容許 Cookie 缺少的修改（見 §3 排除方案）。

## 9. 實作任務清單

全量模式。

#### Phase 1 — 阻塞前置 ⚠️（未完成前不得進入其他 Phase）

- [ ] T001 新增 `ClaudeAddAccountSession` record、`Stage` 列舉、`IsTerminal`、`HasOriginalSnapshot` 與 `CreateInstallation()`（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountSession.cs`）〔需求 #1, #3〕
- [ ] T002 修改 `IClaudeAccountRepository` 新增 `LoadAddAccountSessionAsync`、`SaveAddAccountSessionAsync` 與 XML 文件（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\IClaudeAccountRepository.cs`）〔需求 #1, #3〕
- [ ] T003 [P] 修改 `WindowsClaudeAccountRepository` 實作流程 journal 的 DPAPI 保護讀寫、驗證與覆寫限制（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Windows\Claude\WindowsClaudeAccountRepository.cs`）〔需求 #1, #3〕
- [ ] T004 修改 `IClaudeDesktopProfileStore` 新增 `PrepareClearAuthAsync` 與 XML 文件（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\IClaudeDesktopProfileStore.cs`）〔需求 #1〕
- [ ] T005 [P] 修改 `WindowsClaudeDesktopProfileStore` 實作 `PrepareClearAuthAsync`，並將 `ReplaceAuthFields` 拆為參數版本（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Windows\Claude\WindowsClaudeDesktopProfileStore.cs`）〔需求 #1〕
- [ ] T006 修改 `ClaudeAccountService` 拆出 `CaptureResolvedCoreAsync`、參數化 `ResolveStoppedSourceAsync`、新增 `PublishPageState`、`LoadPageStateCoreAsync` 改為 internal、`PageState.AddAccountSession` 與 `AddAccountInProgress`、`CaptureOutcome.AddAccountInProgress`，`LoadPageStateCoreAsync` 與 `HasSameObservableState` 納入流程 journal（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAccountService.cs`）〔需求 #1, #2, #4〕
- [ ] T007 [P] 修改 `ClaudeTestAccountRepository` 與 `ClaudeTestProfileStore` 實作新成員並記錄操作（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeTestDoubles.cs`）〔需求 無：測試替身同步介面〕
- [ ] T008 [P] 修改 `FakeClaudeAccountRepository` 與 `FakeDesktopProfileStore` 實作新成員（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeComponentRenderTests.cs`）〔需求 無：測試替身同步介面〕
- [ ] T009 [P] 新增流程 journal 讀寫測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAccountRepositoryTests.cs`）〔需求 #1, #3〕
- [ ] T010 [P] 新增 `PrepareClearAuthAsync` 測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\WindowsClaudeDesktopProfileStoreTests.cs`）〔需求 #1〕

**Checkpoint**：§6 Phase 1 正向與負向全部通過，建置 0 錯誤、警告只有 2 個 NU1903。

---

#### Phase 2 — 開始新增與等待登入 [REWRITE]

> blocking edges：Phase 1 → Phase 2，解除條件為 Phase 1 Checkpoint 通過。

- [ ] T011 新增 `ClaudeAddAccountService` 的建構子、`StateChanged`、`StartAsync` 與結果型別，依 2.4 StartAsync 步驟 1-14（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountService.cs`）〔需求 #1, #2〕
- [ ] T012 [P] 修改 `ClaudeAccountService.SaveMetadataAsync` 與 `CaptureCurrentProfileAsync` 在流程 journal 非終態時擋下（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAccountService.cs`）〔需求 #3〕
- [ ] T013 [P] 修改 `ClaudeDesktopSwitchService.BuildPreviewCoreAsync` 新增流程互斥與 `PreviewOutcome.AddAccountInProgress`（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeDesktopSwitchService.cs`）〔需求 #5〕
- [ ] T014 [P] 修改 DI 註冊 `ClaudeAddAccountService`（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Program.cs`）〔需求 #1〕
- [ ] T015 新增 `ClaudeAddAccountDialog` 四種模式、`DialogOptions` 與按鈕，依 2.2（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Claude\ClaudeAddAccountDialog.razor`）〔需求 #1, #2, #3〕
- [ ] T016 修改 `ClaudeAccountService` 第 167、575 行訊息並刪除第 587-589 行 Desktop 執行中的訊息覆寫，依 2.9（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAccountService.cs`）〔需求 #6〕
- [ ] T020 重寫 `ClaudePage` 的保存卡片為新增帳號區塊、空狀態說明、`AddAccountDisabledReason`、`CanStartAddAccount`、`PageAction` 三個流程動作、對話框接線與模式判定、身分橫幅流程訊息覆蓋、`CanEditCatalog` 與 `CanRequestSwitch` 互斥，並刪除 P2 移除清單所列元素（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor`）〔需求 #1, #2, #6〕〔元件沿用 component=MudTextField; contract-source=C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-style-baseline.md#常用模式範例/新增帳號卡（add-account-card）〕
- [ ] T021 [P] 新增 `StartAsync` 測試，含 §6 Phase 2 列出的 8 個測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAddAccountServiceTests.cs`）〔需求 #1, #2〕
- [ ] T022 [P] 新增流程互斥測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAccountServiceTests.cs`）〔需求 #3〕
- [ ] T023 [P] 新增預覽互斥測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeDesktopSwitchServiceTests.cs`）〔需求 #5〕
- [ ] T024 修改 `CreatePageServices` 註冊 `ClaudeAddAccountService`，新增 `ClaudePage_ShowsAddAccountCard`、`ClaudePage_PendingAddAccountSession_ShowsDialog`，並將 `ClaudePage_ShowsReadOnlyIdentityWhileDesktopRunsAndDisablesCapture` 重寫為 `ClaudePage_DesktopRunning_KeepsAddAccountEnabled`（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeComponentRenderTests.cs`）〔需求 #1, #6〕
- [ ] T025 [P] 新增對話框 bUnit 測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Components.Tests\Claude\ClaudeAddAccountDialogTests.cs`）〔需求 #1, #2〕

**Checkpoint**：正向為 §6 Phase 2 列出的服務、轉譯與對話框測試通過；負向為 §6 Phase 2 的六條 `rg` 與「正在保存…」檢查皆無命中，逐項對應 P2 移除清單。

---

#### Phase 3 — 完成並保存

> blocking edges：Phase 2 → Phase 3，解除條件為 Phase 2 Checkpoint 通過。

- [ ] T030 修改 `ClaudeAddAccountService` 新增 `CompleteAsync`，依 2.4 CompleteAsync 步驟 1-7（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountService.cs`）〔需求 #1, #4, #5〕
- [ ] T031 修改 `ClaudePage` 新增 `CompleteAddAccountAsync` 並接上對話框 `OnComplete`（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor`）〔需求 #1〕
- [ ] T032 [P] 新增 `CompleteAsync` 測試，含 §6 Phase 3 列出的 6 個測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAddAccountServiceTests.cs`）〔需求 #1, #4, #5〕

**Checkpoint**：正向為 §6 Phase 3 測試通過；負向為 `ClaudeAddAccountService.cs` 對 history 與切換服務的 `rg` 無命中，且同身分完成後 catalog 只有 1 筆。

---

#### Phase 4 — 取消與中斷復原

> blocking edges：Phase 3 → Phase 4（同檔依序），解除條件為 Phase 3 Checkpoint 通過。

- [ ] T040 修改 `ClaudeAddAccountService` 新增 `CancelAsync`，依 2.4 CancelAsync 步驟 1-8（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeAddAccountService.cs`）〔需求 #3, #5〕
- [ ] T041 修改 `ClaudePage` 新增 `CancelAddAccountAsync`，接上對話框 `OnCancel` 與 `Interrupted` 模式（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor`）〔需求 #3〕
- [ ] T042 [P] 新增 `CancelAsync` 測試，含 §6 Phase 4 列出的 8 個測試（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAddAccountServiceTests.cs`）〔需求 #3, #5〕
- [ ] T043 [P] 新增 `ClaudePage_InterruptedAddAccountSession_ShowsInterruptedDialog`（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeComponentRenderTests.cs`）〔需求 #3〕

**Checkpoint**：正向為 §6 Phase 4 測試通過；負向為取消不呼叫 `PrepareRestoreAsync`，且 `ClaudeAddAccountService.cs` 對 `SwitchAsync|PreviewSwitchAsync` 的 `rg` 無命中。

---

#### Phase 5 — 移除引導登出的文字

> blocking edges：Phase 2 → Phase 5（`ClaudePage.razor` 同檔），解除條件為 Phase 2 Checkpoint 通過；Phase 3、Phase 4 完成後執行可避免同檔衝突。

- [ ] T050 修改 `ClaudeDesktopSwitchService` 第 15、16-17、154、636、641、657、662、668、1231 行訊息為 2.9 新文字（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeDesktopSwitchService.cs`）〔需求 #6〕
- [ ] T051 [P] 修改 `ClaudeQuotaService` 第 185、197、253、291 行訊息為 2.9 新文字（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeQuotaService.cs`）〔需求 #6〕
- [ ] T052 [P] 修改 `ClaudePage.SwitchDisabledReason` 第 869 行訊息為 2.9 新文字（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor`）〔需求 #6〕
- [ ] T053 [P] 修改 `ClaudeRemoveAccountDialog` 第 9 行說明為 2.9 新文字（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Claude\ClaudeRemoveAccountDialog.razor`）〔需求 #6〕
- [ ] T054 修改第 170、990、1010、1071 行字串斷言（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeDesktopSwitchServiceTests.cs`）〔需求 #6〕
- [ ] T055 [P] 新增 `RefreshAsync_RejectedToken_GuidesAddAccount`（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeQuotaServiceTests.cs`）〔需求 #6〕
- [ ] T056 [P] 修改移除對話框說明的斷言（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Components.Tests\Claude\ClaudeRemoveAccountDialogTests.cs`）〔需求 #6〕

**Checkpoint**：正向為 §6 Phase 5 的字串斷言測試通過；負向為 §6 Phase 5 五條 `rg` 皆無命中。

---

#### Phase 6 — 使用者文件

> blocking edges：Phase 3、Phase 4 → Phase 6，解除條件為兩者 Checkpoint 通過。

- [ ] T060 修改 README「功能」章節第 20、21 行：以讀者視角寫明以「新增帳號」加入或重新登入帳號、工具會關閉 Desktop 清除登入資料再重新啟動、不需在 Desktop 登出、新增帳號不變更 Session 索引；依 `workflow-orchestration` skill `references/doc-sync.md`「草稿原則」，寫入深度 `操作`（`C:\Workspace\Demo\AiAccountManager\README.md`）〔需求 #1, #5, #6〕

**Checkpoint**：正向為 README「功能」章節含新增帳號敘述；負向為「保存前要求 Desktop 已正常結束」無命中，「登出」只命中 Windows 解除安裝說明。
