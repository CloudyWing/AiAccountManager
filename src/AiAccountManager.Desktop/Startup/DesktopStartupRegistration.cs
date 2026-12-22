using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace CloudyWing.AiAccountManager.Desktop.Startup;

/// <summary>
/// 管理目前使用者的開機啟動項目。啟用與停用交給套件，原始字串的讀取與還原由本類別處理。
/// </summary>
/// <remarks>
/// 套件只提供啟動項的狀態，無法把值還原成先前的命令字串，因此設定保存失敗時的還原必須自行讀寫原始值。
/// </remarks>
public sealed class DesktopStartupRegistration : SettingsService.IStartupRegistration {
    /// <summary>開機啟動時不顯示主視窗的命令列參數。</summary>
    public const string StartMinimizedArgument = "--start-minimized";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string valueName;
    private readonly Func<string?> readValue;
    private readonly Action<string?> restoreValue;
    private readonly Func<StartupRegistrationOptions, bool, bool> apply;

    /// <summary>
    /// 建立操作目前使用者登錄的啟動項介面。
    /// </summary>
    /// <param name="valueName">Run 機碼中的值名稱。</param>
    /// <param name="logger">套件寫入登錄的記錄器；寫入失敗時記下原因，未傳入時不記錄。</param>
    public DesktopStartupRegistration(string valueName, ILogger<StartupRegistration>? logger = null)
        : this(
            valueName,
            () => ReadRunValue(valueName),
            value => WriteRunValue(valueName, value),
            (options, enabled) => Apply(options, enabled, logger)
        ) {
    }

    /// <summary>
    /// 以指定的存取方式建立啟動項介面，使測試不需要寫入真實登錄。
    /// </summary>
    /// <param name="valueName">Run 機碼中的值名稱。</param>
    /// <param name="readValue">讀取原始值。</param>
    /// <param name="restoreValue">寫回原始值；null 表示移除。</param>
    /// <param name="apply">依選項啟用（<see langword="true"/>）或停用啟動項，回傳是否成功。</param>
    public DesktopStartupRegistration(
        string valueName,
        Func<string?> readValue,
        Action<string?> restoreValue,
        Func<StartupRegistrationOptions, bool, bool> apply
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        ArgumentNullException.ThrowIfNull(readValue);
        ArgumentNullException.ThrowIfNull(restoreValue);
        ArgumentNullException.ThrowIfNull(apply);
        this.valueName = valueName;
        this.readValue = readValue;
        this.restoreValue = restoreValue;
        this.apply = apply;
    }

    /// <inheritdoc/>
    public string? Read() => readValue();

    /// <inheritdoc/>
    public void SetEnabled(bool enabled, bool startMinimized) {
        // 套件的啟用方法不接受參數，命令列由選項決定，因此每次依目前設定建立新的選項。
        StartupRegistrationOptions options = new() {
            ValueName = valueName,
            Arguments = startMinimized ? [StartMinimizedArgument] : []
        };
        if (!apply(options, enabled)) {
            throw new InvalidOperationException("無法更新 Windows 開機啟動項目。");
        }
    }

    /// <inheritdoc/>
    public void Restore(string? value) => restoreValue(value);

    private static bool Apply(StartupRegistrationOptions options, bool enabled, ILogger<StartupRegistration>? logger) {
        StartupRegistration registration = new(options, logger);
        return enabled ? registration.TryEnable() : registration.TryDisable();
    }

    private static string? ReadRunValue(string valueName) {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return key?.GetValue(valueName) as string;
    }

    private static void WriteRunValue(string valueName, string? value) {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (value is null) {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        } else {
            key.SetValue(valueName, value, RegistryValueKind.String);
        }
    }
}
