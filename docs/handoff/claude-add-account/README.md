# Claude 新增帳號功能交接文件（臨時）

本目錄是「Claude 新增帳號（本機清除登入資料）」功能的跨機器交接資料，只存在於臨時分支。分支合併前刪除整個 `docs/handoff/` 目錄。

## 接手步驟

1. 在 repo 根目錄執行下列命令，把交接資料還原到 `.local\ai-sessions\`，使文件中的路徑可解析。

   ```powershell
   Copy-Item -Path .\docs\handoff\claude-add-account\ai-sessions\* -Destination .\.local\ai-sessions\ -Recurse -Force
   ```

2. 讀取 `.local\ai-sessions\report\claude-add-account\handoff-checkpoint.md`，從「下一站」接續。
3. 先取得「未決事項」表中 B1、B2、B3、B7 的決定，以及 ADR 候選是否建檔，再進入實作。

文件內的絕對路徑以產生這些文件的機器上的 repo 根目錄為準。repo 位於其他路徑時，以實際的 repo 根目錄替換路徑前綴。

## 內容

| 路徑 | 內容 |
| --- | --- |
| `ai-sessions/handoff/claude-add-account/requirement-summary.md` | 已確認的需求摘要 |
| `ai-sessions/handoff/claude-add-account/design.md` | 設計文件（6 個 Phase、37 個任務），驗收檢查清單已通過 |
| `ai-sessions/report/claude-add-account/handoff-checkpoint.md` | 交接檢查點，含未決事項、推薦答案與 ADR 候選 |
| `ai-sessions/report/claude-add-account/survey-impact-scope.md` | 影響範圍盤點 |
| `ai-sessions/report/claude-add-account/survey-ui-baseline.md` | 樣式基準掃描回報 |
| `ai-sessions/style-baselines/` | Desktop app 的樣式基準與靜態樣本頁 |
