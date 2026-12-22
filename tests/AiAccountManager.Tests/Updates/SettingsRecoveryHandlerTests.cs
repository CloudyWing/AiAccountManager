using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.DesktopKit.MudBlazor;
using CloudyWing.DesktopKit.Updates;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Updates;

/// <summary>
/// 啟動時設定讀取失敗、之後重新載入成功時，主題、自動檢查偏好與更新檢查的同步。
/// </summary>
[TestFixture]
public sealed class SettingsRecoveryHandlerTests {
    [Test]
    public async Task Retry_AfterStartupLoadFailure_SynchronizesPreferencesFromFile() {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck: false);
        SettingsRecoveryHandler handler = Handler(harness);
        bool enabledBefore = harness.Updates.IsAutoCheckEnabled;
        int savesBefore = harness.Repository.SaveCount;

        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        await handler.Synchronization;

        using (Assert.EnterMultipleScope()) {
            Assert.That(enabledBefore, Is.True);
            Assert.That(harness.Updates.IsAutoCheckEnabled, Is.False);
            Assert.That(Theme(harness).Mode, Is.EqualTo(ThemeMode.Dark));
            Assert.That(harness.Settings.Settings?.AutoCheckUpdates, Is.False);
            Assert.That(harness.Settings.Settings?.ThemeMode, Is.EqualTo(AppThemeMode.Dark));
            Assert.That(harness.Repository.SaveCount - savesBefore, Is.LessThanOrEqualTo(2));
        }
    }

    [Test]
    public async Task ThemeChange_WhileUnloaded_KeepsChosenThemeAndSynchronizesAutoCheck() {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck: false);
        SettingsRecoveryHandler handler = Handler(harness);

        await Theme(harness).SetModeAsync(ThemeMode.Light);
        await handler.Synchronization;

        using (Assert.EnterMultipleScope()) {
            Assert.That(Theme(harness).Mode, Is.EqualTo(ThemeMode.Light));
            Assert.That(harness.Settings.Settings?.ThemeMode, Is.EqualTo(AppThemeMode.Light));
            Assert.That(harness.Updates.IsAutoCheckEnabled, Is.False);
            Assert.That(harness.Settings.Settings?.AutoCheckUpdates, Is.False);
        }
    }

    [Test]
    public async Task AutoCheckChange_WhileUnloaded_KeepsChosenValueAndSynchronizesTheme() {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck: true);
        SettingsRecoveryHandler handler = Handler(harness);

        await harness.Updates.SetAutoCheckEnabledAsync(false);
        await handler.Synchronization;

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Updates.IsAutoCheckEnabled, Is.False);
            Assert.That(harness.Settings.Settings?.AutoCheckUpdates, Is.False);
            Assert.That(Theme(harness).Mode, Is.EqualTo(ThemeMode.Dark));
        }
    }

    [Test]
    public async Task AutoCheckChange_DuringReload_IsNotOverwritten() {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck: true);
        SettingsRecoveryHandler handler = Handler(harness);
        TaskCompletionSource loadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Repository.LoadGate = loadGate;
        Task reload = harness.Settings.RetryLoadAsync(CancellationToken.None);

        Task change = harness.Updates.SetAutoCheckEnabledAsync(false);
        loadGate.SetResult();
        await Task.WhenAll(reload, change);
        await handler.Synchronization;

        using (Assert.EnterMultipleScope()) {
            Assert.That(harness.Updates.IsAutoCheckEnabled, Is.False);
            Assert.That(harness.Settings.Settings?.AutoCheckUpdates, Is.False);
        }
    }

    [TestCase(true, 1)]
    [TestCase(false, 0)]
    public async Task Retry_AfterStartupCheckFailed_ChecksOnlyWhenAutoCheckEnabled(bool autoCheck, int checks) {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck);
        SettingsRecoveryHandler handler = Handler(harness);
        harness.Updates.Start();
        await UpdateHarness.WaitUntilAsync(() => harness.Updates.State.Phase == UpdatePhase.Failed, "啟動時檢查失敗");

        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        await handler.Synchronization;

        Assert.That(harness.Engine.CheckCount, Is.EqualTo(checks));
    }

    [Test]
    public async Task Retry_WithoutEarlierFailedCheck_DoesNotCheck() {
        await using UpdateHarness harness = await CreateUnloadedAsync(autoCheck: true);
        SettingsRecoveryHandler handler = Handler(harness);

        await harness.Settings.RetryLoadAsync(CancellationToken.None);
        await handler.Synchronization;

        Assert.That(harness.Engine.CheckCount, Is.Zero);
    }

    private static async Task<UpdateHarness> CreateUnloadedAsync(bool autoCheck) {
        UpdateHarness harness = await UpdateHarness.CreateAsync(autoCheck: autoCheck, initialize: false);
        await harness.WriteStoredSettingsAsync(current => current with { ThemeMode = AppThemeMode.Dark });
        harness.Repository.FailLoad = true;
        await harness.Settings.InitializeAsync(CancellationToken.None);
        harness.Repository.FailLoad = false;
        return harness;
    }

    private static SettingsRecoveryHandler Handler(UpdateHarness harness) {
        // 與實際啟動相同，在偏好仍為預設值時建立更新服務、主題服務與同步物件。
        _ = harness.Updates;
        _ = Theme(harness);
        return harness.Services.GetRequiredService<SettingsRecoveryHandler>();
    }

    private static ThemeService Theme(UpdateHarness harness) => harness.Services.GetRequiredService<ThemeService>();
}
