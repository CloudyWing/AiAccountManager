using System.Windows;
using System.Windows.Controls;
using CloudyWing.DesktopKit.Hosting;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 還原主視窗並前往指定頁面，先後順序由 <see cref="MainWindowNavigator" /> 決定。
/// </summary>
public sealed class MainWindowPresenter : IMainWindowPresenter {
    private const string NavigationFailureMessage = "無法開啟指定的頁面，請開啟視窗後從左側選單前往。";

    private Window? window;
    private MainWindowNavigator? navigator;
    private volatile bool isVisible;
    private int latestOpening;
    private int activeOpening;

    /// <inheritdoc/>
    public bool IsVisible => isVisible || Volatile.Read(ref activeOpening) != 0;

    /// <summary>
    /// 接上套件建立的主視窗。必須在主視窗第一次顯示之前於 UI 執行緒呼叫。
    /// </summary>
    /// <param name="app">已建立主視窗的桌面程式。</param>
    /// <exception cref="InvalidOperationException">主視窗尚未建立時。</exception>
    public void Attach(DesktopApp app) {
        ArgumentNullException.ThrowIfNull(app);
        window = app.MainWindow ?? throw new InvalidOperationException("主視窗尚未建立。");
        isVisible = window.IsVisible;
        navigator = new MainWindowNavigator(new WindowTarget(app, window), TimeProvider.System);
        bool hasBeenVisible = isVisible;
        window.IsVisibleChanged += (_, e) => {
            isVisible = e.NewValue is true;
            // 視窗已有實際狀態，之後只是在確認頁面，此時再縮到系統匣不應仍視為顯示中。
            Volatile.Write(ref activeOpening, 0);
            if (!isVisible) {
                return;
            }

            if (hasBeenVisible) {
                navigator.OnWindowRestored();
            }

            hasBeenVisible = true;
        };
    }

    /// <inheritdoc/>
    public void Open(string route) {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        if (window is null) {
            return;
        }

        // 視窗要等頁面換好才顯示，這段期間已視為顯示中。
        int opening = Interlocked.Increment(ref latestOpening);
        Volatile.Write(ref activeOpening, opening);
        window.Dispatcher.BeginInvoke(new Action(async () => {
            try {
                await navigator!.OpenAsync(route);
            } finally {
                Interlocked.CompareExchange(ref activeOpening, 0, opening);
            }
        }));
    }

    private sealed class WindowTarget : IMainWindowNavigationTarget {
        private readonly DesktopApp app;
        private readonly Window window;
        private bool hasBeenVisible;

        public WindowTarget(DesktopApp app, Window window) {
            this.app = app;
            this.window = window;
            hasBeenVisible = window.IsVisible;
            window.IsVisibleChanged += (_, e) => hasBeenVisible |= e.NewValue is true;
        }

        public bool IsHiddenAfterShown => hasBeenVisible && !window.IsVisible;

        public bool IsExitInProgress => app.CloseController?.IsExitInProgress == true;

        public object? CurrentPage => FindView();

        public Task<bool> NavigateAsync(string route)
            => app.WebViewHost?.NavigateToAsync(route) ?? Task.FromResult(false);

        public async Task<bool> IsAtRouteAsync(string route) => await GetRouteAsync() == route.TrimStart('/');

        public async Task<string?> GetRouteAsync() {
            BlazorWebView? view = FindView();
            if (view is null) {
                return null;
            }

            string? current = null;
            bool isDispatched = await view.TryDispatchAsync(services => {
                NavigationManager navigation = services.GetRequiredService<NavigationManager>();
                current = navigation.ToBaseRelativePath(navigation.Uri);
            });
            return isDispatched ? current : null;
        }

        public void Restore() => WindowActivation.Restore(window);

        public void NotifyFailure() => MessageBox.Show(
            NavigationFailureMessage,
            AppIdentity.DisplayName,
            MessageBoxButton.OK,
            MessageBoxImage.Error
        );

        private BlazorWebView? FindView() {
            // 套件沒有公開目前的控制項；重建期間舊控制項為 Collapsed，只取使用中的那一個。
            return (window.Content as Panel)?.Children
                .OfType<BlazorWebView>()
                .LastOrDefault(child => child.Visibility == Visibility.Visible);
        }
    }
}
