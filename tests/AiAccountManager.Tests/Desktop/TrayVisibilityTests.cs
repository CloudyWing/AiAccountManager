using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CloudyWing.AiAccountManager.Application.Settings;
using CloudyWing.AiAccountManager.Desktop;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Tests.Codex;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 驗證系統匣圖示無法顯示時，結束程式的過程不會重新顯示視窗或跳出提示。
/// </summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class TrayVisibilityTests {
    [Test]
    public void UpdateTrayIcon_TrayUnavailableWhileClosing_ClosesWithoutExceptionOrNotice() {
        using ServiceProvider services = new ServiceCollection().AddDesktopKitBusyCoordinator().BuildServiceProvider();
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults),
            new FakeAccountCatalogRepository()
        );
        Window window = new() { Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false };
        using WindowCloseController controller = new(window, new WindowCloseOptions {
            BusyCoordinator = services.GetRequiredService<IBusyCoordinator>()
        });
        UnavailableTray tray = new();
        int notices = 0;
        List<Exception> failures = [];
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        window.Show();
        window.IsVisibleChanged += (_, _) => {
            try {
                DesktopAppOptionsFactory.UpdateTrayIcon(window, tray, settings, () => controller.IsExitInProgress, () => notices++);
            } catch (Exception exception) {
                failures.Add(exception);
            }
        };

        window.Close();
        PumpUntil(window.Dispatcher, () => isClosed);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isClosed, Is.True);
            Assert.That(tray.ShowRequests, Is.GreaterThan(0), "關閉時視窗轉為不可見應觸發圖示更新。");
            Assert.That(failures, Is.Empty);
            Assert.That(notices, Is.Zero);
        }
    }

    [Test]
    public void UpdateTrayIcon_TrayUnavailableWhileWaitingForOperations_KeepsWindowHiddenWithoutNotice() {
        using ServiceProvider services = new ServiceCollection().AddDesktopKitBusyCoordinator().BuildServiceProvider();
        IBusyCoordinator coordinator = services.GetRequiredService<IBusyCoordinator>();
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults),
            new FakeAccountCatalogRepository()
        );
        Window window = new() { Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false };
        using WindowCloseController controller = new(window, new WindowCloseOptions { BusyCoordinator = coordinator });
        UnavailableTray tray = new();
        int notices = 0;
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        window.Show();
        window.Hide();
        IOperationLease lease = coordinator.BeginOperationAsync().AsTask().GetAwaiter().GetResult();
        controller.RequestExit();

        DesktopAppOptionsFactory.UpdateTrayIcon(window, tray, settings, () => controller.IsExitInProgress, () => notices++);

        using (Assert.EnterMultipleScope()) {
            Assert.That(tray.ShowRequests, Is.EqualTo(1));
            Assert.That(window.IsVisible, Is.False);
            Assert.That(notices, Is.Zero);
        }

        lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
        PumpUntil(window.Dispatcher, () => isClosed);
        Assert.That(isClosed, Is.True);
    }

    [Test]
    public void UpdateTrayIcon_TrayUnavailableWhileClosingWithoutExitState_SkipsNotice() {
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults),
            new FakeAccountCatalogRepository()
        );
        Window window = new() { Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false };
        UnavailableTray tray = new();
        int notices = 0;
        List<Exception> failures = [];
        window.Show();
        window.IsVisibleChanged += (_, _) => {
            try {
                DesktopAppOptionsFactory.UpdateTrayIcon(window, tray, settings, () => false, () => notices++);
            } catch (Exception exception) {
                failures.Add(exception);
            }
        };

        window.Close();

        using (Assert.EnterMultipleScope()) {
            Assert.That(tray.ShowRequests, Is.GreaterThan(0));
            Assert.That(failures, Is.Empty);
            Assert.That(notices, Is.Zero);
        }
    }

    [Test]
    public void UpdateTrayIcon_TrayUnavailableWhileRunning_ShowsWindowAndNotice() {
        SettingsService settings = new(
            new FakeSettingsRepository(AppSettings.Defaults),
            new FakeAccountCatalogRepository()
        );
        Window window = new() { Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false };
        int notices = 0;
        try {
            DesktopAppOptionsFactory.UpdateTrayIcon(window, new UnavailableTray(), settings, () => false, () => notices++);

            using (Assert.EnterMultipleScope()) {
                Assert.That(window.IsVisible, Is.True);
                Assert.That(notices, Is.EqualTo(1));
            }
        } finally {
            window.Close();
        }
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> condition) {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10)) {
            DispatcherFrame frame = new();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    private sealed class UnavailableTray : ITrayService {
        public event EventHandler? OpenRequested { add { } remove { } }
        public event EventHandler? ExitRequested { add { } remove { } }
        public event EventHandler? BalloonClicked { add { } remove { } }
        public int ShowRequests { get; private set; }

        public void SetVisible(bool visible) {
            if (visible) {
                ShowRequests++;
                throw new InvalidOperationException("無法顯示系統匣圖示。");
            }
        }

        public void ShowBalloon(string title, string message) { }
        public void Dispose() { }
    }
}
