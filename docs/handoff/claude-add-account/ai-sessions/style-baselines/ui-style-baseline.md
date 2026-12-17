# 樣式基準 desktop

## 掃描範圍

| 項目 | 內容 |
| --- | --- |
| app-name | `desktop` |
| app 來源根 | `C:\Workspace\Demo\AiAccountManager\src\AiAccountManager.Desktop` |
| 產生時間 | 2026-12-17 16:09:18（+08:00） |
| 架構 | WPF 承載的 Blazor Hybrid，元件庫為 MudBlazor 9.11.0（`Directory.Packages.props:14`，引用於 `AiAccountManager.Desktop.csproj:35`） |
| 載入的樣式資源 | `wwwroot/index.html:15` 載入 `_content/MudBlazor/MudBlazor.min.css`，`wwwroot/index.html:16` 載入 `css/app.css`，專案自有樣式表只有這一份 |
| 掃描的目錄與檔案數 | `Components/**/*.razor` 共 21 檔、`wwwroot/css/app.css` 1 檔（707 行）、`wwwroot/index.html` 1 檔；為核對狀態色彩映射與元件註冊，另讀 `Program.cs:112` |
| 本輪詳讀範圍（in-scope） | `Components/Claude/` 3 檔、`Components/Codex/` 5 檔、`Pages/ClaudePage.razor`、`Pages/CodexPage.razor`、`Components/Shared/` 2 檔、`App.razor`、`Layout/MainLayout.razor`、`Layout/NavMenu.razor` |
| 全樹統計範圍（app-wide） | 另含 `Pages/AgyPage.razor`、`Pages/DashboardPage.razor`、`Pages/SettingsPage.razor`、`Agy/AgyQuotaCard.razor`、`Settings/UpdateSettings.razor`，僅用於全 app 計數與元件契約，各表標明使用哪一種範圍 |
| 排除 | `bin/`、`obj/`、`.local/`、`node_modules/`（不存在）；`src` 下其餘專案不是前端 app，未掃描 |

**Phase 2 來源分層對照**

專案沒有 `*.razor.css`、沒有 `<style>` 區塊（`Components` 下搜尋結果為 0），`.razor` 與 `index.html` 中的行內 `style=` 屬性也是 0。分層依下表對映，佐證層改以 MudBlazor 元件參數承擔。

| 層級 | 本專案對映 | 涵蓋檔案 |
| --- | --- | --- |
| 權威層 | 共用 CSS、品牌變數與框架主題設定 | `wwwroot/css/app.css`（含 `:48-61` 品牌變數）；`Components/App.razor:45-77` 的 `MudTheme`（淺色與深色 Palette）與 `:35-43,107-130` 的字型設定 |
| 佐證層 | 各 `.razor` 內 MudBlazor 元件參數（`Variant`、`Color`、`Severity`、`Size`、`Spacing`、`Typo`、`DialogOptions`） | in-scope 與 app-wide 的 `.razor` 檔，依用途類參與 70% 與 20% 門檻判定 |
| 雜訊層 | 行內 `style` 屬性 | 0 處 |

**頁面與元件來源**

頁面入口取自 `Components/Layout/NavMenu.razor:2,5,8,11,14` 與各頁 `@page` 指示詞（各檔第 1 行）。

| 頁面 | 路由 | 元件來源 |
| --- | --- | --- |
| `Pages/DashboardPage.razor` | `/` | MudBlazor 元件與 `dashboard-*` 專案 class |
| `Pages/ClaudePage.razor` | `/claude` | MudBlazor（`MudPaper`、`MudAlert`、`MudChip`、`MudButton`、`MudTextField`、`MudProgressLinear`、`MudStack`、`MudText`）；專案封裝 `ClaudeAccountCard`、`ClaudeRemoveAccountDialog`、`ClaudeSwitchConfirmationDialog`、`QuotaBar`、`AccountAvatar`；原生 `<details>`、`<dl>`、`<header>` |
| `Pages/CodexPage.razor` | `/codex` | 同上，封裝元件為 `CodexAccountCard`、`CodexLoginDialog`、`CodexRemoveAccountDialog`、`CodexSwitchConfirmationDialog`、`ResetCreditDialog`；原生 `<details>`、`<a>`、`<dl>` |
| `Pages/AgyPage.razor` | `/agy` | MudBlazor 與 `AgyQuotaCard` |
| `Pages/SettingsPage.razor` | `/settings` | MudBlazor（含 `MudSelect`）與 `UpdateSettings` |

判定依據是各頁的 `@using`、`@inject` 以及標記內的 `<Mud*>` 與專案元件標籤。

## 已統一慣例

門檻依 uiux-baseline 一致性判定：主導值佔該用途類 70% 以上且其餘任一值低於 20%。權威層的值直接列入。計數範圍欄標示 in-scope 或 app-wide。

### 色彩

| 用途類 | 值 | 層級與次數 | 代表位置 |
| --- | --- | --- | --- |
| 淺色主題 Palette | Primary `#dc2626`；Secondary `#b02121`；Tertiary `#d97706`；Background `#ffffff`；Surface `#f6f6f7`；TextPrimary `#1f2937`；TextSecondary `#4b5563`；Divider `rgba(176, 33, 33, .15)`；LinesDefault 與 LinesInputs `#c2c2c4`；PrimaryContrastText `#ffffff`；DrawerBackground `#f8f8f8`；AppbarBackground `#ffffff`；AppbarText `#1f2937` | 權威層 | `Components/App.razor:46-61` |
| 深色主題 Palette | Primary `#fb923c`；Secondary `#f97316`；Tertiary `#d97706`；Background `#1c1b1f`；Surface `#161618`；TextPrimary `#f8fafc`；TextSecondary `#a8a29e`；Divider `rgba(248, 250, 252, .12)`；LinesDefault 與 LinesInputs `#3c3f44`；PrimaryContrastText `#111827`；DrawerBackground `#26242a`；AppbarBackground `#202127` | 權威層 | `Components/App.razor:62-76` |
| 品牌色與導覽圖示色 | `--aam-brand-claude: #d97757`；`--aam-brand-agy: #4285F4`；`--aam-brand-codex-bg/fg` 淺色 `#ffffff`/`#000000`、深色 `#000000`/`#ffffff`；`--aam-nav-icon` 淺色 `#64748b`、深色 `#94a3b8` | 權威層 | `wwwroot/css/app.css:48-61` |
| 額度狀態 chip 色彩映射（Fresh、Stale 與 Incomplete、Error） | Fresh 為 `Color.Success`；Stale 與 Incomplete 為 `Color.Warning`；Error 為 `Color.Error`；其餘 `Color.Default` | 佐證層，app-wide 3/3（Claude、Codex、Agy） | `Pages/ClaudePage.razor:780-787`；`Components/Codex/CodexAccountCard.razor:243-249`；`Pages/AgyPage.razor:163-170` |
| 額度狀態 chip 色彩映射（Refreshing） | `Color.Info` | 佐證層，2/2（Claude、Codex；Agy 映射表未列此狀態） | `Pages/ClaudePage.razor:785`；`Components/Codex/CodexAccountCard.razor:247` |
| 額度條等級色（健康、偏低、危急） | 邊框與文字分別取 `--mud-palette-success`、`--mud-palette-warning`、`--mud-palette-error` | 權威層 | `wwwroot/css/app.css:260-273` |
| 目前帳號卡片的選取標示色 | 左側 4px 邊框取 `--mud-palette-primary`，底色取 `--mud-palette-background` | 權威層 | `wwwroot/css/app.css:99-102` |
| 額度訊息 Alert 的 Warning 與 Error 映射 | Stale、Incomplete 為 `Severity.Warning`；ReauthenticationRequired、Error 為 `Severity.Error` | 佐證層，app-wide 3/3 | `Pages/ClaudePage.razor:792-793`；`Pages/CodexPage.razor:880-881`；`Pages/AgyPage.razor:174-177` |
| Error 類 Alert 內動作按鈕 | `Color.Error` 加 `Variant.Text` | 佐證層，in-scope 7/7 | `Pages/ClaudePage.razor:23,101`；`Pages/CodexPage.razor:22,34,47,66,68` |
| 頁面與卡片主要動作按鈕（保存、切換、加入） | `Variant.Filled` 加 `Color.Primary` | 佐證層，in-scope 7/7 | `Components/Claude/ClaudeAccountCard.razor:89,130`；`Pages/ClaudePage.razor:197`；`Components/Codex/CodexAccountCard.razor:113,136`；`Pages/CodexPage.razor:141,218` |
| 移除與刪除確認按鈕 | `Color.Error` 加 `Variant.Text` | 佐證層，in-scope 4/4 | `Components/Claude/ClaudeAccountCard.razor:136`；`Components/Codex/CodexAccountCard.razor:139`；`Components/Claude/ClaudeRemoveAccountDialog.razor:15`；`Components/Codex/CodexRemoveAccountDialog.razor:15` |
| 查詢與重新讀取類文字按鈕 | `Variant.Text` 無色加 `Icons.Material.Filled.Refresh` | 佐證層，in-scope 3/3 | `Components/Claude/ClaudeAccountCard.razor:83-88`；`Pages/ClaudePage.razor:65-67`；`Pages/CodexPage.razor:125-127` |
| 次要 Outlined 按鈕（使用重置券） | `Variant.Outlined` 無色 | 佐證層，in-scope 3/3，皆為同一按鈕的條件分支 | `Components/Codex/CodexAccountCard.razor:86,94,102` |
| 狀態 chip | `Variant.Outlined`、`Size.Small`，色彩取狀態映射 | 佐證層，in-scope 7/7 | `Components/Claude/ClaudeAccountCard.razor:21,24`；`Components/Codex/CodexAccountCard.razor:20,22`；`Pages/ClaudePage.razor:59,62`；`Pages/CodexPage.razor:122` |
| 標記與計數 chip | `Variant.Text`、`Size.Small` | 佐證層，in-scope 5/5 | `Components/Claude/ClaudeAccountCard.razor:11,14`；`Components/Codex/CodexAccountCard.razor:13`；`Pages/ClaudePage.razor:140`；`Pages/CodexPage.razor:181` |
| `MudAlert` 的 Variant | `Variant.Outlined` | 佐證層，in-scope 19/20（離群 `ResetCreditDialog.razor:14` 未設） | `Pages/ClaudePage.razor:20`；`Components/Claude/ClaudeRemoveAccountDialog.razor:8` |

### 間距與尺寸

| 用途類 | 值 | 層級與次數 | 代表位置 |
| --- | --- | --- | --- |
| 頁面根容器間距 | `MudStack Spacing="4"` 加 `Class="page-stack"` | 佐證層，app-wide 5/5 | `Pages/ClaudePage.razor:12`；`Pages/CodexPage.razor:16` |
| 頁面容器寬度與外距 | `MudContainer MaxWidth="MaxWidth.Large"`；`.page-container` 上下內距 `1.5rem` | 權威層 | `Components/Layout/MainLayout.razor:15`；`wwwroot/css/app.css:26-28` |
| 卡片容器外觀 | `MudPaper Elevation="0" Outlined="true"` | 佐證層，in-scope 13/13（app-wide 24/24） | `Components/Claude/ClaudeAccountCard.razor:3`；`Pages/ClaudePage.razor:34` |
| 卡片內距與內部間距 | `.content-card` 為 `display: grid; gap: 1rem; padding: 1.25rem` | 權威層 | `wwwroot/css/app.css:34-38` |
| 帳號卡片內部間距 | 摘要與明細區 `gap: 1rem`；標題列 `gap: 0.75rem`；標題與標記 `gap: 0.25rem 0.5rem`；右側動作 `gap: 0.25rem`；主要動作列 `gap: 0.5rem`；別名列 `gap: 0.75rem` | 權威層 | `wwwroot/css/app.css:104-140,275-292` |
| 可點擊元件最小尺寸 | `.mud-button-root`、`.mud-icon-button`、`.mud-nav-link` 的 `min-height: 44px`；`.mud-button-root` 的 `min-width: 44px`；`<summary>` 的 `min-height: 44px` | 權威層 | `wwwroot/css/app.css:67-75,376-383` |
| 額度條格線與內距 | `repeat(auto-fit, minmax(min(100%, 14rem), 1fr))`、`gap: 0.75rem 1.5rem`；`.quota-bar` 的 `padding: 0.75rem`、`gap: 0.375rem` | 權威層 | `wwwroot/css/app.css:219-232` |
| 頭像尺寸 | `2.5rem` 正圓 | 權威層 | `wwwroot/css/app.css:155-167` |
| 斷點 | `1024px`、`640px` | 權威層，2 處 | `wwwroot/css/app.css:689,695` |
| 對話框寬度 | `MaxWidth.Small` 5 處、`MaxWidth.Medium` 1 處（`ClaudeSwitchConfirmationDialog`）；`FullWidth = true` 6/6 | 佐證層，in-scope 5/6 與 6/6 | `Components/Claude/ClaudeRemoveAccountDialog.razor:27-28`；`Components/Claude/ClaudeSwitchConfirmationDialog.razor:154` |
| 對話框關閉行為（CloseButton 與 BackdropClick） | `CloseButton = false`、`BackdropClick = false` | 佐證層，in-scope 6/6 | `Components/Claude/ClaudeRemoveAccountDialog.razor:24,26`；`Components/Codex/ResetCreditDialog.razor:24` |
| 對話框 class 組合 | `TitleClass="aam-dialog-title"`、`ContentClass="aam-dialog-content"` 6/6；`ActionsClass="aam-dialog-actions"` 5/6（`ResetCreditDialog` 第 1 行未設） | 佐證層，in-scope | `Components/Claude/ClaudeRemoveAccountDialog.razor:1`；`wwwroot/css/app.css:142-153` |
| 對話框內外距 | `.aam-dialog-actions` 左右內距 `1.5rem`、下內距 `1.5rem`；內容區上內距 `1rem`；標題下緣分隔線 `1px solid var(--mud-palette-divider)` | 權威層 | `wwwroot/css/app.css:142-153` |
| 進行中指示器 | `MudProgressLinear Indeterminate="true" Color="Color.Primary"` | 佐證層，in-scope 10/10 | `Pages/ClaudePage.razor:37,43,125`；`Components/Codex/CodexLoginDialog.razor:8` |
| 作業中按鈕文字 | 「正在…」格式 15 處、「處理中…」1 處（`ResetCreditDialog:18`），作業中同時 `Disabled` | 佐證層，in-scope 15/16 | `Components/Claude/ClaudeAccountCard.razor:87`；`Pages/ClaudePage.razor:66,102,113,202`；`Components/Codex/CodexAccountCard.razor:118`；`Pages/CodexPage.razor:35,126,146,219` |

### 字級與字重

| 用途類 | 值 | 層級與次數 | 代表位置 |
| --- | --- | --- | --- |
| 字型家族 | `Roboto`、`Microsoft JhengHei UI`、`Microsoft JhengHei`、`Helvetica`、`Arial`、`sans-serif`，`body` 與 MudBlazor 各 Typo 層級相同 | 權威層 | `wwwroot/css/app.css:10-12`；`Components/App.razor:36-43,125-127` |
| 頁面標題 | `Typo.h4` | 佐證層，app-wide 5/5 | `Pages/ClaudePage.razor:14`；`Pages/CodexPage.razor:76` |
| 對話框標題 | `TitleContent` 內 `MudText Typo="Typo.h6"` | 佐證層，in-scope 6/6 | `Components/Claude/ClaudeRemoveAccountDialog.razor:2`；`Components/Codex/ResetCreditDialog.razor:2` |
| 說明文字 | `Typo.body2` 加 `Class="mud-text-secondary"`，in-scope 共 20 處；提示與停用原因為 `Typo.caption` 加 `mud-text-secondary`，共 11 處；橫幅標籤為 `Typo.overline` 加 `mud-text-secondary`，共 2 處 | 佐證層，in-scope | `Pages/ClaudePage.razor:15,51,188,206` |
| 額度條與明細清單字級 | 數值 `1.125rem`（`strong`）；等級標籤 `0.75rem`；明細清單 `0.875rem`；重置券列 `0.875rem`，補充說明 `0.75rem`；頭像字 `1.05rem`、字重 `600` | 權威層 | `wwwroot/css/app.css:163-164,249,257,320,443,466` |

### 圓角與陰影

| 用途類 | 值 | 層級與次數 | 代表位置 |
| --- | --- | --- | --- |
| 卡片內嵌區塊圓角 | `8px` | 權威層，2 處 | `wwwroot/css/app.css:230,372` |
| 膠囊與圓形 | 等級標籤 `999px`；頭像與品牌標記 `50%` | 權威層 | `wwwroot/css/app.css:256,162,177` |
| 鍵盤焦點外框圓角 | `4px`，外框 `2px solid var(--mud-palette-primary)` | 權威層 | `wwwroot/css/app.css:413-417` |
| 帳號卡片 hover 陰影與過場 | `box-shadow: 0 2px 10px rgba(0, 0, 0, 0.08)`；`transition` 為 `120ms ease-in-out` | 權威層 | `wwwroot/css/app.css:92,95-97` |
| 側邊與頂部分色邊 | 帳號卡片左側 4px、身分橫幅左側 4px、Dashboard 服務卡頂部 4px | 權威層 | `wwwroot/css/app.css:91,334,534` |

### 元件契約

契約掃描範圍為 `Components/**/*.razor` 與 `wwwroot/`，搜尋 `MudDatePicker`、`MudTimePicker`、`MudDateRangePicker`、`<input`、`type="date"`、`type="time"`、`type="datetime-local"`、`<select`、`MudSelect`、`MudAutocomplete`，結果如下。

| 類型 | 名稱 | 來源路徑 | 代表使用點 | 註冊或初始化方式 | 必要 CSS／語系等資源 | 顯示格式 | 綁定值格式 | 空值語意 | 證據位置 | 判定狀態 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 日期 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 已查 `Components/**/*.razor` 與 `wwwroot/` 全部檔案，無相關元件或原生 input | 未偵測到 |
| 時間 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 同上 | 未偵測到 |
| 日期時間 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 未偵測到 | 同上；日期時間僅作為唯讀文字，格式化由 `TaiwanTimeUtils.Format` 與 `QuotaUpdatedAtFormatter.Format` 產生（`Components/TaiwanTimeUtils.cs`、`Components/Shared/QuotaUpdatedAtFormatter.cs`，未展開讀取其內容） | 未偵測到 |
| 下拉選單 | `MudSelect` 搭配 `MudSelectItem` | `Components/Pages/SettingsPage.razor` | `SettingsPage.razor:22-26`（主題）、`:27-30`、`:36-41`、`:50-53`、`:60-67`、`:74-83`，共 8 組，全部位於設定頁；Claude 與 Codex 頁無下拉選單 | `Program.cs:112` 的 `services.AddMudServices()`；`Components/App.razor:6-9` 的 `MudThemeProvider`、`MudPopoverProvider`、`MudDialogProvider`、`MudSnackbarProvider` | `wwwroot/index.html:15` 的 `MudBlazor.min.css`、`:20` 的 `MudBlazor.min.js` | 項目文字取自 `MudSelectItem` 內容，如「跟隨系統」「1 分鐘」（`SettingsPage.razor:23,37`） | 以泛型 `T` 標明，如 `AppThemeMode?`、`bool`、`TimeSpan?`、`int`（`SettingsPage.razor:22,27,36,78`） | 未偵測到（`MudSelect` 未使用 `Clearable`；唯一的 `Clearable` 在 `UpdateSettings.razor:15`，屬 `MudTextField`） | `SettingsPage.razor:22-30,36-41`；`Program.cs:112` | 已確認 |

## 常用模式範例

所有骨架為專案原始碼逐行引用，僅調整縮排。`.razor` 本身就是視圖，保留元件參數與繫結運算式。引用數取自 `Components/**/*.razor` 對該 class 的檔案數（app-wide，括號為 in-scope）。多個頁面的實作不同時並列保留，不合併。

### 頁面標題、卡片容器與空狀態

| 項目 | 內容 |
| --- | --- |
| 用途 | 每個管理頁的頂部標題與說明、卡片式內容區、無資料時的空狀態、清單區標題列。 |
| 來源 | `wwwroot/css/app.css:26-42,77-87` |
| 引用 | `content-card` 10 檔（in-scope 5）；`page-stack` 5 檔（2）；`page-heading` 3 檔（2）；`empty-state` 3 檔（2）；`account-list-heading` 2 檔（2）；代表位置 `Pages/ClaudePage.razor:12-16,131-141` |

**HTML 骨架**

頁面根與標題（`Pages/ClaudePage.razor:12-16`）

```razor
<MudStack Spacing="4" Class="page-stack">
    <header class="page-heading">
        <MudText Typo="Typo.h4">Claude 帳號</MudText>
        <MudText Typo="Typo.body2" Class="mud-text-secondary">切換 Claude Desktop 登入帳號，切換時同步 Code 分頁的 Session 清單，並查詢各帳號額度。</MudText>
    </header>
```

空狀態卡（`Pages/ClaudePage.razor:131-136`）

```razor
<MudPaper Elevation="0" Outlined="true" Class="content-card empty-state">
    <MudText Typo="Typo.h6">尚未保存 Claude Desktop 帳號</MudText>
    <MudText Typo="Typo.body2" Class="mud-text-secondary">
        請先在 Claude Desktop 登入，再保存目前帳號。
    </MudText>
</MudPaper>
```

清單標題列（`Pages/ClaudePage.razor:138-141`）

```razor
<div class="account-list-heading">
    <MudText Typo="Typo.h6">已保存帳號</MudText>
    <MudChip T="string" Color="Color.Default" Variant="Variant.Text" Size="Size.Small">@pageState.Profiles.Count 個</MudChip>
</div>
```

**CSS 規則**

`wwwroot/css/app.css:26-42`

```css
.page-container {
  padding-block: 1.5rem;
}

.page-stack {
  width: 100%;
}

.content-card {
  display: grid;
  gap: 1rem;
  padding: 1.25rem;
}

.empty-state {
  align-content: start;
}
```

`wwwroot/css/app.css:77-87`

```css
.page-heading {
  display: grid;
  gap: 0.25rem;
}

.account-list-heading {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  margin-block-end: -0.5rem;
}
```

### 帳號卡片（account-card）

| 項目 | 內容 |
| --- | --- |
| 用途 | Claude 與 Codex 頁每個已保存帳號的卡片：頭像、名稱、狀態標記與 chip、排序與展開圖示按鈕，目前使用中的帳號左側加 4px 主色邊。 |
| 來源 | `wwwroot/css/app.css:89-140,695-707` |
| 引用 | `account-card` 2 檔（2）；`account-card-heading` 3 檔（2）；`account-card-title` 2 檔（2）；`account-card-actions` 2 檔（2）；代表位置 `Components/Claude/ClaudeAccountCard.razor:3-44`；Codex 對照 `Components/Codex/CodexAccountCard.razor:5-47` |

**HTML 骨架**

Claude 版（`Components/Claude/ClaudeAccountCard.razor:3-44`）

```razor
<MudPaper Elevation="0" Outlined="true" Class="@CardClass" data-provider="claude">
    <div class="account-card-summary">
        <div class="account-card-heading">
            <AccountAvatar DisplayName="@DisplayName" Provider="claude" />
            <div class="account-card-identity">
                <div class="account-card-title">
                    <MudText Typo="Typo.h6">@DisplayName</MudText>
                    @if (IsCurrentDesktopProfile) {
                        <MudChip T="string" Color="Color.Success" Variant="Variant.Text" Size="Size.Small">目前 Desktop 帳號</MudChip>
                    }
                    @if (IsSelectedForSwitch) {
                        <MudChip T="string" Color="Color.Primary" Variant="Variant.Text" Size="Size.Small">切換目標</MudChip>
                    }
                </div>
                <MudText Typo="Typo.body2" Class="mud-text-secondary">身分：@MaskedIdentity</MudText>
            </div>
            <div class="account-card-actions">
                @if (!string.IsNullOrWhiteSpace(IdentityStatusText)) {
                    <MudChip T="string" Color="@IdentityStatusColor" Variant="Variant.Outlined" Size="Size.Small">@IdentityStatusText</MudChip>
                }
                @if (!string.IsNullOrWhiteSpace(QuotaStatusText)) {
                    <MudChip T="string" Color="@QuotaStatusColor" Variant="Variant.Outlined" Size="Size.Small">額度：@QuotaStatusText</MudChip>
                }
                <MudIconButton Icon="@Icons.Material.Filled.ArrowUpward"
                               Color="Color.Default"
                               Disabled="@(!CanMoveUp || !CanEditCatalog || IsBusy)"
                               title="@(CanMoveUp ? "上移帳號" : "目前已是第一個帳號，無法上移。")"
                               aria-label="@($"上移 {DisplayName}")"
                               OnClick="MoveUpAsync" />
                <MudIconButton Icon="@Icons.Material.Filled.ArrowDownward"
                               Color="Color.Default"
                               Disabled="@(!CanMoveDown || !CanEditCatalog || IsBusy)"
                               title="@(CanMoveDown ? "下移帳號" : "目前已是最後一個帳號，無法下移。")"
                               aria-label="@($"下移 {DisplayName}")"
                               OnClick="MoveDownAsync" />
                <MudIconButton Icon="@ExpandIcon"
                               Color="Color.Default"
                               aria-expanded="@(expanded ? "true" : "false")"
                               aria-label="@(expanded ? $"收合 {DisplayName} 詳細資料" : $"展開 {DisplayName} 詳細資料")"
                               OnClick="ToggleExpanded" />
            </div>
        </div>
```

Codex 版標題列（`Components/Codex/CodexAccountCard.razor:5-47`），與 Claude 版的差異在於右側動作區含 `MudIconButton` 刷新（`:35-40`），Claude 版的查詢改放在主要動作列

```razor
<MudPaper Elevation="0" Outlined="true" Class="@CardClass" data-provider="codex">
    <div class="account-card-summary">
        <div class="account-card-heading">
            <AccountAvatar DisplayName="@DisplayName" Provider="codex" />
            <div class="account-card-identity">
                <div class="account-card-title">
                    <MudText Typo="Typo.h6">@DisplayName</MudText>
                    @if (IsLocallyMatched) {
                        <MudChip T="string" Color="Color.Success" Variant="Variant.Text" Size="Size.Small">目前 Desktop 使用中</MudChip>
                    }
                </div>
                <MudText Typo="Typo.body2" Class="mud-text-secondary">身分：@Account.MaskedIdentity</MudText>
            </div>
            <div class="account-card-actions">
                @if (Quota?.Snapshot?.LastSuccessfulSnapshot?.IsFreePlan == true) {
                    <MudChip T="string" Color="Color.Default" Variant="Variant.Outlined" Size="Size.Small">免費方案</MudChip>
                }
                <MudChip T="string" Color="@StatusColor" Variant="Variant.Outlined" Size="Size.Small">@StatusText</MudChip>
                <MudIconButton Icon="@Icons.Material.Filled.ArrowUpward"
                               Color="Color.Default"
                               Disabled="@(!CanMoveUp || Busy)"
                               title="@MoveUpTitle"
                               aria-label="@MoveUpAriaLabel"
                               OnClick="MoveUpAsync" />
                <MudIconButton Icon="@Icons.Material.Filled.ArrowDownward"
                               Color="Color.Default"
                               Disabled="@(!CanMoveDown || Busy)"
                               title="@MoveDownTitle"
                               aria-label="@MoveDownAriaLabel"
                               OnClick="MoveDownAsync" />
                <MudIconButton Icon="@Icons.Material.Filled.Refresh"
                               Color="Color.Primary"
                               Disabled="@(!CanRefresh)"
                               title="@RefreshTitle"
                               aria-label="@RefreshTitle"
                               OnClick="RefreshAsync" />
                <MudIconButton Icon="@ExpandIcon"
                               Color="Color.Default"
                               aria-expanded="@(expanded ? "true" : "false")"
                               aria-label="@(expanded ? $"收合 {DisplayName} 詳細資料" : $"展開 {DisplayName} 詳細資料")"
                               OnClick="ToggleExpanded" />
            </div>
        </div>
```

**CSS 規則**

`wwwroot/css/app.css:89-140`

```css
.account-card {
  position: relative;
  border-inline-start: 4px solid transparent !important;
  transition: border-color 120ms ease-in-out, box-shadow 120ms ease-in-out;
}

.account-card:hover {
  box-shadow: 0 2px 10px rgba(0, 0, 0, 0.08);
}

.account-card.is-current {
  border-inline-start-color: var(--mud-palette-primary) !important;
  background-color: var(--mud-palette-background);
}

.account-card-summary,
.account-card-details {
  display: grid;
  gap: 1rem;
}

.account-card-details {
  padding-block-start: 1rem;
  border-block-start: 1px dashed var(--mud-palette-divider);
}

.account-card-heading {
  display: flex;
  align-items: center;
  gap: 0.75rem;
}

.account-card-identity {
  flex: 1 1 auto;
  min-width: 0;
  overflow-wrap: anywhere;
}

.account-card-title {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 0.25rem 0.5rem;
}

.account-card-actions {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  flex-wrap: wrap;
  gap: 0.25rem;
}
```

`wwwroot/css/app.css:695-707`

```css
@media (max-width: 640px) {
  .account-card-heading {
    flex-wrap: wrap;
  }

  .account-card-actions {
    width: 100%;
  }

  .account-primary-actions > .mud-button-root {
    flex: 1 1 auto;
  }
}
```

### 卡片動作列（主要動作、別名編輯、移除）

| 項目 | 內容 |
| --- | --- |
| 用途 | 卡片摘要底部的主要動作列（查詢額度、切換）；展開後的別名編輯列與危險操作列。 |
| 來源 | `wwwroot/css/app.css:275-308` |
| 引用 | `account-primary-actions` 2 檔（2）；`account-alias-row` 2 檔（2）；`account-danger-row` 2 檔（2）；`account-disabled-reason` 2 檔（2）；代表位置 `Components/Claude/ClaudeAccountCard.razor:79-96,122-143` |

**HTML 骨架**

主要動作列（`Components/Claude/ClaudeAccountCard.razor:79-96`）

```razor
<div class="account-primary-actions">
    @if (!string.IsNullOrWhiteSpace(SwitchDisabledReason)) {
        <MudText Typo="Typo.caption" Class="mud-text-secondary account-disabled-reason">@SwitchDisabledReason</MudText>
    }
    <MudButton Variant="Variant.Text"
               StartIcon="@Icons.Material.Filled.Refresh"
               Disabled="@(IsBusy || !CanRefreshQuota)"
               OnClick="RefreshQuotaAsync">
        @(IsQuotaLoading ? "正在查詢…" : "查詢額度")
    </MudButton>
    <MudButton Color="Color.Primary"
               Variant="Variant.Filled"
               StartIcon="@Icons.Material.Filled.SwapHoriz"
               Disabled="@(IsBusy || !CanRequestSwitch)"
               OnClick="RequestSwitchAsync">
        @(IsSelectedForSwitch ? "檢視切換內容" : "切換至此帳號")
    </MudButton>
</div>
```

別名與移除（`Components/Claude/ClaudeAccountCard.razor:122-143`）

```razor
<div class="account-alias-row">
    <MudTextField T="string"
                  Label="帳號別名"
                  MaxLength="80"
                  Value="@aliasDraft"
                  ValueChanged="SetAliasDraft"
                  Immediate="true"
                  Disabled="@(IsBusy || !CanEditCatalog)" />
    <MudButton Color="Color.Primary" Variant="Variant.Filled" Disabled="@(IsBusy || !CanEditCatalog)" OnClick="SaveAliasAsync">保存別名</MudButton>
</div>
<div class="account-danger-row">
    @if (!CanEditCatalog && !string.IsNullOrWhiteSpace(CatalogDisabledReason)) {
        <MudText Typo="Typo.caption" Class="mud-text-secondary">@CatalogDisabledReason</MudText>
    }
    <MudButton Color="Color.Error"
               Variant="Variant.Text"
               StartIcon="@Icons.Material.Outlined.DeleteOutline"
               Disabled="@(IsBusy || !CanEditCatalog)"
               OnClick="RemoveAsync">
        移除此帳號
    </MudButton>
</div>
```

**CSS 規則**

`wwwroot/css/app.css:275-308`

```css
.account-primary-actions {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  flex-wrap: wrap;
  gap: 0.5rem;
}

.account-disabled-reason {
  flex: 1 1 12rem;
}

.account-alias-row {
  display: flex;
  align-items: flex-end;
  flex-wrap: wrap;
  gap: 0.75rem;
}

.account-alias-row > .mud-input-control {
  flex: 1 1 16rem;
}

.account-danger-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 0.5rem;
}

.account-danger-row > .mud-button-root {
  margin-inline-start: auto;
}
```

### 身分橫幅（identity-banner）

| 項目 | 內容 |
| --- | --- |
| 用途 | 頁面頂部呈現目前 Desktop 登入身分、程序狀態與重新讀取，下方可含辨識明細與提示。 |
| 來源 | `wwwroot/css/app.css:333-383` |
| 引用 | `identity-banner` 2 檔（2）；`identity-banner-heading` 2 檔（2）；`identity-banner-actions` 2 檔（2）；`identity-banner-capture` 1 檔（1，僅 Codex）；代表位置 `Pages/ClaudePage.razor:46-70`；Codex 對照 `Pages/CodexPage.razor:112-149` |

**HTML 骨架**

Claude 版（`Pages/ClaudePage.razor:46-70`）

```razor
<MudPaper Elevation="0" Outlined="true" Class="content-card identity-banner claude-current-identity" data-provider="claude">
    <MudStack Spacing="2">
        <div class="identity-banner-heading">
            <MudIcon Icon="@Icons.Material.Outlined.DesktopWindows" Class="identity-banner-icon" />
            <div class="identity-banner-text">
                <MudText Typo="Typo.overline" Class="mud-text-secondary">目前 Claude Desktop 身分</MudText>
                <MudText Typo="Typo.h6">
                    @(pageState.CurrentIdentity.MatchedProfile is ClaudeAccountProfile matchedProfile
                        ? GetProfileDisplayName(matchedProfile)
                        : string.IsNullOrWhiteSpace(pageState.CurrentIdentity.MaskedEmail) ? "未知" : pageState.CurrentIdentity.MaskedEmail)
                </MudText>
            </div>
            <div class="identity-banner-actions">
                <MudChip T="string" Color="@IdentityStatusColor(pageState.CurrentIdentity.Status)" Variant="Variant.Outlined" Size="Size.Small">
                    @IdentityStatusText(pageState.CurrentIdentity.Status)
                </MudChip>
                <MudChip T="string" Color="Color.Default" Variant="Variant.Outlined" Size="Size.Small">
                    程序：@ProcessStatusText(pageState.ProcessStatus)
                </MudChip>
                <MudButton Variant="Variant.Text" StartIcon="@Icons.Material.Filled.Refresh" Disabled="@(isBusy || !hasLoadedPage)" OnClick="ReloadCurrentIdentityAsync">
                    @(isBusy && activeAction == PageAction.Reload ? "正在讀取…" : "重新讀取身分")
                </MudButton>
            </div>
        </div>
        <MudText Typo="Typo.body2">@(pageState.CurrentIdentity.Message ?? IdentityStatusMessage(pageState.CurrentIdentity.Status))</MudText>
```

Codex 版含保存列（`Pages/CodexPage.razor:112-149`）

```razor
<MudPaper Elevation="0" Outlined="true" Class="content-card identity-banner codex-local-identity-banner" data-provider="codex">
    <div class="identity-banner-heading">
        <MudIcon Icon="@Icons.Material.Outlined.DesktopWindows" Class="identity-banner-icon" />
        <div class="identity-banner-text">
            <MudText Typo="Typo.overline" Class="mud-text-secondary">本機登入資料與 Codex Desktop 程序</MudText>
            <MudText Typo="Typo.h6">
                @(string.IsNullOrWhiteSpace(LocalIdentitySnapshot.MaskedIdentity) ? "身分未知" : LocalIdentitySnapshot.MaskedIdentity)
            </MudText>
        </div>
        <div class="identity-banner-actions">
            <MudChip T="string" Color="Color.Default" Variant="Variant.Outlined" Size="Size.Small">
                Codex Desktop：@DesktopProcessStatusText
            </MudChip>
            <MudButton Variant="Variant.Text" StartIcon="@Icons.Material.Filled.Refresh" Disabled="@IsReadingIdentity" OnClick="ReadLocalIdentityAsync">
                @(IsReadingIdentity ? "正在讀取…" : "重新讀取")
            </MudButton>
        </div>
    </div>
    @if (IsReadingIdentity) {
        <MudProgressLinear Indeterminate="true" Color="Color.Primary" />
    }
    <MudText Typo="Typo.body2">@GetLocalIdentityMessage(LocalIdentitySnapshot.Status)</MudText>
    @if (LocalIdentitySnapshot.Status == CodexLocalIdentityStatus.Matched) {
        <div class="identity-banner-capture">
            <MudText Typo="Typo.body2" Class="mud-text-secondary">
                @(HasDesktopSnapshot(LocalIdentitySnapshot.MatchedProfileAccountId)
                    ? "已保存此帳號的 Desktop 登入；重新保存會以目前登入覆蓋。"
                    : "保存此帳號的 Desktop 登入後，就能從其他帳號一鍵切回這個帳號。")
            </MudText>
            <MudButton Color="Color.Primary"
                       Variant="Variant.Filled"
                       StartIcon="@Icons.Material.Outlined.Save"
                       Disabled="@(isSubmitting || desktopState?.RecoveryRequired == true)"
                       OnClick="CaptureDesktopLoginAsync">
                @(isSubmitting && desktopAction == DesktopAction.Capture ? "正在保存…" : "保存目前 Desktop 登入")
            </MudButton>
        </div>
    }
```

**CSS 規則**

`wwwroot/css/app.css:333-383`

```css
.identity-banner {
  border-inline-start: 4px solid var(--mud-palette-primary) !important;
}

.identity-banner[data-provider="codex"] {
  border-inline-start-color: var(--mud-palette-text-primary) !important;
}

.identity-banner-heading {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 0.75rem;
}

.identity-banner-icon {
  color: var(--mud-palette-text-secondary);
}

.identity-banner-text {
  flex: 1 1 12rem;
  min-width: 0;
  overflow-wrap: anywhere;
}

.identity-banner-actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 0.5rem;
}

.identity-banner-capture {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 0.5rem 1rem;
  padding: 0.75rem;
  border-radius: 8px;
  background-color: var(--mud-palette-background);
}

.identity-banner-details summary,
.reset-credit-details summary {
  display: flex;
  min-height: 44px;
  align-items: center;
  cursor: pointer;
  color: var(--mud-palette-text-secondary);
}
```

### 新增帳號卡（add-account-card）

| 項目 | 內容 |
| --- | --- |
| 用途 | 頁面底部以虛線框承載新增或保存帳號的別名輸入與主要按鈕。 |
| 來源 | `wwwroot/css/app.css:471-473` |
| 引用 | `add-account-card` 2 檔（2）；代表位置 `Pages/ClaudePage.razor:186-208`；Codex 對照 `Pages/CodexPage.razor:211-222` |

**HTML 骨架**

Claude 版（`Pages/ClaudePage.razor:186-208`），含停用原因 `caption`

```razor
<MudPaper Elevation="0" Outlined="true" Class="content-card add-account-card">
    <MudText Typo="Typo.h6">保存目前 Desktop 帳號</MudText>
    <MudText Typo="Typo.body2" Class="mud-text-secondary">
        在 Claude Desktop 登入要加入的帳號並正常結束程式，再保存目前帳號。
    </MudText>
    <MudTextField T="string"
                  Label="帳號別名（選填）"
                  Value="@newAlias"
                  ValueChanged="SetNewAlias"
                  Disabled="@(!CanCaptureCurrentProfile)" />
    <div>
        <MudButton Color="Color.Primary"
                   Variant="Variant.Filled"
                   StartIcon="@Icons.Material.Filled.Add"
                   Disabled="@(!CanCaptureCurrentProfile)"
                   OnClick="CaptureCurrentProfileAsync">
            @(isBusy && activeAction == PageAction.Capture ? "正在保存…" : "保存目前 Desktop 帳號")
        </MudButton>
    </div>
    @if (!CanCaptureCurrentProfile && !string.IsNullOrWhiteSpace(CaptureDisabledReason)) {
        <MudText Typo="Typo.caption" Class="mud-text-secondary">@CaptureDisabledReason</MudText>
    }
</MudPaper>
```

Codex 版（`Pages/CodexPage.razor:211-222`），無停用原因

```razor
<MudPaper Elevation="0" Outlined="true" Class="content-card add-account-card">
    <MudText Typo="Typo.h6">加入額度帳號</MudText>
    <MudText Typo="Typo.body2" Class="mud-text-secondary">
        登入會在瀏覽器完成。
    </MudText>
    <MudTextField T="string" Label="帳號別名（選填）" Value="newAlias" ValueChanged="SetNewAlias" Disabled="isAdding || isSubmitting" />
    <div>
        <MudButton Color="Color.Primary" Variant="Variant.Filled" StartIcon="@Icons.Material.Filled.Add" Disabled="isAdding || isSubmitting" OnClick="AddAccountAsync">
            @(isAdding ? "正在加入…" : "加入額度帳號")
        </MudButton>
    </div>
</MudPaper>
```

**CSS 規則**

`wwwroot/css/app.css:471-473`

```css
.add-account-card {
  border-style: dashed !important;
}
```

### 頁面訊息區（sticky feedback region）與狀態提示

| 項目 | 內容 |
| --- | --- |
| 用途 | 頁面頂部固定的訊息區，容納 `MudAlert` 的錯誤、警告與操作結果，部分含重試按鈕。 |
| 來源 | `wwwroot/css/app.css:475-489` |
| 引用 | `claude-feedback-region` 1 檔、`codex-feedback-region` 1 檔，兩者共用同一組規則；代表位置 `Pages/ClaudePage.razor:17-31`；Codex 對照 `Pages/CodexPage.razor:17-73` |

**HTML 骨架**

Claude 版（`Pages/ClaudePage.razor:17-31`）

```razor
@if (!string.IsNullOrWhiteSpace(pageError) || !string.IsNullOrWhiteSpace(operationMessage)) {
    <div class="claude-feedback-region" role="region" aria-label="Claude 頁面訊息">
        @if (!string.IsNullOrWhiteSpace(pageError)) {
            <MudAlert Severity="Severity.Error" Variant="Variant.Outlined">
                <MudStack Row="true" AlignItems="AlignItems.Center" Justify="Justify.SpaceBetween" Spacing="2">
                    <MudText Typo="Typo.body2">@pageError</MudText>
                    <MudButton Color="Color.Error" Variant="Variant.Text" Disabled="@isBusy" OnClick="RetryLoadAsync">重新載入</MudButton>
                </MudStack>
            </MudAlert>
        }
        @if (!string.IsNullOrWhiteSpace(operationMessage)) {
            <MudAlert Severity="@operationSeverity" Variant="Variant.Outlined">@operationMessage</MudAlert>
        }
    </div>
}
```

Codex 版前段（`Pages/CodexPage.razor:17-39`）

```razor
@if (HasFeedback) {
    <div class="codex-feedback-region" role="region" aria-label="Codex 頁面訊息">
        @if (SettingsState.CatalogError is not null) {
            <MudAlert Severity="Severity.Error" Variant="Variant.Outlined">
                @SettingsState.CatalogError
                <MudButton Color="Color.Error" Variant="Variant.Text" Disabled="@isSubmitting" OnClick="RetryCatalogAsync">重試讀取</MudButton>
            </MudAlert>
        }

        @if (operationError is not null) {
            <MudAlert Severity="Severity.Error" Variant="Variant.Outlined">@operationError</MudAlert>
        }

        @if (desktopState?.RecoveryRequired == true) {
            <MudAlert Severity="Severity.Error" Variant="Variant.Outlined">
                <MudStack Row="true" AlignItems="AlignItems.Center" Justify="Justify.SpaceBetween" Spacing="2" Wrap="Wrap.Wrap">
                    <MudText Typo="Typo.body2">偵測到未完成的 Codex Desktop 切換。請完全結束 Codex Desktop 後還原切換前的登入；還原前無法再次切換。</MudText>
                    <MudButton Color="Color.Error" Variant="Variant.Text" Disabled="@isSubmitting" OnClick="RecoverDesktopAsync">
                        @(isSubmitting && desktopAction == DesktopAction.Recover ? "正在還原…" : "還原 Desktop 登入")
                    </MudButton>
                </MudStack>
            </MudAlert>
        }
```

**CSS 規則**

`wwwroot/css/app.css:475-489`

```css
.codex-feedback-region,
.claude-feedback-region {
  position: sticky;
  top: 4rem;
  z-index: 5;
  display: grid;
  gap: 0.75rem;
  background-color: var(--mud-palette-background);
  padding-block: 0.25rem;
}

.codex-feedback-region:empty,
.claude-feedback-region:empty {
  display: none;
}
```

### 對話框外殼（aam-dialog）

| 項目 | 內容 |
| --- | --- |
| 用途 | 確認移除、確認切換與登入流程的 `MudDialog`，統一標題分隔線、內容上內距與動作區內距。 |
| 來源 | `wwwroot/css/app.css:142-153,491-495` |
| 引用 | `aam-dialog-title` 6 檔（6）；`aam-dialog-content` 6 檔（6）；`aam-dialog-actions` 5 檔（5）；代表位置 `Components/Claude/ClaudeRemoveAccountDialog.razor:1-29`；對照 `Components/Codex/CodexLoginDialog.razor:1-32` |

**HTML 骨架**

移除確認（`Components/Claude/ClaudeRemoveAccountDialog.razor:1-29`）

```razor
<MudDialog Visible="@Visible" VisibleChanged="VisibleChanged" Options="@DialogOptions" Class="claude-remove-account-dialog" ActionsClass="aam-dialog-actions" TitleClass="aam-dialog-title" ContentClass="aam-dialog-content">
    <TitleContent><MudText Typo="Typo.h6">確認移除 Claude 帳號</MudText></TitleContent>
    <DialogContent>
        <MudStack Spacing="2">
            @if (Profile is not null) {
                <MudText Typo="Typo.subtitle1">@(string.IsNullOrWhiteSpace(Profile.Alias) ? Profile.MaskedEmail : Profile.Alias)</MudText>
                <MudText Typo="Typo.body2" Class="mud-text-secondary">身分：@Profile.MaskedEmail</MudText>
                <MudAlert Severity="Severity.Warning" Variant="Variant.Outlined">
                    確認後會移除此帳號在本工具保存的登入資料，之後無法再切換到這個帳號，需重新登入並保存。Claude Desktop 目前的登入狀態與 Code Session 不受影響。
                </MudAlert>
            }
        </MudStack>
    </DialogContent>
    <DialogActions>
        <MudButton Color="Color.Error" Variant="Variant.Text" Disabled="@Busy" OnClick="ConfirmAsync">
            @(Busy ? "正在移除…" : "確認移除")
        </MudButton>
        <MudButton Variant="Variant.Text" Disabled="@Busy" OnClick="CancelAsync">取消</MudButton>
    </DialogActions>
</MudDialog>

@code {
    private static readonly DialogOptions DialogOptions = new() {
        CloseButton = false,
        CloseOnEscapeKey = true,
        BackdropClick = false,
        MaxWidth = MaxWidth.Small,
        FullWidth = true
    };
```

流程中視窗（`Components/Codex/CodexLoginDialog.razor:1-32`）

```razor
<MudDialog Visible="@Visible" VisibleChanged="VisibleChanged" Options="@DialogOptions" ActionsClass="aam-dialog-actions" TitleClass="aam-dialog-title" ContentClass="aam-dialog-content">
    <TitleContent><MudText Typo="Typo.h6">連結 Codex 額度帳號</MudText></TitleContent>
    <DialogContent>
        <MudStack Spacing="3">
            <MudText Typo="Typo.body2">
                請在瀏覽器完成 Codex 登入。
            </MudText>
            <MudProgressLinear Indeterminate="true" Color="Color.Primary" />
        </MudStack>
    </DialogContent>
    <DialogActions>
        <MudButton Color="Color.Error" Variant="Variant.Text" OnClick="CancelAsync">取消登入</MudButton>
    </DialogActions>
</MudDialog>

@code {
    [Parameter]
    public bool Visible { get; set; }

    [Parameter]
    public EventCallback<bool> VisibleChanged { get; set; }

    [Parameter]
    public EventCallback OnCancel { get; set; }

    private static readonly DialogOptions DialogOptions = new() {
        CloseButton = false,
        CloseOnEscapeKey = false,
        BackdropClick = false,
        MaxWidth = MaxWidth.Small,
        FullWidth = true
    };
```

**CSS 規則**

`wwwroot/css/app.css:142-153`

```css
.mud-dialog-actions.aam-dialog-actions {
  padding-inline: 1.5rem;
  padding-bottom: 1.5rem;
}

.mud-dialog .mud-dialog-title.aam-dialog-title {
  border-block-end: 1px solid var(--mud-palette-divider);
}

.mud-dialog .mud-dialog-content.aam-dialog-content {
  padding-block-start: 1rem;
}
```

`wwwroot/css/app.css:491-495`

```css
.codex-remove-account-dialog .mud-dialog-content,
.claude-remove-account-dialog .mud-dialog-content {
  max-height: 60vh;
  overflow-y: auto;
}
```

### 明細清單（account-detail-list）

| 項目 | 內容 |
| --- | --- |
| 用途 | 以 `<dl>` 呈現的標籤與值成對清單，用於辨識明細、卡片展開明細與對話框摘要。 |
| 來源 | `wwwroot/css/app.css:310-331` |
| 引用 | `account-detail-list` 4 檔（4）；代表位置 `Pages/ClaudePage.razor:71-95`；`Components/Claude/ClaudeAccountCard.razor:100-120` |

**HTML 骨架**

`Pages/ClaudePage.razor:71-95`

```razor
<details class="identity-banner-details">
    <summary>辨識明細</summary>
    <dl class="account-detail-list">
        <div>
            <dt>身分</dt>
            <dd>@(string.IsNullOrWhiteSpace(pageState.CurrentIdentity.MaskedEmail) ? "未知" : pageState.CurrentIdentity.MaskedEmail)</dd>
        </div>
        @if (!string.IsNullOrWhiteSpace(pageState.CurrentIdentity.AccountUuid)) {
            <div>
                <dt>Account UUID</dt>
                <dd>@FormatIdentifier(pageState.CurrentIdentity.AccountUuid)</dd>
            </div>
        }
        @if (!string.IsNullOrWhiteSpace(pageState.CurrentIdentity.OrganizationUuid)) {
            <div>
                <dt>Organization UUID</dt>
                <dd>@FormatIdentifier(pageState.CurrentIdentity.OrganizationUuid)</dd>
            </div>
        }
        <div>
            <dt>最近驗證時間</dt>
            <dd>@FormatDateTime(pageState.CurrentIdentity.VerifiedAtUtc)</dd>
        </div>
    </dl>
</details>
```

**CSS 規則**

`wwwroot/css/app.css:310-331`

```css
.account-detail-list {
  display: grid;
  gap: 0.375rem;
  margin: 0;
}

.account-detail-list > div {
  display: grid;
  grid-template-columns: minmax(7rem, auto) minmax(0, 1fr);
  gap: 0.75rem;
  font-size: 0.875rem;
}

.account-detail-list dt {
  color: var(--mud-palette-text-secondary);
}

.account-detail-list dd {
  min-width: 0;
  margin: 0;
  overflow-wrap: anywhere;
}
```

### 額度條與額度格線（quota-bar）

| 項目 | 內容 |
| --- | --- |
| 用途 | 卡片內以格線排列的剩餘額度條，含標籤、等級標籤、百分比與重設時間。 |
| 來源 | `wwwroot/css/app.css:219-273` |
| 引用 | `quota-bar` 1 檔（1，`Shared/QuotaBar.razor`，由 Claude 與 Codex 卡片共用）；`account-quota-grid` 3 檔（2）；代表位置 `Components/Shared/QuotaBar.razor:1-18`；`Components/Claude/ClaudeAccountCard.razor:51-59` |

**HTML 骨架**

`Components/Shared/QuotaBar.razor:1-18`

```razor
<div class="quota-bar" data-level="@LevelKey" aria-label="@AccessibleName">
    <div class="quota-bar-heading">
        <MudText Typo="Typo.subtitle2">@Label</MudText>
        <span class="quota-bar-value">
            <span class="quota-bar-level">@QuotaLevel.TextForRemaining(RemainingPercent)</span>
            <strong>@FormatPercent(RemainingPercent)% 剩餘</strong>
        </span>
    </div>
    <MudProgressLinear Value="@RemainingPercent"
                       Color="@QuotaLevel.ForRemaining(RemainingPercent)"
                       Rounded="true"
                       Size="Size.Medium" />
    @if (IsFull) {
        <MudText Typo="Typo.caption" Class="mud-text-secondary">額度充足</MudText>
    } else if (!string.IsNullOrWhiteSpace(ResetText)) {
        <MudText Typo="Typo.caption" Class="mud-text-secondary">重設：@ResetText</MudText>
    }
</div>
```

格線與呼叫（`Components/Claude/ClaudeAccountCard.razor:51-59`）

```razor
@if (QuotaWindows.Count > 0) {
    <div class="account-quota-grid">
        @foreach (ClaudeQuotaSnapshot.Window window in QuotaWindows) {
            <QuotaBar Label="@GetWindowLabel(window)"
                      RemainingPercent="@GetRemainingPercent(window)"
                      ResetText="@(FormatResetTime(window.ResetsAtUtc) ?? "未知")" />
        }
    </div>
}
```

**CSS 規則**

`wwwroot/css/app.css:219-273`

```css
.account-quota-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 14rem), 1fr));
  gap: 0.75rem 1.5rem;
}

.quota-bar {
  display: grid;
  gap: 0.375rem;
  min-width: 0;
  padding: 0.75rem;
  border-radius: 8px;
  background-color: var(--mud-palette-background);
}

.quota-bar-heading {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 0.5rem;
}

.quota-bar-value {
  display: inline-flex;
  align-items: baseline;
  gap: 0.5rem;
  white-space: nowrap;
}

.quota-bar-value strong {
  font-size: 1.125rem;
  font-variant-numeric: tabular-nums;
}

.quota-bar-level {
  padding: 0 0.4rem;
  border-radius: 999px;
  font-size: 0.75rem;
  line-height: 1.4;
}

.quota-bar[data-level="healthy"] .quota-bar-level {
  color: var(--mud-palette-success);
  border: 1px solid var(--mud-palette-success);
}

.quota-bar[data-level="low"] .quota-bar-level {
  color: var(--mud-palette-warning);
  border: 1px solid var(--mud-palette-warning);
}

.quota-bar[data-level="critical"] .quota-bar-level {
  color: var(--mud-palette-error);
  border: 1px solid var(--mud-palette-error);
}
```

### 進行中狀態卡

| 項目 | 內容 |
| --- | --- |
| 用途 | 流程執行中以卡片說明目前動作並顯示不定量進度條，是 Claude 頁既有的流程進行中呈現。 |
| 來源 | 沿用 `content-card`，沒有專屬 class 與 CSS 規則 |
| 引用 | 頁面層卡片版本 1 處（`Pages/ClaudePage.razor:121-128`）；視窗與卡片內的同類進度呈現見「待決策項」D6；代表位置 `Pages/ClaudePage.razor:121-128` |

三種寫法的文字與進度條順序不同，並列保留，是否統一見 D6。

**HTML 骨架**

頁面層（`Pages/ClaudePage.razor:121-128`）

```razor
@if (isBusy) {
    <MudPaper Elevation="0" Outlined="true" Class="content-card">
        <MudStack Spacing="2">
            <MudText Typo="Typo.body2">@ActiveActionText</MudText>
            <MudProgressLinear Indeterminate="true" Color="Color.Primary" />
        </MudStack>
    </MudPaper>
}
```

視窗內（`Components/Claude/ClaudeSwitchConfirmationDialog.razor:55-58`）

```razor
@if (IsSubmitting) {
    <MudProgressLinear Indeterminate="true" Color="Color.Primary" />
    <MudText Typo="Typo.body2" Class="mud-text-secondary">@(ProgressMessage ?? "正在執行切換與 Session 同步…")</MudText>
}
```

視窗內（`Components/Codex/CodexLoginDialog.razor:4-9`）

```razor
<MudStack Spacing="3">
    <MudText Typo="Typo.body2">
        請在瀏覽器完成 Codex 登入。
    </MudText>
    <MudProgressLinear Indeterminate="true" Color="Color.Primary" />
</MudStack>
```

**CSS 規則**

沿用 `.content-card`（`wwwroot/css/app.css:34-38`）

```css
.content-card {
  display: grid;
  gap: 1rem;
  padding: 1.25rem;
}
```

### 操作模式

三種操作模式在 Claude 與 Codex 頁並列，來源矛盾處列入「待決策項」。

#### 新增與編輯

| 面向 | Claude 頁 | Codex 頁 |
| --- | --- | --- |
| 新增的呈現 | 頁面底部 `add-account-card` 內聯，別名輸入加 `Variant.Filled` `Color.Primary` 按鈕與 `Icons.Material.Filled.Add`，流程中顯示頁面層進行中狀態卡 | 同樣的 `add-account-card`，另在流程中開啟 `CodexLoginDialog` |
| 代表位置 | `Pages/ClaudePage.razor:186-208,121-128` | `Pages/CodexPage.razor:211-222,225,389-420` |
| 編輯（別名） | 展開卡片後 `account-alias-row`，`MudTextField` 加 `保存別名` 的 Filled Primary 按鈕 | 相同結構 |
| 編輯的代表位置 | `Components/Claude/ClaudeAccountCard.razor:122-131` | `Components/Codex/CodexAccountCard.razor:134-137` |
| 無法操作原因 | 以 `Typo.caption` 加 `mud-text-secondary` 顯示於按鈕下方（`Pages/ClaudePage.razor:205-207`） | 無對應文字 |

#### 刪除確認

| 面向 | Claude 頁 | Codex 頁 |
| --- | --- | --- |
| 觸發位置 | 展開後危險列，`Color.Error` `Variant.Text` 加 `Icons.Material.Outlined.DeleteOutline`，文字「移除此帳號」（`Components/Claude/ClaudeAccountCard.razor:132-143`） | 同（`Components/Codex/CodexAccountCard.razor:138-140`） |
| 確認視窗 | `ClaudeRemoveAccountDialog`，h6 標題、subtitle1 名稱、body2 身分、`Severity.Warning` Outlined 說明、「確認移除」Error Text 加「取消」Text（`Components/Claude/ClaudeRemoveAccountDialog.razor:1-20`） | `CodexRemoveAccountDialog`，結構相同（`Components/Codex/CodexRemoveAccountDialog.razor:1-20`） |
| 結果回饋 | 頁面訊息區 `MudAlert`（`Pages/ClaudePage.razor:28,1011-1013`） | `Snackbar.Add` 成功訊息（`Pages/CodexPage.razor:578`） |

#### 查詢（額度）

| 面向 | Claude 頁 | Codex 頁 | Antigravity 頁（app-wide 對照） |
| --- | --- | --- | --- |
| 觸發元件 | 卡片主要動作列的 `Variant.Text` 按鈕加 `Icons.Material.Filled.Refresh`，文字「查詢額度」（`ClaudeAccountCard.razor:83-88`） | 卡片右側動作區的 `MudIconButton`，`Icons.Material.Filled.Refresh`，`Color.Primary`（`CodexAccountCard.razor:35-40`） | 頁首 `Variant.Outlined` `Color.Primary` 按鈕加 Refresh 圖示，文字「刷新額度」（`AgyPage.razor:24-30`） |
| 進行中呈現 | 卡片內進度條加說明（`ClaudeAccountCard.razor:46-49`）與頁面層進行中狀態卡（`ClaudePage.razor:121-128`） | 卡片內進度條加說明（`CodexAccountCard.razor:96-98`） | 按鈕文字改為「正在刷新…」（`AgyPage.razor:29`） |
| 結果呈現 | 卡片內 `Dense` 的 `MudAlert`（`ClaudeAccountCard.razor:73-74`）與頁面訊息區（`ClaudePage.razor:496-500`） | 成功用 Snackbar（`CodexPage.razor:469`），錯誤用頁面訊息區 Alert 加 Error Text 重試鈕（`CodexPage.razor:41-53`） | 成功用 Snackbar（`AgyPage.razor:124`） |

## 待決策項

每列保留全部候選值，不擇一。

| 編號 | 用途類 | 候選值 | 出現次數 | 代表位置 | 未自動擇一的原因 |
| --- | --- | --- | --- | --- | --- |
| D1 | 對話框內的取消與中止按鈕 | `Variant.Text` 無色 4；無任何屬性 1；`Color.Error` `Variant.Text`（「取消登入」）1 | 4 / 1 / 1（共 6） | `ClaudeRemoveAccountDialog.razor:18`、`ClaudeSwitchConfirmationDialog.razor:79`、`CodexRemoveAccountDialog.razor:18`、`CodexSwitchConfirmationDialog.razor:31`；`ResetCreditDialog.razor:19`；`CodexLoginDialog.razor:12` | 主導值 4/6 為 67%，未達 70%。`CodexLoginDialog` 的按鈕中止進行中的登入流程，語意與關閉視窗不同，兩種理解都可成立，故列為候選而非排除 |
| D2 | 對話框非破壞性確認按鈕 | `Variant.Filled` 加 `Color.Primary` 2；僅 `Color.Primary`、未設 Variant 1 | 2 / 1（共 3） | `ClaudeSwitchConfirmationDialog.razor:76`、`CodexSwitchConfirmationDialog.razor:28`；`ResetCreditDialog.razor:18` | 主導值 2/3 為 67%，未達 70% |
| D3 | Warning 類 Alert 內的動作按鈕 | `Variant.Filled` 加 `Color.Primary`；`Variant.Text` 無色 | 1 / 1（共 2） | `Pages/ClaudePage.razor:112`；`Pages/CodexPage.razor:58` | 樣本不足；同為 Alert 內動作鈕的 Error 類為 `Color.Error` `Variant.Text` 7/7，已列入「已統一慣例」的色彩表 |
| D4 | 對話框 `CloseOnEscapeKey` | `true`；`false`；未設定 | 4 / 1 / 1（共 6） | `ClaudeRemoveAccountDialog.razor:25`、`ClaudeSwitchConfirmationDialog.razor:152`、`CodexRemoveAccountDialog.razor:43`、`CodexSwitchConfirmationDialog.razor:38`；`CodexLoginDialog.razor:28`；`ResetCreditDialog.razor:24` | 主導值 4/6 為 67%，未達 70%；未設定者的實際行為取決於 MudBlazor 預設，基準不填推定值 |
| D5 | 對話框內容區 `MudStack` 間距 | `Spacing="2"`；`Spacing="3"` | 4 / 2（共 6） | `ClaudeRemoveAccountDialog.razor:4`、`CodexRemoveAccountDialog.razor:4`、`CodexSwitchConfirmationDialog.razor:4`、`ResetCreditDialog.razor:4`；`ClaudeSwitchConfirmationDialog.razor:4`、`CodexLoginDialog.razor:4` | 主導值 4/6 為 67%，未達 70% |
| D6 | 進行中狀態區塊中說明文字與進度條的順序 | 進度條在前、文字在後；文字在前、進度條在後；標題、進度條、文字 | 6 / 2 / 1（共 9） | 進度條在前：`ClaudePage.razor:43-44`、`ClaudeAccountCard.razor:47-48`、`ClaudeSwitchConfirmationDialog.razor:56-57`、`CodexAccountCard.razor:97-98`、`CodexPage.razor:88-89`、`CodexPage.razor:131-133`；文字在前：`ClaudePage.razor:124-125`、`CodexLoginDialog.razor:5-8`；標題夾中間：`ClaudePage.razor:36-38` | 主導值 6/9 為 67%，未達 70%；此項選擇適用於所有進行中狀態區塊 |
| D7 | 額度查詢的觸發元件 | 卡片內 `Variant.Text` 文字按鈕；卡片右側 `MudIconButton` `Color.Primary`；頁首 `Variant.Outlined` `Color.Primary` 按鈕 | 1 / 1 / 1（共 3，Claude、Codex、Antigravity） | `ClaudeAccountCard.razor:83-88`；`CodexAccountCard.razor:35-40`；`AgyPage.razor:24-30` | 三頁各一種寫法，無主導值；Claude 與 Codex 卡片結構相近但觸發元件不同 |
| D8 | 操作成功的回饋位置 | 頁面訊息區 `MudAlert`（severity 為 Success）；`Snackbar.Add` | Claude 頁 0 次 Snackbar、成功訊息經 `operationMessage`；Codex 頁 7 次 Snackbar；Antigravity 頁 1 次；設定頁 3 次 | Claude：`ClaudePage.razor:28,475,1013`；Codex：`CodexPage.razor:403,449,469,525,578,722,788`；Agy：`AgyPage.razor:124`；設定：`SettingsPage.razor:151-156` | 兩種機制並存，且依頁面分流；`MudSnackbarProvider` 已在 `App.razor:9` 註冊，Claude 頁未使用 |
| D9 | 額度狀態為 Fresh 時訊息 Alert 的 severity | `Severity.Success`；`Severity.Info`（落入預設分支） | 1 / 2（共 3） | `Pages/ClaudePage.razor:794`；`Pages/CodexPage.razor:878-883`；`Pages/AgyPage.razor:172-179` | Claude 明確對映 Success，Codex 與 Antigravity 走預設 Info；主導值 2/3 為 67%，未達 70% |
| D10 | Alert 內動作按鈕的排版方式 | 按鈕直接放在 Alert 內；`MudStack Row` 加 `SpaceBetween`；`MudStack` 直排 `Spacing="2"` | 4 / 3 / 2（共 9） | 直接放：`CodexPage.razor:22,58,66,68`；Row：`ClaudePage.razor:21`、`CodexPage.razor:32,45`；直排：`ClaudePage.razor:99,110` | 主導值 4/9 為 44%，未達 70% |
| D11 | 新增帳號時的流程視窗與停用原因 | Claude 頁：無視窗，頁面層進行中狀態卡，按鈕下有停用原因 `caption`；Codex 頁：開啟 `CodexLoginDialog`，無停用原因，並另在身分橫幅提供保存目前登入的按鈕 | 各 1（兩頁） | `ClaudePage.razor:121-128,186-208`；`CodexPage.razor:134-148,211-225` | 兩頁新增流程的結構不同，無法判定哪一種是專案慣例 |
| D12 | 卡片內額度訊息 Alert 的密度 | `Dense="true"` | 1（共 1，其餘 19 個 Alert 未設） | `ClaudeAccountCard.razor:74` | 樣本不足；Codex 的對應訊息位於頁面訊息區，沒有同位置樣本 |

## 未偵測到的面向

| 面向 | 已查範圍 | 結果 |
| --- | --- | --- |
| 日期、時間、日期時間元件 | `Components/**/*.razor`、`wwwroot/**` | 未偵測到，見「元件契約」 |
| 各 Typo 層級的實際字級與字重 | `Components/App.razor:35-130`（僅設定 `FontFamily`）、`wwwroot/css/app.css` | 專案未覆寫 MudBlazor 的字級與行高，實際像素值由 MudBlazor 套件決定，不在專案原始碼內，基準不填 |
| 狀態色（success、warning、error、info）的色碼 | `Components/App.razor:46-76` | `MudTheme` 未設定這四種色碼，數值由 MudBlazor 預設決定，不在專案原始碼內 |
| `MudPaper Outlined` 的邊框顏色與寬度 | `Components/App.razor`、`wwwroot/css/app.css` | 專案未覆寫，來源為 MudBlazor CSS |
| 行內 `style` 屬性與 `<style>` 區塊 | `Components/**/*.razor`、`wwwroot/index.html` | 0 處 |
| `*.razor.css` 範圍樣式 | `src/AiAccountManager.Desktop` | 0 檔 |
| 對話框 `CloseOnEscapeKey` 未設定時的行為 | `Components/Codex/ResetCreditDialog.razor:24` | 該檔未設定，值取自 MudBlazor 預設，基準不填 |
| Snackbar 的位置、時長與樣式設定 | `Components/App.razor:9`、`Program.cs:112` | `MudSnackbarProvider` 無參數，`AddMudServices()` 無設定委派，使用 MudBlazor 預設 |

## 引用方式

- 消費者只讀不寫本檔，不修改專案原始檔。
- 「常用模式範例」中的 HTML 骨架與 CSS 規則可整段複用，內容為專案原始碼的逐行引用；Blazor 元件參數依 `.razor` 原樣保留。
- 待決策項的內部候選與正式採用依 `uiux`「基準輸入與確認狀態」，確認狀態由協調者管理，本檔不替使用者選定答案。
- 靜態樣本頁完整路徑：`C:\Workspace\Demo\AiAccountManager\.local\ai-sessions\style-baselines\ui-component-sample.html`。
- 元件選用須核對「元件契約」的名稱、啟動資源與值語意。下拉選單為 `MudSelect`，需 `AddMudServices()`、`MudThemeProvider`、`MudPopoverProvider` 與 `MudBlazor.min.css`、`MudBlazor.min.js`。
- 樣本頁的調色盤變數由 `App.razor:46-61` 的淺色 Palette 宣告於樣本頁內的標示區塊，變數名稱沿用 MudThemeProvider 的 `--mud-palette-*` 命名；success、warning、error、info 在原始碼中沒有色碼，樣本頁不宣告，依賴這四種色的外觀記為「靜態樣本無法重現」。
- 靜態樣本無法重現的項目：所有 MudBlazor 元件（`MudButton`、`MudIconButton`、`MudChip`、`MudAlert`、`MudPaper` 的外框、`MudProgressLinear`、`MudTextField`、`MudSelect`、`MudDialog`、`MudText` 的 Typo 字級）。其樣式來自 `_content/MudBlazor/MudBlazor.min.css`，該檔為 NuGet 套件的靜態資產，本機沒有可相對引用的副本，樣本頁以標示區塊與原始 razor 片段代替，並不重建 MudBlazor 的 CSS。
