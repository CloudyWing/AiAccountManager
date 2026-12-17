# 交接檢查點：claude-add-account

- lineSlug：`claude-add-account`
- work-root：`C:\Workspace\Demo\AiAccountManager`
- 檢查點類型：design-pending-decision（Design 驗收檢查清單已通過，§7 盲點待使用者決定，尚未寫入 `design-accepted`）
- 分支：`fix/claude-switch-stale-token`，含切換預覽修正 commit `562a193` 與本線交接文件 commit
- `requirement-summary.md`：`C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\handoff\claude-add-account\requirement-summary.md`
- `design.md`：`C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\handoff\claude-add-account\design.md`
- 設計驗收結果：第 1 輪，7 項檢查（需求覆蓋、[REWRITE] 配套、§6 正負向、§1 一致性、實作約束承接、§6 可判定、使用者文件盤點）全部通過，無 Critical、Major、Minor。
- UI 基準：app-name `desktop`；baseline-path `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-style-baseline.md`；sample-path `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-component-sample.html`。
- confirmed-choices（使用者於本線逐題選定）：D11 對話框（比照 CodexLoginDialog，不可 Esc 或點背景關閉）；D1、D2、D4 取消為 Error Text、完成並保存為 Filled Primary、`CloseOnEscapeKey = false`；D6 文字在前、進度條在後；D8 結果顯示於 Claude 頁訊息區。

## 已回收的派遣報告

| 報告 | 路徑 | 三態 |
| --- | --- | --- |
| 影響範圍盤點 | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\report\claude-add-account\survey-impact-scope.md` | 收下（抽查定位器 Cookie 要求與無帳號 UUID 判定，與原始碼一致） |
| 樣式基準 | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\report\claude-add-account\survey-ui-baseline.md` | 收下 |
| Architect 設計 | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\handoff\claude-add-account\design.md` | 收下，驗收檢查清單通過 |

## 下一站

1. 取得使用者對下列「未決事項」的決定。決定改變需求者（B2、B3），依覆寫前備份更新 `requirement-summary.md` 並由 `Architect` 修訂 `design.md` 對應段落；B1、B7 只影響設計者，由 `Architect` 修訂。
2. 使用者對 ADR 候選表態。
3. 寫入 `design-accepted` 檢查點，依 `rules/claude/30-dispatch.md`「Workflow Phase 的實作分流」逐 Phase 選派，派生 Developer（`design.md` 共 6 個 Phase、37 個任務）。

## 未決事項（待使用者決定，附推薦答案）

| 編號 | 問題 | 推薦 | 替代 |
| --- | --- | --- | --- |
| B1、B8 | 新增帳號區塊取代保存卡片後，是否保留「不清除、直接保存目前帳號」的入口。不保留時，第一次使用（Desktop 已登入但沒保存過）也須清除後重新登入同一帳號 | 保留次要入口：新增帳號區塊內放文字按鈕「保存目前帳號」，只在 Desktop 目前帳號驗證通過時可用，由工具關閉 Desktop 後保存，不清除 | 不保留，只有「新增帳號」一個入口 |
| B2 | 取消新增時，原帳號本來就沒保存的處理。清除前的備份含原帳號登入資料，技術上可還原 | 一律還原清除前狀態（需修改需求 #3 後半句，清除備份保留到流程結束） | 依需求 #3 字面停在未登入，清除後立即刪除備份 |
| B3 | 按「完成並保存」後 Desktop 維持關閉或重新開啟 | 重新開啟，以剛加入的帳號繼續使用（需修改需求 #1 字面） | 依需求 #1 字面維持關閉 |
| B7 | 「確認清除」對話框兩顆按鈕都是紅色文字按鈕，內容區間距 3 | 「清除並繼續」維持紅色文字，「取消」改無色文字，間距 3 | 照設計，兩顆都紅色文字 |

## ADR 候選（建檔須經使用者同意）

| 選型 | 被捨棄的選項 | 維護者可能做出的違反修改 | 當時的來源 |
| --- | --- | --- | --- |
| 以本機清除登入資料取代登出 | 呼叫 Claude 登出 API；要求使用者在 Desktop 內登出 | 把新增帳號流程改回呼叫登出 API，或在文字中引導在 Desktop 登出，導致已保存帳號的登入資料失效 | 需求摘要「已確定的實作約束」與「排除項目」；2026-12-17 實機驗證 |

## 已自行吸收的盲點

- B4：Cookie 重建時機不明。設計在 Cookie 缺少期間不呼叫定位器，完成時以定位成功與身分驗證通過作為登入完成條件。
- B5：取消還原整份 `config.json`。與切換失敗回復的既有行為相同。
- B6：流程期間 MSIX 套件更新。程序狀態未知時入口回 `NotSaved` 或 `DesktopStillRunning`，可重試。

## 環境

- 本機 SDK 與 `global.json` 釘選版本不符時的建置方式見專案根目錄 `AGENTS.local.md`（不進版控）。`design.md` §6 的建置命令已依此撰寫。

## 尚無證據的待解問題

無。
