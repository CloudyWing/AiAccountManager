using CloudyWing.AiAccountManager.Application.Operations;
using CloudyWing.DesktopKit.Core;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Operations;

[TestFixture]
public sealed class BusyCoordinatorExtensionsTests {
    [Test]
    public async Task BeginAccountOperationAsync_EmptyAccountId_ThrowsArgumentException() {
        BusyCoordinator coordinator = new();

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await coordinator.BeginAccountOperationAsync(Guid.Empty, CancellationToken.None)
        );
        Assert.That(coordinator.IsBusy, Is.False);
    }

    [Test]
    public async Task BeginAccountOperationAsync_SameAccount_WaitsUntilFirstLeaseIsReleased() {
        BusyCoordinator coordinator = new();
        Guid accountId = Guid.NewGuid();
        IOperationLease first = await coordinator.BeginAccountOperationAsync(accountId, CancellationToken.None);

        Task<IOperationLease> second = coordinator
            .BeginAccountOperationAsync(accountId, CancellationToken.None)
            .AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        bool completedWhileFirstHeld = second.IsCompleted;
        await first.DisposeAsync();
        await using IOperationLease acquired = await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(completedWhileFirstHeld, Is.False);
    }

    [Test]
    public async Task BeginAccountOperationAsync_DifferentAccounts_AreHeldConcurrently() {
        BusyCoordinator coordinator = new();

        await using IOperationLease first = await coordinator
            .BeginAccountOperationAsync(Guid.NewGuid(), CancellationToken.None);
        await using IOperationLease second = await coordinator
            .BeginAccountOperationAsync(Guid.NewGuid(), CancellationToken.None)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(coordinator.ActiveOperationCount, Is.EqualTo(2));
    }
}
