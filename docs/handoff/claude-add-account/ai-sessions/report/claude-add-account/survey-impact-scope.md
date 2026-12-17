# Claude 新增帳號：影響範圍盤點

盤點基準：工作樹分支 `fix/claude-switch-stale-token`（HEAD `562a193`），需求摘要為 `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\handoff\claude-add-account\requirement-summary.md`。本報告只陳述現況事實，不含設計方案。行號以讀取當下的檔案為準。

## 影響範圍檔案清單

根目錄縮寫：`APP` = `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude`，`WIN` = `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Windows\Claude`，`UI` = `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop`，`TST` = `C:\Workspace\Demo\AiAccountManager\tests`。

### 必然涉及（需求 1 至 6 直接觸及）

| 檔案 | 涉及的符號 |
| --- | --- |
| `APP\ClaudeAccountService.cs` | `CaptureCurrentProfileAsync`（97-435）、`PageState`、`CaptureOutcome`、`CaptureResult`、`pendingObservation`、`ResolveStoppedSourceAsync` |
| `APP\IClaudeDesktopProcessController.cs`、`WIN\WindowsClaudeDesktopProcessController.cs` | `CloseGracefullyAsync`、`LaunchAsync`、`GetStatusAsync`（新流程重用，介面本身目前足夠） |
| `APP\IClaudeDesktopProfileStore.cs`、`WIN\WindowsClaudeDesktopProfileStore.cs` | 無清除 live 登入資料的方法；`PrepareRestoreAsync`、`ApplyRestoreAsync`、`ReplaceAuthFields`、`ValidateSnapshot`、`CreateTransaction`、`LocateCookieFiles` |
| `APP\ClaudeDesktopSwitchService.cs` | `ReauthenticationRequiredMessage`（16-17，需求 6 預覽訊息）、1230-1231（需求 6 還原後訊息）、`BuildPreviewCoreAsync`（526-734，需求 3 的擋下點）、`SwitchAsync`、`RollBackAfterFailureAsync` |
| `APP\ClaudeDesktopIdentityReader.cs` | `EvaluateAsync` 的未登入判定（83-103）與 100、221 行訊息 |
| `UI\Components\Pages\ClaudePage.razor` | 保存卡片（186-208）、空狀態（130-136）、`PageAction`（1046）、`CanCaptureCurrentProfile`（889）、`CaptureDisabledReason`（894）、`RunPageActionAsync`（573）、多處引導登入的字串 |
| `UI\Components\Claude\ClaudeSwitchConfirmationDialog.razor`、`ClaudeRemoveAccountDialog.razor` | 新增流程的對話框寫法參照；Remove 對話框 9 行含「需重新登入並保存」 |
| `TST\AiAccountManager.Tests\Claude\ClaudeTestDoubles.cs` | `ClaudeTestProfileStore`、`ClaudeTestProcessController`、`ClaudeTestInstallationLocator`、`ClaudeTestAccountRepository` |
| `TST\AiAccountManager.Tests\Claude\ClaudeAccountServiceTests.cs`、`ClaudeDesktopSwitchServiceTests.cs`、`ClaudeComponentRenderTests.cs`、`WindowsClaudeDesktopProfileStoreTests.cs` | 見第 8 節 |

### 可能涉及（視設計而定）

| 檔案 | 涉及的符號 |
| --- | --- |
| `APP\ClaudeOperationGate.cs`、`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Operations\ExclusiveOperationCoordinator.cs` | 租約只在單次呼叫期間持有（第 4 節） |
| `APP\ClaudeSwitchTransaction.cs`、`APP\IClaudeAccountRepository.cs`、`WIN\WindowsClaudeAccountRepository.cs` | 單一 journal、`Stage` 為切換專用（第 4 節） |
| `WIN\WindowsClaudeHistoryCleanupFileSystem.cs` | `DurableFileTransaction`（`FileChange.Content == null` 代表刪除，第 3 節） |
| `WIN\WindowsClaudeDesktopInstallationLocator.cs` | Cookies 檔缺少時掃描判為不完整（第 3 節的關鍵發現） |
| `APP\ClaudeQuotaService.cs` | 185、197、253、291 行引導「重新登入並重新保存帳號」的訊息 |
| `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Program.cs` | DI 註冊（78-97 行），新服務需在此註冊 |
| `C:\Workspace\Demo\AiAccountManager\README.md`、`C:\Workspace\Demo\AiAccountManager\CHANGELOG.md` | 第 9 節 |

## 1. 「保存目前帳號」的完整流程

### 呼叫鏈

1. 按鈕：`ClaudePage.razor:197-203`，`Disabled="@(!CanCaptureCurrentProfile)"`，`OnClick="CaptureCurrentProfileAsync"`，按鈕文字 202 行 `"保存目前 Desktop 帳號"`。別名輸入框在 191-195 行，值存於頁面欄位 `newAlias`（255）。
2. 頁面處理常式：`ClaudePage.razor:463-482`。以 `RunPageActionAsync(PageAction.Capture, ...)` 呼叫 `Accounts.CaptureCurrentProfileAsync(newAlias, pageLifetimeToken)`；`result.Outcome == CaptureOutcome.Saved` 為成功；成功後清空 `newAlias`，再 `ReloadPageStateAsync()`。
3. 服務：`ClaudeAccountService.CaptureCurrentProfileAsync`（`APP\ClaudeAccountService.cs:97-435`），整段在 `operationGate.EnterAsync` 租約內（101-102）。
4. Repository：`accountRepository.SaveProfileAsync(profile, desktopSnapshot, catalog.Sha256, ...)`（394-395）。實作 `WIN\WindowsClaudeAccountRepository.cs:95-166`。
5. Profile store：`profileStore.CaptureStableSnapshotAsync(installation, ...)`（227-228），回傳持有檔案 handles 的 `StableSnapshotLease`。實作 `WIN\WindowsClaudeDesktopProfileStore.cs:97-206`，鎖定 `config.json`、`Local State`、Cookies 資料庫與存在的 sidecar（`Cookies-journal`、`-wal`、`-shm`），讀出 bytes 後解析 `oauth:tokenCache`、`oauth:tokenCacheV2`、`lastKnownAccountUuid`。

### 保存前如何要求 Desktop 已結束

服務本身不關閉 Desktop，只檢查並拒絕。`ClaudeAccountService` 沒有任何 `CloseGracefullyAsync` 呼叫（全專案只有 `ClaudeDesktopSwitchService` 呼叫，見第 2 節）。檢查共四道：

| 位置 | 條件 | 結果 |
| --- | --- | --- |
| `ClaudeAccountService.cs:118-137` | 觀察到執行中安裝且程序狀態不是 `NotRunning` | `CaptureOutcome.DesktopRunning` 或 `ProcessStatusUnknown`，訊息「已辨識 Claude Desktop，請先正常結束後再保存帳號。」 |
| 158-174 | 重新定位後讀取前仍非 `NotRunning` | 訊息「請先正常結束 Claude Desktop，再保存目前帳號。」 |
| 187-203 | 身分讀取後程序狀態非 `NotRunning` | 訊息「Claude Desktop 在保存期間重新啟動，未保存帳號。請正常結束後重試。」 |
| 367-383 | 寫入 repository 前程序狀態非 `NotRunning` | 訊息「Claude Desktop 在保存前重新啟動，未保存帳號。請正常結束後重試。」 |

頁面層同樣擋下：`ClaudePage.razor:889-892`

```
private bool CanCaptureCurrentProfile => hasLoadedPage && !isBusy
    && !IsRecoveryRequired
    && pageState?.ProcessStatus == IClaudeDesktopProcessController.ProcessStatus.NotRunning
    && pageState?.CurrentIdentity.Status is ClaudeAccountService.IdentityStatus.Unknown or ClaudeAccountService.IdentityStatus.Verified;
```

測試 `ClaudePage_ShowsReadOnlyIdentityWhileDesktopRunsAndDisablesCapture`（`ClaudeComponentRenderTests.cs:518-536`）斷言 Desktop 執行中時顯示「請先正常結束 Claude Desktop，再保存目前帳號。」。

### 保存所需的安裝來源（影響「完成並保存」前要先做什麼）

Desktop 已停止後，服務以 `ResolveStoppedSourceAsync`（609-653）取得安裝：優先用 `pendingObservation`（執行中觀察，`ResolveObservationAfterStopAsync`）；沒有時，逐一載入已保存 profile 的 snapshot，用 `ResolveBoundAsync(snapshot.RootBinding)` 解析。兩者皆無則回 `LocateStatus.Unknown` 與 `observation-required`，保存訊息為「請先開啟 Claude Desktop 供辨識，再正常結束後保存帳號。」（152 行）。`pendingObservation` 只在 `GetPageStateAsync`/`CaptureCurrentProfileAsync` 觀察到執行中 Desktop 時設定（123、540），成功保存後清空（419）。

### 更新既有或新增 profile 的判定

位置 `ClaudeAccountService.cs:272-365`：

- 以 repository 的每筆 `ProvenanceSchemaVersion == 1 && BindingId != null` profile 載入其 snapshot（274-282），逐筆驗證綁定後比對：來源相同（`SameSource`，306）且 `SameIdentity(candidate, identityResult.AccountUuid, identityResult.OrganizationUuid)`（328，大小寫不分的 account UUID 與 organization UUID 同時相等）者為 `existingProfile`（341）。
- `existingProfile` 不為 null：沿用 `ProfileId`、`CreatedAtUtc`，`ProfileRevision + 1`（349-360），別名為 `NormalizeAlias(alias) ?? existingProfile.Alias`（351）。為 null：`Guid.NewGuid()`、`ProfileRevision = 1`。
- 有兩筆以上同身分：回 `BindingMismatch`「已有多個已保存帳號與目前帳號重複，未保存，請先移除重複的帳號。」（332-339）。
- 同一來源但 Local State key 摘要不同：回 `BindingMismatch`「此 Claude Desktop 與先前保存的來源不同，未保存帳號。」（292-304）。
- Repository 端強制：既有 profile 的 revision 必須為原值加 1，且既有 `ProvenanceSchemaVersion == 1` 與 `BindingId` 相同（`WindowsClaudeAccountRepository.cs:118-130`）；catalog SHA-256 不符回 `Conflict`（114-117）。

結論：需求 #4「已保存帳號就更新」已是現有行為。新增帳號與重新保存使用同一個保存入口，不會建立重複項目。`profile.Status` 於保存時固定寫入 `Verified`（362），因此重新保存可使「已失效」帳號恢復為 `Verified`。

### 補充事實：`profile.Status` 不會被降級

全 `src` 搜尋 `VerificationStatus.ReauthenticationRequired` 只出現在 `ClaudePage.razor:746、754、868` 的顯示與判斷，沒有任何程式碼把 profile 的 `Status` 寫成 `ReauthenticationRequired`。帳號「已失效」目前只由切換預覽的即時驗證（`VerifySavedProfileAsync`，736-777）與額度查詢狀態呈現，不持久化於 profile。

## 2. Desktop 的關閉與啟動

### 介面（`APP\IClaudeDesktopProcessController.cs`）

```
Task<ProcessStatus> GetStatusAsync(Installation installation, CancellationToken ct);
Task<bool> CloseGracefullyAsync(Installation installation, TimeSpan timeout, CancellationToken ct);
Task LaunchAsync(Installation installation, CancellationToken ct);
enum ProcessStatus { Running, NotRunning, Unknown }
```

### Windows 實作（`WIN\WindowsClaudeDesktopProcessController.cs`）

- `GetStatusAsync`（60-109）：啟動逾時後仍在進行時一律回 `Unknown`（67-69）；安裝描述無效、缺來源證據（`HasSourceEvidence`，281-291，要求 `installation.Observation ?? installation.Binding.Source` 存在且各欄位相符）、列舉不完整、程序身分不符皆回 `Unknown`；其餘依是否有未結束程序回 `Running` 或 `NotRunning`。不依賴 Cookies 檔案。
- `CloseGracefullyAsync`（112-192）：`timeout` 須在 0 至 10 分鐘（118-120）；對每個程序重核 handle 的身分後 `RequestGracefulClose`，每 100 ms 輪詢（`PollIntervalMilliseconds`，17 行）；程序全數離開回 `stopwatch.Elapsed < timeout`；逾時、列舉不完整、身分不符回 `false`；有停滯中的 MSIX 啟動時回 `false`（123-125）。不使用強制終止。
- `LaunchAsync`（195-223）：Direct 安裝以 `Process.Start`；MSIX 以 STA 執行緒呼叫 `ApplicationActivationManager`，等待上限 `LaunchTimeoutMilliseconds = 60_000`（18 行）；逾時拋 `TimeoutException`，並標記該次啟動為放棄中，之後 `GetStatusAsync` 回 `Unknown`、`CloseGracefullyAsync` 回 `false`、`LaunchAsync` 拋 `InvalidOperationException`，直到該次啟動結束（`PendingLaunchTracker`）。

### 切換流程中的使用方式（`APP\ClaudeDesktopSwitchService.cs`）

- 逾時常數 `CloseTimeout = 20 秒`（19 行）。
- 開始前讀狀態（157-169）：`Unknown` 回 `SwitchOutcome.Blocked`「目前無法確認 Claude Desktop 程序狀態，未開始切換。」；`NotRunning` 與 `Running` 都放行（Desktop 未執行時仍可切換，直接進入套用）。
- 寫入 journal `Prepared` 後呼叫 `CloseGracefullyAsync`（193-195）；回 `false` 時寫 `RolledBack`，回 `FailedRolledBack`「Claude Desktop 未能正常關閉，沒有修改設定或 Session。」（196-204），此時尚未寫任何 live 檔。
- 關閉後 `RequireDesktopStoppedAsync`（206-210，定義 883-920）：MSIX 先 `ResolveBoundAsync` 重驗來源，再確認狀態為 `NotRunning`，否則丟 `SwitchOperationException`。之後在每個 live 寫入前（history prepare、history apply、auth apply，271-341）都重複此檢查。
- 啟動（355）：`LaunchAsync` 後立即 `identityReader.ReadAsync` 驗證目標身分（363-364），中間沒有輪詢等待；`LaunchAsync` 拋例外則進入 `RollBackAfterFailureAsync`（413-418）。
- 回復路徑（1090-1101、1192）：狀態為 `Running` 時先 `CloseGracefullyAsync`（20 秒），失敗丟 `rollback_close_timeout`；回復成功後同樣 `LaunchAsync` 再驗證身分。
- 復原入口（`RecoverPendingSwitchAsync`，427-497）：觀察到同安裝執行中時先關閉（467），失敗記為 `rollback_close_timeout` 的 `RecoveryRequired`。

## 3. live 設定的讀寫

### 現況：讀

`IClaudeDesktopProfileStore.ReadCurrentAsync`（`WIN` 同名類別 58-94）只讀 `config.json`（上限 4 MiB），以 `ReadAuthFields`（474-506）取出三個欄位：

- `oauth:tokenCache`（常數 21 行）、`oauth:tokenCacheV2`（22 行）以 `GetRawJson` 取原文，單欄位上限 2 MiB（26 行）；`ValidateTokenCacheJson`（989-1008）接受 Object、Array、Null、String。
- `lastKnownAccountUuid`（23 行）以 `GetOptionalUuid`（517-536）取得，須為非空 GUID 的 `D` 格式，null 值視為沒有。
- 欄位不存在時各為 `null`，不會丟例外；`config.json` 有重複屬性名稱時丟 `InvalidDataException`（487-489）。
- 有加密 token cache 時才讀 `Local State` 以 DPAPI 解開 key（`RequiresLocalStateKey`，250-256）。

`CaptureStableSnapshotAsync`（97-206）的步驟：`ValidateInstallation`（454-472）、`EnsureNoReparsePoints(root, configPath/localStatePath)`（106-107）、`LocateCookieFiles(root, requireDatabase: true)`、`DiscoverSnapshotFileSet`、全部檔案 preflight metadata、逐檔 `OpenLockedFile`、`EnsureStableFileSet`（穩定性檢查）、讀取、再次 `EnsureStableFileSet`，最後建立含 `RootBinding` 的 `DesktopSnapshot`。**Cookies 資料庫缺少時直接丟 `FileNotFoundException("Claude Desktop Cookie database is missing.")`（555-557）。**

### 現況：寫（唯一路徑是以 snapshot 還原）

- `PrepareRestoreAsync`（317-349）：`ValidateInstallation` → `ValidateSnapshot`（1010-1034，要求 `Cookies` 非 null 且長度大於 0、`CookieSidecarSnapshotVersion == 1`、各項綁定欄位格式正確）→ `VerifySnapshotBinding`（429-452，目前 Windows SID、`installation.Binding` 與 `snapshot.RootBinding` 序列化後逐字相等、`InstallationId`、`DataRootFingerprint`、Local State key 摘要）→ `EnsureDesktopNotRunningAsync`（874-890）→ 重新讀取 Local State key 摘要需等於 snapshot 的摘要（327-330）→ `ReplaceAuthFields`（706-754）產生新 `config.json` → `CreateTransaction(...).Prepare([...])` 寫入備份與套用內容，共五個 `FileChange`：`config.json`、Cookies 資料庫、`Cookies-journal`、`Cookies-wal`、`Cookies-shm`（338-344）。
- `ReplaceAuthFields`（706-754）：把原 `config.json` 的非認證屬性原樣複製，**略過三個認證屬性**（`IsAuthProperty`，1061-1065），再依 snapshot 寫入 `tokenCache`、`tokenCacheV2`（為 null 時不寫入，`WriteOptionalJsonProperty` 854-861）與 `lastKnownAccountUuid`（為 null 時不寫入，739-741）。也就是說，snapshot 欄位為 null 時，這個函式的輸出就是「沒有這三個鍵」的 config。
- `ApplyRestoreAsync`（352-355）：`CreateTransaction(...).ApplyAsync`。`RestoreTransactionAsync`（358-361）與 `RestoreTransactionCookiesAsync`（364-373，保留 live config 只還原 Cookies）用於回復；`CommitTransactionAsync`（376-384）清理交易目錄。
- `RestoreAsync`（284-292、294-314）：`Prepare` + `Apply` + 失敗時 `RestoreTransaction` + `Commit` 的單一呼叫版本。**全 `src` 沒有任何生產程式碼呼叫它**（`grep "\.RestoreAsync("` 只在 store 自身與 history store 內部出現），只有測試使用。
- sidecar 為 null 時刪除 live 檔：`FileChange(path, null)` 代表刪除（`WindowsClaudeHistoryCleanupFileSystem.cs:117` 的 `change.Content is null ? null : ...`；`Prepare` 僅在 `change.Content is byte[]` 時寫 apply payload）。測試 `RestoreAsync_VersionOneAbsentSidecarsRemovesLiveJournalWalAndShm`（`WindowsClaudeDesktopProfileStoreTests.cs:892`）驗證 sidecar 被刪除。**但 Cookies 資料庫本身一律以 `targetSnapshot.Cookies`（必須非空）寫入，沒有刪除資料庫的路徑。**

### 是否已有可移除或清空三個設定鍵與 Cookies 的方法

沒有專用方法。介面 `IClaudeDesktopProfileStore` 的成員只有：`ReadCurrentAsync`、`CaptureStableSnapshotAsync`、`GetTokenCandidates`、`RestoreAsync`、`PrepareRestoreAsync`、`ApplyRestoreAsync`、`RestoreTransactionAsync`、`RestoreTransactionCookiesAsync`、`CommitTransactionAsync`。可重用的底層能力：

- `ReplaceAuthFields` 對 null 欄位已會移除三個鍵（但它是 `private static`，且僅由 `PrepareRestoreAsync` 以完整 snapshot 呼叫）。
- `DurableFileTransaction`（`WindowsClaudeHistoryCleanupFileSystem.cs:36`）支援刪除型 `FileChange`、備份、`ApplyAsync`、`RestoreAsync`、`Cleanup`，且每次 live 變動前呼叫 guard（`token => EnsureDesktopNotRunningAsync(installation, token)`，store 397 行）。
- 因 `ValidateSnapshot` 不允許空 Cookies，無法用「空 snapshot」走現有 `PrepareRestoreAsync` 完成清除。

### 安全檢查清單（現有）

| 檢查 | 位置 |
| --- | --- |
| 資料根無 reparse point，且路徑指紋等於 `installation.DataRootFingerprint` | `ValidateInstallation`，store 454-472；`WindowsClaudeDesktopProcessController.ValidateInstallation` 225-268 |
| 檔案路徑含於資料根（`ResolveContainedPath`）、逐檔 `EnsureNoReparsePoints` | store 65、104-107、539-542、584-587、633、652；`ClaudeWindowsPathSafety.cs` |
| 兩種 Cookies 路徑（`Cookies`、`Network/Cookies`）同時存在即拒絕 | `LocateCookieFiles`，store 546-548；locator `CapturePaths` 也檢查（`WindowsClaudeDesktopInstallationLocator.cs:889-895`） |
| Cookies 目錄內以 `Cookies-` 開頭但不在 `{Cookies, -journal, -wal, -shm}` 的檔案即拒絕；sidecar 為目錄即拒絕 | `ValidateCookieSidecarDirectory`，store 637-661；`AddExistingSidecar` 624-635 |
| 資料綁定：SID、`RootBinding` 逐字相等、安裝識別、資料根指紋、Local State key 摘要 | `VerifySnapshotBinding`，store 429-452 |
| 程序未執行：Prepare 前檢查一次，且每次 live 檔案搬移前由 transaction guard 再檢查 | `EnsureDesktopNotRunningAsync`，store 326、397、874-890 |
| 交易根綁定：交易建構時比對資料根路徑、磁碟區序號與 root file id 等於 `binding.Source` | `DurableFileTransaction` 建構子，`WindowsClaudeHistoryCleanupFileSystem.cs:62-70`；`CreateTransaction` 要求 `installation.Binding` 非 null（store 391-392） |
| 交易目錄固定為 `<資料根>\.ai-account-manager-auth-transactions\<transactionId N 格式>` | store 393-396 |
| 交易 `Prepare` 在交易目錄已存在時直接載入驗證並返回，不重新寫入 | `WindowsClaudeHistoryCleanupFileSystem.cs:~91-95` |
| 備份、套用、回復、外部改寫偵測（`replaceExternalLiveChanges`） | 同檔 `DurableFileTransaction`；測試 `WindowsClaudeDesktopProfileStoreTests.cs:18-620` |
| 檔案大小上限：config 4 MiB、Local State 8 MiB、Cookies 128 MiB | store 24-27 |

### 關鍵發現：Cookies 檔缺少時，安裝定位會失敗

`WindowsClaudeDesktopInstallationLocator` 掃描資料根時（559-578）要求 `config.json`、`Local State` 與 `Cookies` 或 `Network\Cookies` 其中之一存在；缺少任一者設 `complete = false`：

```
bool[] present = relativeFiles.Select(name => CandidateExists(path, name, false)).ToArray();
...
if (!present[0] || !present[1] || (!present[2] && !present[3])) {
    complete = false;
    continue;
}
```

`complete == false` 時：`ObserveRunningAsync` 回 `Unknown` 與 `data-layout-unknown`（94-96）、`ResolveSourceAsync` 回 `Failure("data-layout-unknown")`（270-271），後者是 `ResolveBoundAsync` 與 `ResolveObservationAfterStopAsync` 的共同入口（215-239）。所以「Desktop 已停止且 `Network\Cookies*` 已被清除」的期間，任何 locator 呼叫都會失敗。`RequireDesktopStoppedAsync` 對 MSIX 安裝會呼叫 `ResolveBoundAsync`（`ClaudeDesktopSwitchService.cs:895-896`），同樣受影響。process controller 的 `GetStatusAsync`、`CloseGracefullyAsync`、`LaunchAsync` 只驗證安裝描述與來源證據，不掃描 Cookies，不受影響。Desktop 重新啟動後是否重建 `Network\Cookies`，repo 內沒有證據，需以需求摘要所述 2026-12-17 實機驗證為準。

## 4. 作業閘門與交易

### `ClaudeOperationGate`（`APP\ClaudeOperationGate.cs`）

- 單一 `SemaphoreSlim(1,1)`（9 行）加 `ExclusiveOperationCoordinator.EnterProfileOrQuotaOperationAsync`（32-33）。租約的 `CancellationToken` 連結呼叫端與應用程式停止（34-37）。
- 呼叫者與持有範圍：`GetPageStateAsync`（`ClaudeAccountService.cs:83`）、`CaptureCurrentProfileAsync`（101）、`SaveMetadataAsync`（800，別名、排序、移除共用）、`PreviewSwitchAsync`（`ClaudeDesktopSwitchService.cs:76`）、`SwitchAsync`（101）、`RecoverPendingSwitchAsync`（428）、`ClaudeQuotaService.RefreshAsync`（`ClaudeQuotaService.cs:138`）。每個租約都在單一方法呼叫內取得並釋放，沒有跨呼叫持有的用法。
- `ExclusiveOperationCoordinator`（`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Operations\ExclusiveOperationCoordinator.cs`）：
  - `EnterUpdateApplyAsync`（`UpdateService.cs:183` 呼叫）會保留更新權並等待 `activeOperations` 歸零；更新權被保留時新的 profile/quota 作業在 `EnterProfileOrQuotaOperationAsync` 的迴圈中等待（143-170）。因此跨使用者登入時間持有租約，會使「套用更新」被阻塞到該作業結束。
  - `StopAccepting()`（主視窗關閉流程 `MainWindow.xaml.cs:463`）會取消所有進行中租約的 token；`WaitForActiveOperationsAsync` 於 473 行等待至多 30 秒。
  - `HasActiveOperations` 被 `WebViewRebuildScheduler` 用來延後 WebView 重建（`MainWindow.xaml.cs:63`）。
- 測試 `ClaudePage_RendersBeforeLoad_WhenGateIsOccupied`（`ClaudeComponentRenderTests.cs:223-251`）固定了行為：閘門被占用時頁面先以快取狀態轉譯，閘門釋放後才載入完成。

### 切換 journal 與待復原交易

- Repository 只保存「唯一可能未終止」的一筆 journal（`IClaudeAccountRepository.LoadSwitchTransactionAsync` 註解）。`ClaudeSwitchTransaction`（`APP\ClaudeSwitchTransaction.cs`）必填 `SourceProfileId`、`TargetProfileId`、兩個 revision、`InstallationId`、`RootBinding`；`Stage` 列舉全部為切換步驟（`Prepared` 至 `RolledBack`，57-108）。
- 待復原判定 `IsRecoveryRequired`（`ClaudeAccountService.cs:516-521`）：階段不是 `Committed`、`CommittedCleanupPending`、`RolledBack` 即為待復原。
- 對新流程的互相影響：

| 機制 | 位置 | 影響 |
| --- | --- | --- |
| 待復原交易擋下保存 | `ClaudeAccountService.cs:109-115` | `CaptureOutcome.RecoveryRequired`「有尚未完成的 Claude Desktop 帳號切換，完成復原前無法保存帳號。」 |
| 待復原交易擋下預覽 | `ClaudeDesktopSwitchService.cs:563-571` | `PreviewOutcome.RecoveryRequired` |
| 已提交只待清理（`CommittedCleanupPending`）時預覽先重試清理 | 545-561 | 清理失敗回 `PreviewOutcome.CleanupPending`，擋下切換 |
| 清單變更（別名、排序、移除）在任何非 `Committed`/`RolledBack` 階段都擋下 | `ClaudeAccountService.cs:806-810` | 含 `CommittedCleanupPending` |
| 頁面 `RecoveryRequired` 屬性 | `ClaudeAccountService.cs:921-923` | `PendingTransaction` 非 null 且不是 `CommittedCleanupPending`，或身分狀態為 `RecoveryRequired` |
| 頁面停用保存 | `ClaudePage.razor:889-892` | `!IsRecoveryRequired` |
| 頁面載入時自動清理 | `ClaudePage.razor:420-433` | `pageState.CleanupPending` 時呼叫 `RecoverPendingSwitchAsync` |

- 若新流程在「關閉 Desktop、清除、啟動」之間失敗，現有 journal 與 `Stage` 都不描述這種狀態；`RollBackAfterFailureAsync`（1040-1236）要求交易具備 `SourceProfileId`/`TargetProfileId` 與兩者在 catalog 內（1054-1065），不適用於「沒有目標 profile」的流程。
- 認證檔交易（`DurableFileTransaction`）以 journal 的 `TransactionId` 命名交易目錄（store 396）。新流程若要使用該交易機制，需自行提供交易識別碼與交易提交/清理時點。

### 其他狀態

- `ClaudeAccountService` 為 DI singleton（`Program.cs:78-97`），`currentPageState` 與 `pendingObservation` 為實例欄位（20-21）。`ClaudePage` 的狀態（`newAlias`、`isBusy`、`activeAction`、`switchPreview` 等）為元件實例欄位，頁面導覽離開時元件被釋放（`DisposeAsync`，395-403），這些狀態會消失。
- `WindowsClaudeDesktopInstallationLocator.observations` 以 `BindingId` 保存執行中觀察，`ResolveObservationAfterStopAsync` 要求傳入的物件為 `ReferenceEquals` 同一份（`WindowsClaudeDesktopInstallationLocator.cs:215-226`），因此觀察不能跨程序，也不能被複製後使用。

## 5. 切回原帳號的既有機制（需求 #3）與未登入狀態下被擋下的位置

### 前置條件（`ClaudeDesktopSwitchService.BuildPreviewCoreAsync`，526-734）

依序為：載入 catalog（527-534）→ 載入 journal（536-543）→ `CommittedCleanupPending` 先清理（545-561）→ 待復原擋下（563-571）→ 以目標 profile 的 snapshot 定位安裝（573-596）→ 目標 profile 存在（598-604）→ **讀取目前 Desktop live 身分**（606-615）→ **來源 profile 判定**（617-626）→ 來源 snapshot 與安裝綁定（628-642）→ 來源不等於目標（644-647）→ 目標 snapshot 存在與綁定（649-669）→ 目標已保存 token 對 profile API 驗證（`VerifySavedProfileAsync`，671-686）→ 程序狀態不為 `Unknown`（688-701）→ history 預覽（703-718）。

`SwitchAsync`（90-420）：`confirmedPreview.CanProceed` 且來源與目標非 null（95-99）→ 重新建立預覽並比對 profile 識別、revision、Session 數量（104-122）→ 載入目標 snapshot 與綁定（148-155）→ 程序狀態非 `Unknown`（157-169）→ 寫 journal → 關閉 → 以來源身分核對（`MatchesProfile(sourceIdentity, sourceProfile)`，235，不符丟 `source_identity_changed`）→ `CaptureAndSaveSourceAsync` 把 live 檔重新保存為來源 profile 的新 revision（239-246、991-1038）→ 備份與套用目標 → 啟動並驗證目標身分。

### Desktop 處於未登入狀態時被擋下的位置

live 沒有 `lastKnownAccountUuid` 也沒有 token 時：

1. `ClaudeDesktopSwitchService.cs:608-609`：`identityReader.ReadAsync(installation, catalog.Profiles, ct)` → `ReadCurrentAsync` 回 `LastKnownAccountUuid == null`、`TokenCandidates` 為空。
2. `ClaudeDesktopIdentityReader.cs:83-92`：`string.IsNullOrWhiteSpace(lastKnownAccountUuid)` 成立，回 `IdentityStatus.Mismatch`，訊息「Claude Desktop 設定沒有可核對的帳號 UUID。」，`FailureDetail = no_account_uuid`。
3. `ClaudeDesktopSwitchService.cs:617-626`：`currentIdentity.Status != Verified || sourceProfile is null` 成立，`Mismatch` 對應 `PreviewOutcome.IdentityMismatch`，回 `SwitchPreview.Failed(..., currentIdentity.Message)`，`CanProceed = false`。此時尚未載入目標驗證，也未讀程序狀態。
4. 因 `CanProceed == false`，`SwitchAsync` 在 95-99 行回 `SwitchOutcome.Rejected`「切換預覽尚未通過驗證，請重新載入帳號與確認內容。」；即使預覽有被快取，105-113 行重建預覽仍為 `CanProceed == false`，回 `Rejected` 與該預覽訊息。

只有 `lastKnownAccountUuid` 而沒有 token 的中間狀態：`ClaudeDesktopIdentityReader.cs:94-103` 回 `ReauthenticationRequired`「請在 Claude Desktop 重新登入。」，預覽為 `PreviewOutcome.ReauthenticationRequired`（619-623），同樣在 617-626 行被擋下。

其他相關阻擋（來源非「已保存且已驗證的目前身分」時）：

- Desktop 已登入但帳號沒有對應已保存 profile：`Status == Verified` 但 `MatchedProfile == null`，同樣在 617-626 行被擋下，訊息為 `currentIdentity.Message ?? "目前 Claude Desktop 身分尚未驗證。"`，`PreviewOutcome.IdentityUnavailable`（`_` 分支，622 行）。
- Desktop 已登入的就是原帳號：`sourceProfile.ProfileId == targetProfile.ProfileId` 回 `PreviewOutcome.SameProfile`「目前 Claude Desktop 已使用此帳號。」（644-647）。
- Desktop 已登入某個「已保存的其他帳號」：預覽可通過，且 `CaptureAndSaveSourceAsync` 會以 live 檔更新該帳號的快照（需求 #4 的重新登入路徑與此相同）。

頁面層也在預覽之前擋下：`ClaudePage.CanRequestSwitch`（848-856）要求 `identity is { Status: Verified, MatchedProfile: not null }`，未登入時切換按鈕即為停用，`SwitchDisabledReason`（858-887）回「目前 Claude Desktop 身分尚未驗證，無法安全切換。」（879 行）。

結論：既有 `PreviewSwitchAsync`/`SwitchAsync` 以「目前 live 身分已驗證且對應到一筆已保存 profile」作為來源前提，並且寫入來源 snapshot 與 history 同步都以該來源 profile 為依據。未登入或登入未保存帳號時，沒有任何既有路徑可以切回原帳號。

## 6. Code Session 索引（需求 #5）

- `ClaudeSessionHistorySyncService`（`APP\ClaudeSessionHistorySyncService.cs`）的全部公開方法：`PreviewReplacementAsync`（27）、`PrepareReplacementAsync`（78）、`ApplyReplacementAsync`（110）、`RestoreTargetAsync`（136）、`CommitAsync`（162）。
- 全 `src` 的呼叫端只有 `ClaudeDesktopSwitchService`：預覽 706、準備 276、套用 310、回復 1134、清理 853/1119/1208（`historyService.*`）；DI 註冊在 `Program.cs:96`，由 `ClaudeDesktopSwitchService` 建構子注入（49 行）。
- `ClaudeAccountService`（保存流程）沒有引用 `ClaudeSessionHistorySyncService`，建構子（34-43）也沒有注入它或 `IClaudeSessionHistoryStore`。保存帳號不會碰到 Code Session 索引。
- 與需求 #5 相關的事實：在切回原帳號時（走既有 `SwitchAsync`），`historyService` 非 null 時會以來源清單完整覆蓋目標帳號的 Session 清單（`ClaudeDesktopSwitchService.cs:258-321`、確認對話框 `ClaudeSwitchConfirmationDialog.razor:28-37`）。需求 #5 要求新增流程不覆蓋任何帳號的索引，與「用既有 `SwitchAsync` 切回原帳號」互相衝突：既有 `SwitchAsync` 在 `historyService is not null` 的生產設定下一定做覆蓋，沒有略過的參數。
- `WindowsClaudeDesktopInstallationLocator.RootCandidate.CapturePaths` 會把 `claude-code-sessions` 目錄整棵列入資料根觀察（`WindowsClaudeDesktopInstallationLocator.cs:920-946`），因此該目錄在 Desktop 停止後的變動會使 `VerifyUnchanged` 失敗（與需求 #5 無直接衝突，但表示任何索引寫入都在綁定驗證範圍內）。

## 7. UI

### `ClaudePage.razor`（`UI\Components\Pages\ClaudePage.razor`）

- 注入（5-9）：`ClaudeAccountService Accounts`、`ClaudeDesktopSwitchService Switches`、`ClaudeQuotaService Quotas`、`SettingsService`、`IJSRuntime`。
- 區塊順序（12-208）：頁首（13-16）、訊息區（17-31，`pageError`/`operationMessage`）、載入中（33-40）、目前身分橫幅（46-119，含復原與清理提示）、忙碌進度（121-128）、已保存帳號清單或空狀態（130-184）、**保存卡片**（186-208，`MudPaper Class="content-card add-account-card"`）。對話框在 212-240。
- 頁面狀態欄位（246-268）：`pageState`、`switchPreview`、`removingProfile`、`switchTargetProfileId`、`newAlias`、`pageError`、`operationMessage`、`operationSeverity`、`switchStatusMessage`、`activeAction`、`isBusy`、`isPageLoading`、`hasLoadedPage`、`isSwitchDialogVisible`、`switchActionBlocked`。
- `PageAction` 列舉（1046-1055）：`None, Reload, Capture, RefreshQuota, PreviewSwitch, Switch, Recover, Catalog`。`ActiveActionText`（275-285）與例外訊息（585-593）都對 `PageAction` 做 `switch`。
- `RunPageActionAsync`（573-608）：`isBusy || !hasLoadedPage || disposed` 時直接返回；進入時 `isBusy = true; activeAction = action`；例外時依 `action` 設定通用錯誤訊息；`finally` 還原。
- `isBusy` 影響：身分橫幅「重新讀取身分」（65）、各帳號卡片 `IsBusy`（159）、對話框 `IsSubmitting`、保存卡片停用（`CanCaptureCurrentProfile` 內 `!isBusy`，889）。
- `CanCaptureCurrentProfile`（889-892）與 `CaptureDisabledReason`（894-920）如第 1 節；`CanEditCatalog`（951）為 `hasLoadedPage && !isBusy && !IsRecoveryRequired && !IsCleanupPending`。
- 進頁行為：`OnInitializedAsync`（327-346）先套用 `Accounts.CurrentPageState` 快取再 `LoadPageAsync`；`OnAfterRenderAsync` 的首次進頁額度刷新 `RefreshStaleOnEntryAsync`（348-393，使用 `Quotas.RefreshAsync`，會進入作業閘門）。

### 對話框元件寫法

- `ClaudeSwitchConfirmationDialog.razor`（187 行）：`MudDialog Visible="@Visible" VisibleChanged="SetVisibleAsync" Options="@DialogOptions"`，`Class="claude-switch-confirmation-dialog" ActionsClass="aam-dialog-actions" TitleClass="aam-dialog-title" ContentClass="aam-dialog-content"`；標題放 `TitleContent`；`DialogOptions`（`CloseButton=false, CloseOnEscapeKey=true, BackdropClick=false, MaxWidth.Medium, FullWidth=true`）；參數以 `[Parameter]` 傳入（`Visible`、`VisibleChanged`、`CanConfirm`、`IsSubmitting`、`StatusMessage` 等）；`OnConfirm`/`OnCancel`/`OnRecover` 為 `EventCallback`；執行中（`IsSubmitting`）時按鈕停用且 `SetVisibleAsync(false)` 不關閉（174-177）。由頁面持有 `isSwitchDialogVisible` 與預覽狀態。
- `ClaudeRemoveAccountDialog.razor`（61 行）：同樣的 `MudDialog` 寫法，`MaxWidth.Small`；`Busy` 參數；`OnConfirm` 為 `EventCallback<Guid>`。頁面以 `removingProfile is not null` 決定 `Visible`（212-217）。

### 測試位置與涵蓋範圍

- bUnit（`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Components.Tests\Claude\`）：`ClaudeAccountCardTests.cs`（222 行）、`ClaudeRemoveAccountDialogTests.cs`（110 行，`ComponentTestBase` 的 `RenderDialogProvider`；斷言 36 行含「Claude Desktop 目前的登入狀態與 Code Session 不受影響」）、`ClaudeSwitchConfirmationDialogTests.cs`（22 行，只驗證標題位於 TitleContent）。**沒有 `ClaudePage` 的 bUnit 測試。**
- `ClaudePage` 的轉譯測試在另一個專案：`C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeComponentRenderTests.cs`，以 `HtmlRenderer` 與 `CreatePageServices(...)`（`FakeClaudeAccountRepository`、`FakeInstallationLocator`、`FakeDesktopProfileStore`、`FakeProcessController`）渲染整頁，只做靜態 HTML 斷言（`Does.Contain`），沒有點擊互動。與保存卡片相關的現有斷言：187-199（空狀態文字）、518-536（Desktop 執行中顯示停用原因）、555-584（待復原時停用保存與切換）。
- UI 測試（`tests\AiAccountManager.UiTests`）：`NavigationTests.cs` 含 Claude 字樣，其餘為 Agy 與生命週期；未涵蓋 Claude 保存流程。

## 8. 測試

| 測試檔 | 涵蓋 |
| --- | --- |
| `C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeAccountServiceTests.cs`（813 行） | `CaptureCurrentProfileAsync` 各路徑：僅保存 API 驗證身分（137）、F002 穩定快照與 lease 釋放（190-270）、Local State key 變動（273）、待復原 journal（305）、需先停止 Desktop（541）、保存期間重啟（561、587）；`GetPageStateAsync` 身分判定；別名、排序、移除（658-770） |
| `ClaudeDesktopSwitchServiceTests.cs`（1687 行） | 預覽、切換、復原、回復的完整行為。與需求 6 訊息直接相關的斷言：990（還原後訊息）、1010（預覽訊息）、1071（還原後訊息）、170（`Does.Contain("請重新保存此帳號")`）。與需求 3 相關：`PreviewSwitchAsync_BlocksWhenRecoveryJournalIsPending`（242）、`SwitchAsync_LiveConfigHasNoAccountUuidAfterLaunch_RollsBackWithNoAccountUuidCode`（1170）、`SwitchAsync_LiveConfigHasNoTokenCandidatesAfterLaunch_RollsBackWithNoTokenCode`（1189） |
| `WindowsClaudeDesktopProfileStoreTests.cs`（1311 行） | 交易（備份、套用、外部改寫、重啟續行、僅還原 Cookies 保留 config）、`ReadCurrentAsync`、`CaptureStableSnapshotAsync` 鎖定與穩定性、`RestoreAsync`（含 sidecar 刪除，892 行）、綁定不符拒絕寫入 |
| `WindowsClaudeDesktopProcessControllerTests.cs`（615 行） | `CloseGracefullyAsync`、`GetStatusAsync`、`LaunchAsync`（含 MSIX 啟動逾時與 pending 追蹤） |
| `WindowsClaudeDesktopInstallationLocatorTests.cs`（572 行） | 定位器（含資料根完整性） |
| `ClaudeSessionHistorySyncServiceTests.cs`（160 行）、`WindowsClaudeSessionHistoryStoreTests.cs`（3530 行） | Session 索引 |
| `ClaudeAccountRepositoryTests.cs`（650 行） | catalog 與 snapshot repository |
| `ClaudeQuotaServiceTests.cs`（481 行） | 額度；檔內沒有含「登入」或「重新保存」字樣的斷言，`ClaudeQuotaService.cs` 的 185、197、253、291 行訊息目前沒有測試以字串斷言 |
| `ClaudeComponentRenderTests.cs`（1473 行） | 見第 7 節 |
| `C:\Workspace\Demo\AiAccountManager\tests\AiAccountManager.Tests\Claude\ClaudeTestDoubles.cs`（987 行） | 見下 |

`ClaudeTestDoubles.cs` 的替身：

- `ClaudeTestProcessController`（676-757）：`Status`、`CloseResult`、`SetStatusSequence`、`SetCloseResultSequence`、`ThrowOnLaunch`、`OnClose`、`OnLaunch`、`Operations` 清單、`CloseCallCount`、`LaunchCallCount`。`CloseGracefullyAsync` 回 true 時 `Status = NotRunning`；`LaunchAsync` 後 `Status = Running`。
- `ClaudeTestProfileStore`（386-579）：`CurrentSnapshot`、`CurrentCandidates`、`Operations`、`ThrowOnRead`、`ThrowOnRestore`、`ThrowOnRestoreTransaction`、`SnapshotLeaseValidationResult`、`StableSnapshotCandidates`、`SetCandidates`；新增 `IClaudeDesktopProfileStore` 成員時，此替身與 `ClaudeComponentRenderTests.cs:1113-1200` 內的 `FakeDesktopProfileStore`（1091）兩處都需實作。
- `ClaudeTestInstallationLocator`（330-384）：`ObservationResult`、`Result`、`ResolveBoundCallCount`、`OnResolveBound`。
- `ClaudeTestAccountRepository`（148-328）、`ClaudeTestQuotaRepository`、`ClaudeTestHistoryStore`、`ClaudeTestOAuthClient`、`ClaudeTestClock`、`ClaudeTestFingerprinter`、`ClaudeTestData`。
- `ClaudeComponentRenderTests.cs` 內另有自己的 `FakeClaudeAccountRepository`（926）、`FakeInstallationLocator`（1035）、`FakeDesktopProfileStore`（1091）、`FakeProcessController`（1224）、`FakeOAuthClient`（1259），與 `ClaudeTestDoubles.cs` 並存；新增介面成員時也需同步（兩套替身）。
- 新增 `IClaudeDesktopProcessController` 或 `IClaudeDesktopProfileStore` 成員，需同步修改的實作：`WIN\WindowsClaudeDesktopProcessController.cs`、`WIN\WindowsClaudeDesktopProfileStore.cs`、上述兩處測試替身。

## 9. 使用者文件引用

搜尋範圍：`README.md`、`docs\`、`CHANGELOG.md`、`packaging\`（含 winget yaml 與 `THIRD-PARTY-NOTICES.md`）。搜尋詞：「保存目前 Desktop 帳號」「登出」「重新登入」「新增帳號」「Claude Desktop 登入」「重新保存」。

**六個搜尋詞中，與 Claude 保存或登出引導相關的命中為零。** 命中與近似內容如下：

| 檔案與行號 | 搜尋詞 | 原文 | 與本需求的關係 |
| --- | --- | --- | --- |
| `C:\Workspace\Demo\AiAccountManager\README.md:63` | 登出、重新登入 | `2. 確認 `%LOCALAPPDATA%\ai-account-manager` 內只剩空目錄後，刪除整個 `%LOCALAPPDATA%\ai-account-manager`。若刪除仍失敗，登出 Windows 再重新登入後重試。` | 無關（Windows 使用者登出，解除安裝說明） |

「保存目前 Desktop 帳號」「新增帳號」「Claude Desktop 登入」「重新保存」在這四個位置無命中。與保存流程相關、可能需要同步的描述（不屬於搜尋詞命中）：

| 檔案與行號 | 原文 | 備註 |
| --- | --- | --- |
| `README.md:20` | `- 保存與切換 Claude Desktop 帳號。辨識 MSIX 與直接安裝版，以 profile API 核對身分；保存前要求 Desktop 已正常結束。` | 描述保存前置條件，新增流程由工具關閉 Desktop 後此句的準確度會改變 |
| `README.md:21` | `- Claude 切換帳號時，將來源帳號的 Code Session 索引覆蓋到目標帳號；對話 transcript 為同機共用檔案，不複製或改寫。` | 與需求 5 相關（新增流程不覆蓋索引） |
| `CHANGELOG.md:30` | `…復原時若 Claude Desktop 已登入回原帳號，保留較新的登入資料，Desktop 內網頁的登入狀態仍還原為切換前的原帳號。` | v0.4.1 歷史紀錄，含「登入」，不引導登出 |
| `CHANGELOG.md:185` | `- 新增 Claude Desktop 帳號保存、切換與額度查詢，支援 MSIX 與直接安裝版，切換時同步 Code Session 索引。` | v0.1.0 歷史紀錄 |
| `CHANGELOG.md:1-3` | 最新版為 `## v0.5.0 (2026-12-07)`，沒有 Unreleased 區段；HEAD 的 `562a193` 修正（切換預覽放行已失效登入資料）尚未列入 | 發佈前文件同步時需處理 |
| `docs\packaging.md`、`packaging\*` | 無 Claude 帳號操作相關描述 | 無需同步 |

## 10. 需求 #6 三處訊息的所在位置與原文

### (1) 保存卡片說明

`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop\Components\Pages\ClaudePage.razor:186-190`

```
<MudPaper Elevation="0" Outlined="true" Class="content-card add-account-card">
    <MudText Typo="Typo.h6">保存目前 Desktop 帳號</MudText>
    <MudText Typo="Typo.body2" Class="mud-text-secondary">
        在 Claude Desktop 登入要加入的帳號並正常結束程式，再保存目前帳號。
    </MudText>
```

按鈕文字 202 行 `"保存目前 Desktop 帳號"`、進行中文字 `"正在保存…"`。

### (2) 預覽 rejected 訊息

`C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Application\Claude\ClaudeDesktopSwitchService.cs:16-17`

```
private const string ReauthenticationRequiredMessage
    = "目標帳號保存的登入資料已失效，請在 Claude Desktop 登入此帳號後重新保存。在 Claude Desktop 登出會使保存的登入資料失效。";
```

使用處：747、751（token 候選為空或解析失敗）、771-772（API 回 `rejected` 或 `no_token`），皆回 `PreviewOutcome.ReauthenticationRequired`。測試斷言：`ClaudeDesktopSwitchServiceTests.cs:1010`（`Is.EqualTo` 完整字串）。

### (3) 還原後 rejected 訊息

`ClaudeDesktopSwitchService.cs:1229-1232`（`RollBackAfterFailureAsync` 回傳）

```
return new(SwitchOutcome.FailedRolledBack, rolledBack,
    forwardFailureCode == TargetIdentityUnverifiedCode + ":" + ClaudeDesktopIdentityReader.RejectedDetail
        ? "目標帳號保存的登入資料已失效，已還原原帳號。請在 Claude Desktop 登入目標帳號後重新保存。"
        : "Claude 帳號切換失敗，原來源帳號已還原並重新驗證。");
```

測試斷言：`ClaudeDesktopSwitchServiceTests.cs:990` 與 `1071`（`Is.EqualTo` 完整字串）。

### 同類但不在需求 #6 三處之內、仍引導在 Desktop 登入的文字（供設計判定是否一併處理）

| 位置 | 原文 |
| --- | --- |
| `ClaudePage.razor:134` | `請先在 Claude Desktop 登入，再保存目前帳號。`（空狀態） |
| `ClaudePage.razor:734` | `目前 Desktop 認證需要重新驗證。請先在 Claude Desktop 完成登入，再重新讀取身分。` |
| `ClaudePage.razor:869` | `此帳號需要重新驗證，請在 Claude Desktop 登入後重新保存。` |
| `ClaudePage.razor:913` | `請先在 Claude Desktop 重新登入，再重新讀取身分。` |
| `ClaudePage.razor:15` | `切換 Claude Desktop 登入帳號，切換時同步 Code 分頁的 Session 清單，並查詢各帳號額度。` |
| `ClaudeDesktopIdentityReader.cs:100` | `請在 Claude Desktop 重新登入。` |
| `ClaudeDesktopIdentityReader.cs:221` | `登入已失效，請在 Claude Desktop 重新登入。` |
| `ClaudeDesktopSwitchService.cs:154、657、662、668` | `目標帳號的登入資料已遺失或失效，請重新保存此帳號。…` |
| `ClaudeDesktopSwitchService.cs:15、636、641` | `目標帳號與保存時的身分不一致，請重新保存。`、`來源帳號的資料與目前安裝不符，請重新保存來源帳號。` |
| `ClaudeQuotaService.cs:185、197、253、291` | `…請在 Claude Desktop 重新登入並重新保存帳號。` |
| `ClaudeRemoveAccountDialog.razor:9` | `…之後無法再切換到這個帳號，需重新登入並保存。Claude Desktop 目前的登入狀態與 Code Session 不受影響。`（測試 `ClaudeRemoveAccountDialogTests.cs:36` 斷言後半句） |

以上只有「在 Claude Desktop 登出」一詞出現在 `ClaudeDesktopSwitchService.cs:17`；其餘為「登入」引導。需求 #6 的驗收句「畫面上沒有任何文字引導使用者在 Desktop 登出」，以全 `src` 搜尋「登出」，Claude 範圍內只有該處命中（`ICodexAppServerSession.cs:85-88` 與 `WindowsGracefulShutdown.cs:8` 為 Codex 與無關程式碼註解）。

## 11. 對設計有關鍵影響的發現摘要

1. 需求 #4 已是現有行為：保存以 `(AccountUuid, OrganizationUuid)` 加同來源綁定判定既有 profile，既有則 `ProfileRevision + 1`、`Status = Verified`，不會建立重複項目（`ClaudeAccountService.cs:272-365`）。
2. `ClaudeAccountService.CaptureCurrentProfileAsync` 不關閉 Desktop，Desktop 執行中一律拒絕；全專案只有切換服務呼叫 `CloseGracefullyAsync`。「完成並保存」需要在保存前新增關閉步驟，且關閉前須有 `pendingObservation` 或已保存 profile 的綁定才能定位安裝（`ClaudeAccountService.cs:609-653`）。
3. 沒有清除 live 登入資料的方法。`ReplaceAuthFields` 已能產生「無三個認證鍵」的 config，`DurableFileTransaction` 支援刪除型變更與備份回復，但 `PrepareRestoreAsync` 的 `ValidateSnapshot` 要求 Cookies 非空，所以現有還原路徑不能刪除 Cookies 資料庫。`RestoreAsync` 單呼叫版本在生產程式碼中沒有呼叫端。
4. Cookies 檔缺少時，所有 locator 呼叫都失敗（`data-layout-unknown`，`WindowsClaudeDesktopInstallationLocator.cs:559-578、94-96、270-271`），包含 MSIX 的 `RequireDesktopStoppedAsync`。process controller 不受影響。清除與重新啟動之間的任何 locator 呼叫都會失敗，Desktop 重建 Cookies 的行為只有需求摘要的實機驗證為證據。
5. 切回原帳號的既有 `PreviewSwitchAsync` 在 `ClaudeDesktopSwitchService.cs:617-626` 以「live 身分已驗證且對應已保存 profile」為來源前提；未登入（`ClaudeDesktopIdentityReader.cs:83-92` 回 `Mismatch`）與登入未保存帳號都在此被擋下，`SwitchAsync` 因 `CanProceed == false`（95-99、108-113）回 `Rejected`。需求 #3 在這兩種狀態下沒有既有可用路徑。
6. `SwitchAsync` 在生產設定（`historyService` 非 null）一定覆蓋目標帳號的 Code Session 清單（258-321），沒有略過參數；與需求 #5「不覆蓋任何帳號的 Code Session 索引」直接衝突。
7. `ClaudeOperationGate` 只能在單次呼叫內持有。「新增帳號」流程跨越使用者登入時間，持有租約會阻塞額度刷新、頁面讀取、更新套用（`EnterUpdateApplyAsync`）與 WebView 重建，關閉主視窗時會被 `StopAccepting` 取消。流程狀態無處可存：切換 journal 只有一筆、`Stage` 為切換專用、`RollBackAfterFailureAsync` 需要來源與目標 profile；`ClaudePage` 的欄位在離開頁面時消失。
8. 待復原或待清理交易會擋下保存（109-115）、預覽（563-571）與清單變更（806-810）；新流程若沿用 journal，需與這些檢查共存。
9. `profile.Status` 從未被寫為 `ReauthenticationRequired`；「已失效」只由預覽即時驗證與額度狀態呈現。重新保存會把 `Status` 寫回 `Verified`。
10. 需求 #6 三處訊息位置已確認（第 10 節）。除三處外，另有至少十餘處引導「在 Claude Desktop 登入」的文字，其中只有 `ClaudeDesktopSwitchService.cs:17` 含「登出」；兩項被測試以完整字串斷言（990、1010、1071）。
11. 使用者文件：六個搜尋詞在 README、docs、CHANGELOG、packaging 沒有與 Claude 保存或登出引導相關的命中；README 20、21 行描述保存與 Session 索引同步，CHANGELOG 沒有 Unreleased 區段。
12. 測試替身有兩套並存（`ClaudeTestDoubles.cs` 與 `ClaudeComponentRenderTests.cs` 內的 Fake 類別）；`ClaudePage` 沒有 bUnit 互動測試，只有靜態 HTML 轉譯測試。
