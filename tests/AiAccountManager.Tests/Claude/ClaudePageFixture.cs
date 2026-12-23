using System.Net;
using System.Reflection;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Claude;
using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop.Components.Claude;
using CloudyWing.AiAccountManager.Desktop.Components.Pages;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace CloudyWing.AiAccountManager.Tests.Claude;

/// <summary>
/// 以實際的 Claude 服務渲染可移除與重新加入的 Claude 帳號頁，模擬離開頁面與 WebView 重建。
/// </summary>
/// <remarks>
/// 起始狀態為 Claude Desktop 執行中並登入帳號 A，另保存帳號 B。
/// </remarks>
internal sealed class ClaudePageFixture : IAsyncDisposable {
    public static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly ServiceProvider services;
    private readonly HtmlRenderer renderer;
    private readonly HtmlRootComponent root;

    private ClaudePageFixture(ServiceProvider services, HtmlRenderer renderer, HtmlRootComponent root) {
        this.services = services;
        this.renderer = renderer;
        this.root = root;
    }

    public required ClaudeAccountProfile ProfileB { get; init; }

    public required ClaudeTestAccountRepository Repository { get; init; }

    public required ClaudeTestProfileStore ProfileStore { get; init; }

    public required ClaudeTestProcessController Process { get; init; }

    public required BusyCoordinator Coordinator { get; init; }

    public required ClaudeOperationGate Gate { get; init; }

    public ClaudeAddAccountDialog AddAccountDialog => services.GetRequiredService<PageActivator>().AddAccountDialog!;

    public ClaudePage Page => services.GetRequiredService<PageActivator>().Page!;

    public static async Task<ClaudePageFixture> CreateAsync() {
        ClaudeAccountProfile profileA = ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-a", "org-a", alias: "Alpha");
        ClaudeAccountProfile profileB = ClaudeTestData.CreateProfile(Guid.NewGuid(), "account-b", "org-b", alias: "Beta");
        ClaudeAccountProfile.DesktopSnapshot snapshotA = ClaudeTestData.CreateSnapshot("account-a", "token-a");
        ClaudeAccountProfile.DesktopSnapshot snapshotB = ClaudeTestData.CreateSnapshot("account-b", "token-b");
        ClaudeTestAccountRepository repository = new(profileA, profileB);
        repository.AddSnapshot(profileA.ProfileId, snapshotA);
        repository.AddSnapshot(profileB.ProfileId, snapshotB);
        ClaudeTestProfileStore profileStore = new() {
            CurrentSnapshot = snapshotA,
            CurrentCandidates = [new("token-a", "oauth:tokenCacheV2")]
        };
        profileStore.SetCandidates(snapshotA, "token-a");
        profileStore.SetCandidates(snapshotB, "token-b");
        ClaudeTestOAuthClient oauth = new();
        oauth.ProfileResults["token-a"] = ClaudeTestData.VerifiedProfile("account-a", "org-a");
        oauth.ProfileResults["token-b"] = ClaudeTestData.VerifiedProfile("account-b", "org-b");
        ClaudeTestInstallationLocator locator = new();
        ClaudeTestProcessController process = new();
        ClaudeTestFingerprinter fingerprinter = new();
        ClaudeTestClock clock = new();
        ClaudeTestSessionEndingState sessionEnding = new();
        BusyCoordinator coordinator = new();
        ClaudeOperationGate gate = new(coordinator);
        ClaudeAccountService accounts = new(
            repository, locator, process, profileStore, oauth, fingerprinter, gate, clock
        );

        ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddMudServices()
            .AddSingleton<PageActivator>()
            .AddSingleton<IComponentActivator>(provider => provider.GetRequiredService<PageActivator>())
            .AddSingleton<IJSRuntime, InertJsRuntime>()
            .AddSingleton<NavigationManager, FixedNavigationManager>()
            .AddSingleton(accounts)
            .AddSingleton(new ClaudeAddAccountService(
                repository, locator, process, profileStore, oauth, fingerprinter, accounts, gate, clock, sessionEnding
            ))
            .AddSingleton(new ClaudeDesktopSwitchService(
                repository, locator, profileStore, process, oauth, fingerprinter, null, gate, clock, sessionEnding
            ))
            .AddSingleton(new ClaudeQuotaService(
                repository, profileStore, oauth, new ClaudeTestQuotaRepository(), gate, clock
            ))
            .AddSingleton(new SettingsService(
                new FakeSettingsRepository(AppSettings.Defaults),
                new FakeAccountCatalogRepository()
            ))
            .BuildServiceProvider();
        HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());
        HtmlRootComponent root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<PageHost>());
        return new(services, renderer, root) {
            ProfileB = profileB,
            Repository = repository,
            ProfileStore = profileStore,
            Process = process,
            Coordinator = coordinator,
            Gate = gate
        };
    }

    /// <summary>
    /// 移除目前的頁面，由 renderer 釋放元件。
    /// </summary>
    public Task LeavePageAsync() => SetPageShownAsync(false);

    /// <summary>
    /// 加入新的頁面，不等待頁面載入完成。
    /// </summary>
    public Task EnterPageAsync() => SetPageShownAsync(true);

    private Task SetPageShownAsync(bool isShown) {
        PageHost host = services.GetRequiredService<PageActivator>().Host!;
        return renderer.Dispatcher.InvokeAsync(() => host.SetShown(isShown));
    }

    /// <summary>
    /// 比照按鈕事件呼叫頁面的處理方法。
    /// </summary>
    /// <param name="page">目標頁面。</param>
    /// <param name="methodName">處理方法名稱。</param>
    /// <param name="arguments">處理方法的引數。</param>
    /// <returns>處理方法完成時結束的作業。</returns>
    public Task InvokeAsync(ClaudePage page, string methodName, params object?[] arguments) {
        MethodInfo method = typeof(ClaudePage).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        EventCallback callback = new(page, (Func<Task>)(() => (Task)method.Invoke(page, arguments)!));
        return renderer.Dispatcher.InvokeAsync(() => callback.InvokeAsync());
    }

    public async Task<string> GetHtmlAsync() {
        return WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
    }

    public async Task<string> WaitForHtmlAsync(Func<string, bool> condition) {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
        string html = await GetHtmlAsync();
        while (!condition(html)) {
            if (DateTimeOffset.UtcNow >= deadline) {
                throw new TimeoutException("頁面沒有進入預期的狀態。");
            }

            await Task.Delay(10);
            html = await GetHtmlAsync();
        }

        return html;
    }

    public async ValueTask DisposeAsync() {
        await renderer.DisposeAsync();
        await services.DisposeAsync();
    }

    private sealed class PageHost : ComponentBase {
        private bool isShown = true;

        public void SetShown(bool value) {
            isShown = value;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) {
            if (isShown) {
                builder.OpenComponent<ClaudePage>(0);
                builder.CloseComponent();
            }
        }
    }

    private sealed class PageActivator(IServiceProvider services) : IComponentActivator {
        public PageHost? Host { get; private set; }

        public ClaudePage? Page { get; private set; }

        public ClaudeAddAccountDialog? AddAccountDialog { get; private set; }

        public IComponent CreateInstance(Type componentType) {
            IComponent component = (IComponent)ActivatorUtilities.CreateInstance(services, componentType);
            Host = component as PageHost ?? Host;
            Page = component as ClaudePage ?? Page;
            AddAccountDialog = component as ClaudeAddAccountDialog ?? AddAccountDialog;
            return component;
        }
    }

    private sealed class InertJsRuntime : IJSRuntime {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args
        ) => ValueTask.FromResult(default(TValue)!);
    }

    private sealed class FixedNavigationManager : NavigationManager {
        public FixedNavigationManager() {
            Initialize("http://localhost/", "http://localhost/claude");
        }
    }
}
