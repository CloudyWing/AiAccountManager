# 樣式基準回報 desktop

## 交接欄位

| 欄位 | 內容 |
| --- | --- |
| `app-name` | `desktop` |
| `baseline-path` | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-style-baseline.md` |
| `sample-path` | `C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-component-sample.html` |

## 掃描範圍

- app 來源根為 `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop`，LineContext 為 `claude-add-account`。
- 讀取 `Components/**/*.razor` 21 檔、`wwwroot/css/app.css`、`wwwroot/index.html`，另讀 `Program.cs:112` 核對元件註冊。
- 專案沒有 `*.razor.css`、`<style>` 區塊與行內 `style` 屬性。權威層為 `app.css` 加 `App.razor:45-77` 的 MudTheme，佐證層為 `.razor` 內 MudBlazor 元件參數。

## 數量

| 項目 | 數量 |
| --- | --- |
| 已統一項數 | 42（色彩 16、間距與尺寸 15、字級與字重 5、圓角與陰影 5、元件契約已確認 1） |
| 模式數 | 13（具名版型 10、操作模式 3） |
| 待決策項數 | 12 |

## 待決策清單

| 編號 | 用途類 | 候選與次數 |
| --- | --- | --- |
| D1 | 對話框內取消與中止按鈕 | Text 無色 4；無屬性 1；Error Text「取消登入」1 |
| D2 | 對話框非破壞性確認按鈕 | Filled Primary 2；僅 Primary 未設 Variant 1 |
| D3 | Warning 類 Alert 內動作按鈕 | Filled Primary 1（`ClaudePage.razor:112`）；Text 無色 1（`CodexPage.razor:58`），樣本不足 |
| D4 | 對話框 `CloseOnEscapeKey` | true 4；false 1；未設定 1 |
| D5 | 對話框內容區 `MudStack` 間距 | 2 為 4；3 為 2 |
| D6 | 進行中狀態區塊的文字與進度條順序 | 進度條在前 6；文字在前 2；標題夾中間 1 |
| D7 | 額度查詢觸發元件 | Claude 文字按鈕；Codex 圖示按鈕；Antigravity 頁首 Outlined 按鈕 |
| D8 | 操作成功回饋位置 | 頁面訊息區 Alert（Claude）；Snackbar（Codex 7 處、Agy 1、設定 3） |
| D9 | Fresh 狀態訊息 Alert severity | Success 1（Claude）；Info 2（Codex、Agy） |
| D10 | Alert 內動作按鈕排版 | 直接放 4；`MudStack Row` 3；`MudStack` 直排 2 |
| D11 | 新增帳號的流程視窗與停用原因 | Claude 無視窗且有停用原因；Codex 有登入視窗且無停用原因 |
| D12 | 卡片內額度訊息 Alert 的 Dense | `Dense` 1 處，樣本不足 |

D3、D6、D8、D10 與下游工作（Claude 頁既有卡片新增按鈕與流程進行中狀態區塊）直接相關。

## 樣本頁

- `file://` 開啟檢查：Playwright 的 `browser_navigate` 拒絕 `file:` 協定（錯誤訊息為 Access to "file:" protocol is blocked），未能以瀏覽器實際開啟。已執行的靜態檢查為 `<script` 0、`http(s)://` 0、`<link` 0、`src=` 與 `href=` 0、`url(` 0、`@import` 0，CSS 全部內嵌。符合可直接開啟的條件，但未經瀏覽器實測。
- 調色盤變數：`--mud-palette-*` 由 `App.razor:46-61` 淺色 Palette 宣告於樣本頁區塊 A，只呈現淺色主題。
- 靜態樣本無法重現：所有 MudBlazor 元件（`MudButton`、`MudIconButton`、`MudChip`、`MudAlert`、`MudPaper` 外框、`MudProgressLinear`、`MudTextField`、`MudSelect`、`MudDialog`、`MudText` 字級）。`MudBlazor.min.css` 在本機找不到可相對引用的副本（`~/.nuget/packages` 不含 mudblazor，`dotnet` 因 `global.json` 的 SDK 版本不符無法列出套件路徑），樣本頁以虛線標示區塊與原始 razor 位置代替。額度條等級標籤的 success、warning、error 色在原始碼中沒有色碼，同樣無法重現。
- 日期、時間、日期時間元件在專案中未偵測到；下拉選單為設定頁的 `MudSelect`，只附來源片段。

## 限制

- 全程唯讀，只寫入 `style-baselines/` 內兩個檔案與本回報檔。
- 狀態色、各 Typo 字級與 `MudPaper Outlined` 邊框色未在專案原始碼中定義，列於基準「未偵測到的面向」。
