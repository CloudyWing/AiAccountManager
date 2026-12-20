# Changelog

## v0.6.0 (2026-12-20)

### New Features

- Claude 頁面新增「新增帳號」。工具關閉 Claude Desktop、清除本機登入資料後以未登入狀態重新開啟，不呼叫登出，已保存帳號的登入資料維持有效。在 Desktop 登入新帳號後按「完成並保存」即保存該帳號；中途按「取消」會還原為原本的登入狀態。
- 目前帳號已保存且已驗證時，新增帳號前會自動重新保存；未保存或登入已失效時，須先確認才清除。
- Claude 頁面新增「保存目前帳號」。Desktop 目前登入的帳號驗證通過後，由工具關閉 Desktop 並保存，不清除登入資料；Desktop 原本開著時會再次開啟。
- 原本引導到 Claude Desktop 重新登入或登出的訊息，改為引導使用「新增帳號」。

### Bug Fixes

- 修正放置一段時間後，顯示或電源變更使 Windows 畫面引擎失效，程式停止回應或直接結束。失效後改為自動重新啟動，並依先前的視窗狀態顯示或留在系統匣；重新啟動前最多等待進行中的帳號操作 2 分鐘。使用者已要求結束、或 10 分鐘內已重新啟動 3 次時，只結束程式。
- 修正 Claude 切換預覽時，目標帳號已保存的登入資料已被伺服器作廢仍放行，Desktop 關閉並重新開啟後才切換失敗、還原原帳號，畫面看不出原因。預覽改為事先擋下並提示重新保存目標帳號；profile API 暫時錯誤時提示稍後再試，兩者都不會關閉 Desktop。

### Documentation

- README 補充新增帳號、保存目前帳號與畫面引擎失效後自動重新啟動的說明。

## v0.5.0 (2026-12-07)

### New Features

- 新增 Antigravity 額度顯示。透過本機 agy CLI 的 `agy usage --json` 取得目前登入帳號各模型群組的 5 小時與每週額度，提供 Antigravity 頁面、導覽項目與儀表板卡片，並納入既有的排程刷新與額度偏低通知。
- Antigravity 剩餘 100% 的視窗顯示「額度充足」，其餘視窗顯示重設時間；剩餘未滿 100% 時顯示值最多為 99%。重設時間無法解析時顯示「重設：未知」。
- 找不到 agy CLI 或查詢失敗且沒有保存的額度時，顯示「未知」與原因，不顯示 0%。已有保存的額度時保留顯示，並依退避時間重試。
- Antigravity 額度保存失敗或發生衝突時，提示會持續顯示，直到保存檔內容變動為止。
- Antigravity 額度需另行安裝並登入 agy CLI，agy 不隨產品封裝。

### Refactoring

- 應用程式專案的非同步呼叫不再指定 `ConfigureAwait(false)`。背景排程與 Codex app-server 的讀取迴圈改在執行緒集區執行，Codex 身分讀取取得鎖定時也切換到執行緒集區，使從畫面啟動的工作不會在視窗關閉後卡住程式結束。

### Tests

- 新增 Antigravity 額度的單元、元件與 UI 測試，涵蓋 agy 輸出解析、逾時時只終止 agy 與其子程序、額度保存與通知。
- 修正 UI 測試附加剛啟動的程式時偶發失敗。附加失敗時改為 10 秒內重試，仍失敗時結束程式並清理資料目錄，不再使後續 UI 測試全部略過。

### Documentation

- README 補充 Antigravity 額度功能、agy CLI 的安裝需求，以及 UI 測試會執行 `agy usage` 查詢額度。

## v0.4.1 (2026-12-04)

### Bug Fixes

- 修正 Claude 帳號切換失敗後，按「重試復原」一律失敗，帳號停在錯誤狀態，所有已保存帳號都無法再切換。復原時會先保存切換期間被 Claude Desktop 改寫的檔案，再還原為切換前的內容；復原過程中斷後重試，會從中斷處繼續。復原時若 Claude Desktop 已登入回原帳號，保留較新的登入資料，Desktop 內網頁的登入狀態仍還原為切換前的原帳號。
- 修正重建網頁畫面後導回原頁面時，期限前最後不到 1 毫秒內會連續用完全部嘗試次數，記錄的失敗原因誤寫為嘗試次數用完。

### Changes

- Claude 切換時清理對話記錄的時間縮短，約 600 個檔案由約 80 秒降為約 2 秒。搬移每個檔案前仍會確認 Claude Desktop 未執行。

### Upgrade Notes

- 從 v0.4.0 升級前，請先完成或復原進行中的 Claude 切換。v0.4.0 切換中途中斷留下的檔案，升級後的處理方式與 v0.4.0 相同。
- 在 v0.4.1 復原失敗或清理期間降版回 v0.4.0，v0.4.0 不保證能讀取當時的切換紀錄。

### Refactoring

- 移除未使用的 Claude 對話記錄交易判斷方法。

### Tests

- 新增 Claude 切換復原的測試，涵蓋復原中斷後續行、v0.4.0 留下的暫存檔與切換紀錄相容。
- 新增導回原頁面在期限剩餘不到 1 毫秒時的測試。

### Documentation

- 「解除安裝後重新安裝顯示已安裝」的疑難排解由 docs/packaging.md 移到 README。
- docs/packaging.md 移除封裝腳本的內部步驟與 Windows Sandbox 驗證步驟，README 與 docs/packaging.md 的封裝範例版號改為 `<version>`。

## v0.4.0 (2026-11-13)

### New Features

- 支援未訂閱的 Codex 免費方案帳號。帳號卡與儀表板顯示「免費方案」標籤與「30 天」額度，不再顯示回應不完整；重置券確認對話框同樣改顯示 30 天額度。免費方案帳號不納入推薦切換與額度偏低通知。

### Bug Fixes

- 修正重建網頁畫面後導回原頁面時，最多會超出 10 秒期限 100 毫秒。

### Changes

- 精簡使用者可見的提醒與說明文字，移除內部名詞、實作說明與內部代碼。Claude 查詢限制改以本地時間顯示。
- Claude 切換復原失敗時，依原因分別提示先結束 Claude Desktop、確認只保留一份安裝或資料、確認使用切換時的 Windows 使用者登入，或稍後重試。

### Refactoring

- 重建網頁畫面後導回原頁面的流程移到獨立類別，時間設定由呼叫端傳入。

### Tests

- 新增導回原頁面流程的測試，涵蓋導覽成功、目標失效、畫面尚未就緒、派送逾時與延遲執行等情境。

### Documentation

- README 與 docs/packaging.md 的封裝範例版號更新為 0.4.0。

## v0.3.2 (2026-11-13)

### New Features

- Codex 重置消息新增「可能重置」一行，顯示 codex-resets.com 提供的重置機率、預測等級、預測時段、有效期限與原文連結。預測過期或資料缺少有效期限時不顯示，也不影響其餘消息。

### Bug Fixes

- 修正主視窗長時間開啟後整片空白、無法恢復的問題。解除鎖定、電腦喚醒、顯示設定變更、從系統匣叫回視窗或 WebView2 程序失敗時，程式會重建網頁畫面並回到原本的頁面。重建事件記錄於 `%LOCALAPPDATA%\AiAccountManager\data\logs\webview-recovery.log`。
- 補上正體中文字型後備，修正部分中文字的粗細與顏色和同一行其他文字不一致。

### Changes

- Blazor 元件的必填參數改為可為 null 的宣告並在使用處處理，未傳入參數時不再拋出例外。

### Tests

- 修正 UI 測試讀取 Desktop 程式結束代碼時拋出例外，`CloseMainWindow_ShutsDownGracefully` 恢復通過。

### Documentation

- README 與 docs/packaging.md 的封裝範例版號更新為 0.3.2。

## v0.3.1 (2026-11-09)

### Bug Fixes

- 修正 WinGet manifest 的授權網址指向不存在的 `LICENSE`，導致 winget-pkgs 的網址驗證失敗。授權網址改為 `LICENSE.md`。

### Documentation

- README 與 docs/packaging.md 的封裝範例版號更新為 0.3.1。

## v0.3.0 (2026-11-09)

### New Features

- 設定頁的低額度通知區新增「傳送測試通知」按鈕。測試氣泡和正式通知格式相同，內容改用範例值並標示為測試。低額度通知關閉時仍可傳送，點擊氣泡不切換頁面，也不影響正式通知的去重紀錄。
- 發佈正式版時，release workflow 會自動把 WinGet manifest 以 PR 提交至 `microsoft/winget-pkgs`，版號含 `-` 的預發布版本不提交。PR 審核合併後，可用 `winget install CloudyWing.AiAccountManager` 安裝。

### Changes

- 6 個 Dialog 的標題移到標題區，下方加上分隔線，標題與內容的間距加大，不會再被看成內容中的章節標題。
- Codex 帳號卡的重置券明細改為縮排清單：名稱靠左、到期日靠右，即將到期的項目以警示色標示，明細與「使用重置券」按鈕之間加大間距。明細標題改用 chevron 圖示，滑鼠點擊後不再出現白色外框，鍵盤操作時仍有 focus 指示。

### Bug Fixes

- 修正解除安裝後安裝目錄殘留，導致無法重新安裝的問題。原因是從本工具開啟的 Claude Desktop 與瀏覽器會繼承安裝目錄作為工作目錄，使安裝目錄被鎖住。現在程式啟動時若工作目錄位於安裝目錄內，會改用使用者設定檔目錄。
- 修正帳號卡展開按鈕的 `aria-expanded` 在收合時缺漏、展開時為空值的問題。

### Build & CI

- 新增 bUnit 元件測試與 FlaUI UI 測試專案。
- 新增以 `CloudyWing/devops-templates` 執行的 CI，並排除需要互動式桌面的 UI 測試。
- release workflow 改由共用流程建立 GitHub Release 並上傳附件。
- 新增 Dependabot 設定。

### Documentation

- README 與 docs/packaging.md 補充 WinGet 安裝與自動提交說明，封裝範例版號更新為 0.3.0。
- docs/packaging.md 新增解除安裝後重新安裝仍顯示「已安裝」的疑難排解。

## v0.2.1 (2026-11-05)

### Bug Fixes

- 修正 Codex 與 Claude 頁面在載入或畫面更新途中被釋放（例如切換到其他頁面）時，程式可能因未處理例外而整個結束的問題。頁面改為在初始化時保存生命週期取消權杖，並在每次等待後確認頁面仍存在；Claude 頁面釋放後也不再誤設載入失敗訊息。
- 修正淺色主題下 AppBar 標題與選單圖示為白字白底而看不見的問題。

### Documentation

- README 與 docs/packaging.md 的封裝範例版號更新為 0.2.1。

## v0.2.0 (2026-11-04)

### New Features

- 安裝器改由 Velopack 處理 Microsoft Edge WebView2 Evergreen Runtime，程式啟動時仍保留 Runtime 檢查與失敗原因提示。
- 重複啟動時喚醒並前景化既有視窗，不建立第二份背景服務；既有程序無回應時顯示提示後結束。
- 新增 WinGet manifest 與產生器，含中英文 locale、安裝器資訊與一致性測試。manifest 未提交至 microsoft/winget-pkgs，需以本機 manifest 安裝。

### Changes

- 使用者可見的顯示名稱統一由 AppIdentity 常數提供，涵蓋視窗標題、開始選單、已安裝應用程式清單、系統匣與通知來源。Package ID 與安裝路徑不變。
- 額度偏低通知改以分鐘精度正規化去重，同一個額度視窗每輪只發一則；決策日誌不含帳號識別、別名或 email。

### Bug Fixes

- 修正主視窗內容區可能完全空白且宿主程序持續高 CPU 的問題。額度讀取不再等待 Claude 作業閘門，背景作業停在網路呼叫時，儀表板仍可完成首次轉譯；帳號頁讀取只在可觀察狀態實際改變時發出狀態變更事件，避免自我觸發的重複讀取迴圈。
- 修正並行作業可能互相覆寫額度狀態的問題。額度讀取改以寫入版本與讀取世代保護，寫入作業的結果不被較舊的讀取覆蓋，兩個並行讀取逆序完成時較舊者不覆寫較新者。
- 修正 Claude Desktop 啟動沒有回應時帳號切換無限等待的問題。啟動等待上限為 60 秒；逾時後啟動仍在進行時，狀態顯示未知，並拒絕再次啟動與帳號切換寫入，直到該次啟動結束。

### Documentation

- README 新增安裝章節，說明 GitHub Releases 安裝與 WinGet manifest 的實際可用範圍，功能清單補上低額度通知與重複啟動喚醒。
- README 與 docs/packaging.md 的封裝範例版號更新為 0.2.0。

## v0.1.0 (2026-11-01)

### New Features

- 新增 Codex 帳號保存、額度查詢與排程刷新，以及 Codex Desktop 帳號切換，切換失敗時回復原帳號。
- 新增 Claude Desktop 帳號保存、切換與額度查詢，支援 MSIX 與直接安裝版，切換時同步 Code Session 索引。
- 新增儀表板，顯示 Claude 與 Codex 各帳號的額度、重置時間與更新時間，背景刷新後自動更新。
- 新增 Codex 重置券的數量與到期顯示、確認後使用，以及到期前自動使用的實驗性功能。
- 新增 Claude 額外重置的剩餘次數與期限顯示。
- 新增 Codex 重置消息卡，顯示預定與最近一次的全體重置，資料來源為第三方網站 codex-resets.com。
- 新增關閉視窗時縮到系統匣，以及開機自動啟動。
- 新增額度偏低通知，以及自動使用重置券後的系統匣通知。
- 新增儀表板的建議切換帳號，在目前帳號額度偏低時列出候選帳號並可直接前往切換。
- 新增 Velopack 自動更新，未設定更新來源時使用 GitHub Releases。
- 新增跟隨系統、淺色與深色主題設定。
