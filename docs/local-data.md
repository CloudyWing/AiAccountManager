# 本機資料與登入資料

## 檔案位置

資料根目錄為 `%LOCALAPPDATA%\AiAccountManager\data`，下表路徑以此為起點。

| 路徑 | 內容 |
| --- | --- |
| `codex-profiles\<guid>\CODEX_HOME` | 各 Codex 帳號的隔離環境 |
| `codex-desktop` | Codex Desktop 的登入快照與切換交易紀錄，以 DPAPI 保護 |
| `claude-profiles` | Claude 帳號清單、登入快照與切換交易紀錄 |
| `window.json` | 視窗位置與大小 |
| `logs` | `app.log` 與 `webview-recovery.log` |

設定、額度快照與以 DPAPI 保護的 identity key 也在資料根目錄下。

## Codex 登入資料

- 每個帳號使用固定的 `CODEX_HOME`，路徑由 profile GUID 決定。OAuth token 由該環境的 Codex app-server 與 Windows keyring 管理，不寫入產品的 JSON 檔。
- 刪除帳號時，先清除該隔離環境的 keyring entry。
- 開啟儀表板或 Codex 頁時，讀取 Codex Desktop 的 `%USERPROFILE%\.codex\auth.json` 以辨識目前登入的帳號，只有切換帳號時才會寫入。
- 切換時先正常關閉 Codex Desktop，寫入目標帳號的登入快照並確認身分後再重新開啟；失敗時還原原本的登入。
- 切換中斷後按「還原 Desktop 登入」時，若 Codex Desktop 已改用其他登入，會保留目前的登入。

## Claude 登入資料

- 支援 MSIX 與直接安裝版的 Claude Desktop，以 profile API 核對帳號身分。
- 切換帳號時，將來源帳號的 Code Session 索引覆蓋到目標帳號。對話 transcript 為同機共用檔案，不複製或改寫。

## 額度快照與通知

- 查詢失敗時保留最後一份完整快照，依退避時間重試。
- 額度偏低通知以額度視窗的重置時間去重，精度為分鐘，每輪檢查最多發出一則。
