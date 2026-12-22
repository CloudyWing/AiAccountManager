using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.DesktopKit.Core;
using CloudyWing.DesktopKit.Wpf;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Components.Tests.Desktop;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class SessionEndingStateTests {
    [Test]
    public void IsSessionEnding_RequestLaterCancelled_Recovers() {
        SessionEndingState state = new();
        CancelEventArgs request = new();

        state.OnSessionEnding(null, request);
        bool whilePending = state.IsSessionEnding;
        request.Cancel = true;

        using (Assert.EnterMultipleScope()) {
            Assert.That(whilePending, Is.True);
            Assert.That(state.IsSessionEnding, Is.False);
        }
    }

    // 同一個程序只能建立一個 Application，關閉後也會影響其他 WPF 視窗測試，因此放在沒有視窗測試的組件。
    [Test]
    public void OnSessionEnding_SubscribedBeforeCloseController_IsSetBeforeOperationsAreCancelled() {
        using ServiceProvider services = new ServiceCollection().AddDesktopKitBusyCoordinator().BuildServiceProvider();
        IBusyCoordinator coordinator = services.GetRequiredService<IBusyCoordinator>();
        TestApplication application = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try {
            SessionEndingState state = new();
            application.SessionEnding += state.OnSessionEnding;
            Window window = new();
            using WindowCloseController controller = new(window, new WindowCloseOptions {
                BusyCoordinator = coordinator,
                SessionEndingShutdownTimeout = TimeSpan.FromSeconds(4)
            });
            IOperationLease lease = coordinator.BeginOperationAsync().AsTask().GetAwaiter().GetResult();
            bool? endingWhenCancelled = null;
            using CancellationTokenRegistration registration = lease.CancellationToken.Register(() => {
                endingWhenCancelled = state.IsSessionEnding;
                lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            });

            application.RaiseSessionEnding();

            Assert.That(endingWhenCancelled, Is.True);
        } finally {
            application.Shutdown();
            DispatcherFrame frame = new();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    private sealed class TestApplication : System.Windows.Application {
        public void RaiseSessionEnding() {
            SessionEndingCancelEventArgs request = (SessionEndingCancelEventArgs)Activator.CreateInstance(
                typeof(SessionEndingCancelEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [ReasonSessionEnding.Logoff],
                null
            )!;
            OnSessionEnding(request);
        }
    }
}
