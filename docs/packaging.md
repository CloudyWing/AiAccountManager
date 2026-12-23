# Windows 建置與封裝

## 工具與版本

- Windows x64
- .NET SDK 10.0.403（global.json）
- WebView2 Evergreen Runtime 由安裝器處理，啟動時仍會檢查。
- Velopack CLI（vpk）1.2.161，以 dotnet local tool 宣告於 .config\dotnet-tools.json
- Codex app-server rust-v0.162.1 官方 Windows x64 ZIP

封裝前需取得已核對來源的 app-server ZIP。Velopack CLI 由封裝腳本執行 `dotnet tool restore` 取得。不要將認證資料或本機 feed 憑證放入 repository。

## 建置與測試

在 PowerShell 設定 dotnet 環境，並在同一個 shell 執行：

    $env:NUGET_PACKAGES = Join-Path $env:LOCALAPPDATA 'AiAccountManager\NuGet'
    $env:DOTNET_CLI_HOME = Join-Path (Get-Location).Path '.local\dotnet-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_NOLOGO = '1'

    dotnet restore .\AiAccountManager.slnx
    dotnet build .\AiAccountManager.slnx -c Release --no-restore
    dotnet test .\tests\AiAccountManager.Tests\AiAccountManager.Tests.csproj -c Release --no-build --no-restore

Release build 使用專案設定的 win-x64 與 self-contained 屬性，供 packaging script 的 dotnet publish --no-build --no-restore 重用。

## 封裝

預設 cache 相對路徑：

- .local\cache\codex-app-server\rust-v0.162.1\codex-app-server-x86_64-pc-windows-msvc.exe.zip

未提供 `-VpkToolPath` 時，腳本執行 `dotnet tool restore --tool-manifest .config\dotnet-tools.json`，再以 `dotnet tool run vpk` 封裝。若 cache 位於其他位置，或要改用指定的 vpk.exe，透過參數指定，不修改腳本中的機器路徑：

    pwsh -NoProfile -File .\scripts\package-windows.ps1 -Version <version> -AppServerZipPath .\.local\cache\codex-app-server\rust-v0.162.1\codex-app-server-x86_64-pc-windows-msvc.exe.zip

在隔離 worktree 執行時也可將來源 cache/tool 路徑傳入：

    pwsh -NoProfile -File .\scripts\package-windows.ps1 -Version <version> -AppServerZipPath <verified-app-server-zip> -VpkToolPath <vpk-1.2.161-executable> -NugetPackagesPath <nuget-package-cache>

腳本先核對 app-server ZIP 的 SHA-256，再以 Velopack 封裝 win-x64 安裝檔，產物包含 `ai-account-manager-win-Setup.exe`、.nupkg、releases.win.json 與記錄各檔 SHA-256 的 release-artifacts.json，套件內含第三方 notices。全部驗證通過後才替換 `artifacts\releases` 與 `outputs\first-release`，驗證失敗時兩個目錄維持原樣。

版本說明取自 CHANGELOG.md 的 `## v<版本>` 段落，有新版時，使用者會在設定頁看到該內容。沒有該段落時腳本輸出警告，仍完成不含版本說明的封裝。

腳本以 `--skipVeloAppCheck` 呼叫 `vpk pack`，因為 Velopack 的啟動處理由 CloudyWing.DesktopKit 執行，主程式沒有直接呼叫，vpk 的檢查不適用。

腳本會把 dotnet/vpk 的 command、UTC 起訖時間、exit code、stdout 與 stderr 分別記錄於 artifacts\package-logs。它不執行 Setup.exe，也不連線 feed 或發布套件。

## WinGet manifest

完成封裝後，從 release 產物產生四份 manifest：

```powershell
pwsh -NoProfile -File .\scripts\New-WinGetManifest.ps1 -Version <version>
winget validate --manifest .\artifacts\winget\<version>
```

產生器核對 `release-artifacts.json` 與 Setup.exe 的 SHA-256，輸出至 `artifacts\winget\<version>`。CI 將 manifest 保存為 `winget-manifest` artifact。

推送正式版 tag 時，release workflow 的 `winget-submit` job 在 GitHub Release 公開後，呼叫 `CloudyWing/devops-templates` 的 `reusable-winget-submit.yml@v1`，將該 artifact 以 PR 提交至 `microsoft/winget-pkgs`。版號含 `-` 的預發布版本，以及 winget-pkgs 已有同版本 open PR 時會跳過。提交使用 repo secret `WINGET_TOKEN`，值為具 `public_repo` 與 `workflow` 權限的 classic PAT。提交前會先同步 fork，上游更動 `.github/workflows` 時，缺少 `workflow` 權限會使同步失敗。

## 更新 feed

UpdateFeedUrl 預設使用 GitHub Releases 網址 `https://github.com/CloudyWing/AiAccountManager/releases/latest/download`。使用者可在設定頁的「自訂更新來源」指定絕對 HTTPS feed 覆寫預設網址。

程式啟動時與每 24 小時檢查更新，可在設定頁關閉自動檢查。下載由使用者按下才開始；已下載的更新由使用者按下「套用並重新啟動」才套用，啟動與結束程式時都不自動套用。

套用更新時會暫停 Codex 額度排程，並等待進行中的帳號與額度作業完成，這段期間新的作業會排隊等候。等待超過 30 秒會取消套用並恢復排程。產品安裝目錄為 %LOCALAPPDATA%\ai-account-manager\current；使用者資料獨立保存於 %LOCALAPPDATA%\AiAccountManager\data。
