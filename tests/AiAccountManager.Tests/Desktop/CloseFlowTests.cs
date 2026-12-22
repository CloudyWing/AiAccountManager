using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CloseFlowTests {
    [Test]
    public void Close_LeaseOutlivesTimeout_StaysOpenThenClosesAfterRelease() {
        using ServiceProvider services = new ServiceCollection().AddDesktopKitBusyCoordinator().BuildServiceProvider();
        IBusyCoordinator coordinator = services.GetRequiredService<IBusyCoordinator>();
        Window window = new() { Width = 200, Height = 100, Left = -20000, Top = -20000, ShowInTaskbar = false };
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        using WindowCloseController controller = new(window, new WindowCloseOptions {
            BusyCoordinator = coordinator,
            CancelActiveOperationsOnClose = true,
            ShutdownTimeout = TimeSpan.FromMilliseconds(200)
        });
        List<DispatcherOperation> posted = [];
        void Collect(object? sender, DispatcherHookEventArgs e) {
            lock (posted) {
                posted.Add(e.Operation);
            }
        }

        window.Show();
        IOperationLease lease = coordinator.BeginOperationAsync().AsTask().GetAwaiter().GetResult();
        window.Dispatcher.Hooks.OperationPosted += Collect;

        window.Close();
        // 逾時後的提示是互動式訊息框，在處理佇列前取消該工作，避免測試停在對話框。
        Assert.That(SpinWait.SpinUntil(() => coordinator.IsAccepting && HasPosted(posted), TimeSpan.FromSeconds(10)), Is.True);
        window.Dispatcher.Hooks.OperationPosted -= Collect;
        lock (posted) {
            posted.ForEach(operation => operation.Abort());
        }

        Assert.That(isClosed, Is.False);
        Assert.That(window.IsVisible, Is.True);
        IOperationLease second = coordinator.BeginOperationAsync().AsTask().GetAwaiter().GetResult();
        second.DisposeAsync().AsTask().GetAwaiter().GetResult();
        lease.DisposeAsync().AsTask().GetAwaiter().GetResult();

        window.Close();
        Stopwatch watch = Stopwatch.StartNew();
        while (!isClosed && watch.Elapsed < TimeSpan.FromSeconds(10)) {
            DispatcherFrame frame = new();
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        Assert.That(isClosed, Is.True);
    }

    private static bool HasPosted(List<DispatcherOperation> posted) {
        lock (posted) {
            return posted.Count > 0;
        }
    }
}
