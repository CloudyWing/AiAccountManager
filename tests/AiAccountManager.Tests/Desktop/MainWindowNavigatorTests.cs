using CloudyWing.AiAccountManager.Desktop.Hosting;
using CloudyWing.AiAccountManager.Tests.Updates;
using NUnit.Framework;

namespace CloudyWing.AiAccountManager.Tests.Desktop;

/// <summary>
/// 驗證還原視窗與導覽的順序、等待時限、連續要求與結束程式時的行為。
/// </summary>
[TestFixture]
public sealed class MainWindowNavigatorTests {
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private FakeTarget target = null!;
    private ManualTimeProvider time = null!;
    private MainWindowNavigator navigator = null!;

    [SetUp]
    public void SetUp() {
        target = new FakeTarget();
        time = new ManualTimeProvider();
        navigator = new MainWindowNavigator(target, time);
    }

    [Test]
    public async Task Open_HiddenAfterShown_RestoresAfterPageIsUpdatedAsync() {
        target.IsHiddenAfterShown = true;
        target.IsAtRoute = _ => Task.FromResult(false);

        Task open = navigator.OpenAsync("/claude");
        await WaitForPollAsync();
        string[] before = [.. target.Calls];
        target.IsAtRoute = _ => Task.FromResult(true);
        time.Advance(PollInterval);
        await open.WaitAsync(WaitLimit);

        using (Assert.EnterMultipleScope()) {
            Assert.That(before, Is.EqualTo(new[] { "navigate:/claude" }));
            Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude", "restore" }));
        }
    }

    [Test]
    public async Task Open_NotHidden_RestoresThenNavigatesAsync() {
        await navigator.OpenAsync("/claude").WaitAsync(WaitLimit);

        Assert.That(target.Calls, Is.EqualTo(new[] { "restore", "navigate:/claude" }));
    }

    [Test]
    public async Task Open_PageCheckNeverResponds_RestoresWhenTotalTimeLimitExpiresAsync() {
        target.IsHiddenAfterShown = true;
        target.IsAtRoute = _ => Task.FromResult(false);
        Task open = navigator.OpenAsync("/claude");
        await WaitForPollAsync();
        // 接近時限時頁面才停止回應，等待時間不得重新起算。
        target.IsAtRoute = _ => new TaskCompletionSource<bool>().Task;
        time.Advance(TimeSpan.FromMilliseconds(1900));
        await UpdateHarness.WaitUntilAsync(() => target.CheckCount == 2, "第二次確認頁面");
        bool isCompletedBeforeLimit = open.IsCompleted;

        time.Advance(TimeSpan.FromMilliseconds(100));
        await AdvanceUntilCompletedAsync(open);

        using (Assert.EnterMultipleScope()) {
            Assert.That(isCompletedBeforeLimit, Is.False);
            Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude", "restore", "navigate:/claude" }));
        }
    }

    [Test]
    public async Task Open_HiddenNavigationNeverCompletes_RestoresWhenTimeLimitExpiresAsync() {
        target.IsHiddenAfterShown = true;
        Queue<Task<bool>> results = new([new TaskCompletionSource<bool>().Task, Task.FromResult(true)]);
        target.Navigate = _ => results.Dequeue();

        Task open = navigator.OpenAsync("/claude");
        time.Advance(TimeSpan.FromSeconds(2));
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude", "restore", "navigate:/claude" }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Open_NavigationFails_RestoresAndNotifiesAsync(bool isHidden) {
        target.IsHiddenAfterShown = isHidden;
        target.Navigate = _ => Task.FromResult(false);

        await navigator.OpenAsync("/claude").WaitAsync(WaitLimit);

        Assert.That(target.Calls.TakeLast(3), Is.EqualTo(new[] { "restore", "navigate:/claude", "notify" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Open_ExitStartsDuringVisibleNavigation_DoesNotNotifyAsync(bool throws) {
        TaskCompletionSource<bool> navigation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Navigate = _ => navigation.Task;
        Task open = navigator.OpenAsync("/claude");

        target.IsExitInProgress = true;
        if (throws) {
            navigation.SetException(new InvalidOperationException("synthetic failure"));
        } else {
            navigation.SetResult(false);
        }

        await open.WaitAsync(WaitLimit);

        Assert.That(target.Calls, Is.EqualTo(new[] { "restore", "navigate:/claude" }));
    }

    [Test]
    public async Task Open_NavigationThrows_NotifiesAsync() {
        target.Navigate = _ => throw new InvalidOperationException("synthetic failure");

        await navigator.OpenAsync("/claude").WaitAsync(WaitLimit);

        Assert.That(target.Calls, Is.EqualTo(new[] { "restore", "navigate:/claude", "notify" }));
    }

    [Test]
    public async Task Open_ExitStartsWhileHidden_DoesNotRestoreAsync() {
        target.IsHiddenAfterShown = true;
        target.IsAtRoute = _ => Task.FromResult(false);
        Task open = navigator.OpenAsync("/claude");
        await WaitForPollAsync();

        target.IsExitInProgress = true;
        target.IsAtRoute = _ => Task.FromResult(true);
        time.Advance(PollInterval);
        await open.WaitAsync(WaitLimit);

        Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude" }));
    }

    [Test]
    public async Task Open_NewerRequestWhileHidden_OnlyLatestRestoresAsync() {
        target.IsHiddenAfterShown = true;
        target.IsAtRoute = _ => Task.FromResult(false);
        Task first = navigator.OpenAsync("/claude");
        await WaitForPollAsync();
        target.IsAtRoute = route => Task.FromResult(route == "/codex");

        await navigator.OpenAsync("/codex").WaitAsync(WaitLimit);
        time.Advance(TimeSpan.FromSeconds(2));
        await first.WaitAsync(WaitLimit);

        Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude", "navigate:/codex", "restore" }));
    }

    [Test]
    public async Task Open_OlderVisibleNavigationFinishesLast_ReturnsToLatestRouteAsync() {
        TaskCompletionSource<bool> older = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Navigate = route => route == "/claude" ? older.Task : Task.FromResult(true);
        Task first = navigator.OpenAsync("/claude");
        await navigator.OpenAsync("/codex").WaitAsync(WaitLimit);

        older.SetResult(false);
        await first.WaitAsync(WaitLimit);

        Assert.That(
            target.Calls,
            Is.EqualTo(new[] { "restore", "navigate:/claude", "restore", "navigate:/codex", "navigate:/codex" })
        );
    }

    [Test]
    public async Task Open_RebuildBringsBackPreviousPage_EndsAtRequestedPageAsync() {
        TaskCompletionSource<string?> previousRoute = HangHiddenPage();
        Task open = await OpenUntilRestoredAsync();

        // 新頁面先停在首頁，再由套件還原重建前的頁面。
        previousRoute.SetResult("codex");
        target.Rebuild("");
        await AdvanceAsync(TimeSpan.FromMilliseconds(300));
        target.Route = "codex";
        await AdvanceUntilCompletedAsync(open);

        using (Assert.EnterMultipleScope()) {
            Assert.That(target.Route, Is.EqualTo("claude"));
            Assert.That(target.Calls, Does.Not.Contain("notify"));
        }
    }

    [Test]
    public async Task Open_RebuildCannotReadPreviousPage_LeavesStartPageAsync() {
        HangHiddenPage();
        Task open = await OpenUntilRestoredAsync();

        target.Rebuild("");
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Route, Is.EqualTo("claude"));
    }

    [TestCase("settings")]
    [TestCase("")]
    public async Task Open_UserLeavesAfterRebuild_IsNotPulledBackAsync(string userRoute) {
        TaskCompletionSource<string?> previousRoute = HangHiddenPage();
        Task open = await OpenUntilRestoredAsync();
        previousRoute.SetResult("codex");
        target.Rebuild("codex");
        await AdvanceAsync(TimeSpan.FromMilliseconds(300));

        target.Route = userRoute;
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Route, Is.EqualTo(userRoute));
    }

    [Test]
    public async Task Open_NewerRequestAfterRebuild_IsNotOverriddenAsync() {
        TaskCompletionSource<string?> previousRoute = HangHiddenPage();
        Task open = await OpenUntilRestoredAsync();
        previousRoute.SetResult("codex");
        target.IsHiddenAfterShown = false;

        Task newer = navigator.OpenAsync("/codex");
        target.Rebuild("codex");
        await AdvanceUntilCompletedAsync(open);
        await AdvanceUntilCompletedAsync(newer);

        using (Assert.EnterMultipleScope()) {
            Assert.That(target.Route, Is.EqualTo("codex"));
            Assert.That(target.Calls[^1], Is.EqualTo("navigate:/codex"));
            Assert.That(target.Calls.Count(call => call == "navigate:/claude"), Is.EqualTo(2));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Open_NewerRequestDuringRebuild_EndsAtLatestPageAsync(bool isHiddenPageResponsive) {
        Task first;
        if (isHiddenPageResponsive) {
            target.IsHiddenAfterShown = true;
            target.Navigate = route => {
                target.Route = route.TrimStart('/');
                return Task.FromResult(true);
            };
            first = navigator.OpenAsync("/claude");
            await first.WaitAsync(WaitLimit);
        } else {
            HangHiddenPage();
            first = await OpenUntilRestoredAsync();
        }

        target.IsHiddenAfterShown = false;
        Task second = navigator.OpenAsync("/codex");
        await AdvanceAsync(TimeSpan.FromMilliseconds(300));

        // 重建開始於較新的要求之前，帶回的是較早要求的頁面。
        target.Rebuild("claude");
        await AdvanceUntilCompletedAsync(first);
        await AdvanceUntilCompletedAsync(second);

        using (Assert.EnterMultipleScope()) {
            Assert.That(target.Route, Is.EqualTo("codex"));
            Assert.That(target.Calls, Does.Not.Contain("notify"));
        }
    }

    [Test]
    public async Task Open_WindowRestoredByOtherEntryDuringRebuild_EndsAtRequestedPageAsync() {
        target.Route = "codex";
        NavigateImmediately();

        // 以「開啟」或雙擊圖示叫回視窗，不經過導覽流程。
        navigator.OnWindowRestored();
        Task open = navigator.OpenAsync("/claude");
        await AdvanceAsync(TimeSpan.FromMilliseconds(300));
        target.Rebuild("");
        await AdvanceAsync(TimeSpan.FromMilliseconds(90));
        target.Route = "codex";
        await AdvanceUntilCompletedAsync(open);

        using (Assert.EnterMultipleScope()) {
            Assert.That(target.Route, Is.EqualTo("claude"));
            Assert.That(target.Calls, Does.Not.Contain("notify"));
        }
    }

    [Test]
    public async Task Open_WindowRestoredByOtherEntryWhileNavigatingHidden_EndsAtRequestedPageAsync() {
        target.Route = "codex";
        target.IsHiddenAfterShown = true;
        TaskCompletionSource<bool> hiddenNavigation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Navigate = _ => hiddenNavigation.Task;
        Task open = navigator.OpenAsync("/claude");

        // 導覽完成前視窗已由雙擊圖示還原，重建帶回的是導覽前的頁面。
        target.IsHiddenAfterShown = false;
        navigator.OnWindowRestored();
        NavigateImmediately();
        target.Route = "claude";
        hiddenNavigation.SetResult(true);
        await AdvanceAsync(TimeSpan.FromMilliseconds(90));
        target.Rebuild("codex");
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Route, Is.EqualTo("claude"));
    }

    [Test]
    public async Task Open_RebuildDelayedBeyondTenSeconds_EndsAtLatestPageAsync() {
        target.IsHiddenAfterShown = true;
        NavigateImmediately();
        await navigator.OpenAsync("/claude").WaitAsync(WaitLimit);
        target.IsHiddenAfterShown = false;
        time.Advance(TimeSpan.FromSeconds(12));

        // 帳號作業進行中時套件會延後重建，帶回的是重建開始時的頁面。
        Task open = navigator.OpenAsync("/codex");
        target.Rebuild("claude");
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Route, Is.EqualTo("codex"));
    }

    [Test]
    public async Task Open_UserReturnsSoonAfterArrival_IsNotPulledBackAsync() {
        TaskCompletionSource<string?> previousRoute = HangHiddenPage();
        Task open = await OpenUntilRestoredAsync();
        previousRoute.SetResult("codex");
        target.Rebuild("claude");
        await AdvanceAsync(TimeSpan.FromMilliseconds(500));

        target.Route = "codex";
        await AdvanceUntilCompletedAsync(open);

        Assert.That(target.Route, Is.EqualTo("codex"));
    }

    [Test]
    public async Task Open_LongAfterRebuild_DoesNotPullUserBackAsync() {
        target.IsHiddenAfterShown = true;
        await navigator.OpenAsync("/claude").WaitAsync(WaitLimit);
        target.IsHiddenAfterShown = false;
        target.Rebuild("claude");
        time.Advance(TimeSpan.FromSeconds(11));
        NavigateImmediately();

        Task open = navigator.OpenAsync("/codex");
        await AdvanceAsync(TimeSpan.FromMilliseconds(500));
        target.Route = "claude";
        await AdvanceUntilCompletedAsync(open);

        using (Assert.EnterMultipleScope()) {
            Assert.That(target.Route, Is.EqualTo("claude"));
            Assert.That(target.Calls, Is.EqualTo(new[] { "navigate:/claude", "restore", "restore", "navigate:/codex" }));
        }
    }

    [Test]
    public async Task Open_AbandonedHiddenNavigationFinishesAfterNewerRequest_ReturnsToLatestRouteAsync() {
        target.IsHiddenAfterShown = true;
        TaskCompletionSource<bool> older = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Navigate = route => {
            if (route == "/claude") {
                return older.Task;
            }

            target.Route = route.TrimStart('/');
            return Task.FromResult(true);
        };
        Task first = navigator.OpenAsync("/claude");
        await navigator.OpenAsync("/codex").WaitAsync(WaitLimit);
        time.Advance(TimeSpan.FromSeconds(2));
        await first.WaitAsync(WaitLimit);

        target.Route = "claude";
        older.SetResult(true);

        await UpdateHarness.WaitUntilAsync(() => target.Route == "codex", "回到最後一次要求的頁面");
    }

    [Test]
    public async Task Open_OlderNavigationThrowsAfterNewerSucceeded_DoesNotNotifyAsync() {
        TaskCompletionSource<bool> older = new(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Navigate = route => route == "/claude" ? older.Task : Task.FromResult(true);
        Task first = navigator.OpenAsync("/claude");
        await navigator.OpenAsync("/codex").WaitAsync(WaitLimit);

        older.SetException(new InvalidOperationException("synthetic failure"));
        await first.WaitAsync(WaitLimit);

        Assert.That(target.Calls, Does.Not.Contain("notify"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Open_HiddenNavigationThrows_RestoresAndRetriesOnceAsync(bool failsAgain) {
        target.IsHiddenAfterShown = true;
        int navigations = 0;
        target.Navigate = route => {
            navigations++;
            if (navigations == 1 || failsAgain) {
                throw new InvalidOperationException("synthetic failure");
            }

            target.Route = route.TrimStart('/');
            return Task.FromResult(true);
        };

        await AdvanceUntilCompletedAsync(navigator.OpenAsync("/claude"));

        string[] expected = ["navigate:/claude", "restore", "navigate:/claude"];
        Assert.That(target.Calls, Is.EqualTo(failsAgain ? [.. expected, "notify"] : expected));
    }

    private void NavigateImmediately() => target.Navigate = route => {
        target.Route = route.TrimStart('/');
        return Task.FromResult(true);
    };

    private Task WaitForPollAsync()
        => UpdateHarness.WaitUntilAsync(() => time.HasPendingTimer(PollInterval), "等待下一次確認頁面");

    // 還原前的頁面沒有回應，讀取路由的作業由測試決定何時完成。
    private TaskCompletionSource<string?> HangHiddenPage() {
        target.IsHiddenAfterShown = true;
        TaskCompletionSource<string?> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        object hungPage = target.CurrentPage;
        target.ReadRoute = () => ReferenceEquals(target.CurrentPage, hungPage)
            ? read.Task
            : Task.FromResult<string?>(target.Route);
        return read;
    }

    // 隱藏時的導覽沒有完成，逾時後改為先還原視窗再導覽。
    private async Task<Task> OpenUntilRestoredAsync() {
        int navigations = 0;
        target.Navigate = route => {
            navigations++;
            if (navigations == 1) {
                return new TaskCompletionSource<bool>().Task;
            }

            target.Route = route.TrimStart('/');
            return Task.FromResult(true);
        };
        Task open = navigator.OpenAsync("/claude");
        time.Advance(TimeSpan.FromSeconds(2));
        await UpdateHarness.WaitUntilAsync(() => navigations == 2, "還原後的導覽");
        return open;
    }

    private Task AdvanceUntilCompletedAsync(Task operation) => AdvanceAsync(TimeSpan.FromSeconds(30), operation);

    // 每次前進後留時間讓等待中的作業排入下一個計時器。
    private async Task AdvanceAsync(TimeSpan duration, Task? until = null) {
        for (TimeSpan elapsed = TimeSpan.Zero; elapsed < duration; elapsed += PollInterval) {
            if (until?.IsCompleted == true) {
                break;
            }

            time.Advance(PollInterval);
            await Task.Delay(2);
        }

        if (until is not null) {
            await until.WaitAsync(WaitLimit);
        }
    }

    private sealed class FakeTarget : IMainWindowNavigationTarget {
        private int checkCount;

        public object CurrentPage { get; private set; } = new();

        public string Route { get; set; } = "claude";

        public Func<Task<string?>>? ReadRoute { get; set; }

        public bool IsHiddenAfterShown { get; set; }

        public bool IsExitInProgress { get; set; }

        public Func<string, Task<bool>> Navigate { get; set; } = _ => Task.FromResult(true);

        public Func<string, Task<bool>> IsAtRoute { get; set; } = _ => Task.FromResult(true);

        public List<string> Calls { get; } = [];

        public int CheckCount => Volatile.Read(ref checkCount);

        public Task<bool> NavigateAsync(string route) {
            Calls.Add("navigate:" + route);
            return Navigate(route);
        }

        public Task<bool> IsAtRouteAsync(string route) {
            Interlocked.Increment(ref checkCount);
            return IsAtRoute(route);
        }

        public Task<string?> GetRouteAsync() => ReadRoute?.Invoke() ?? Task.FromResult<string?>(Route);

        public void Rebuild(string route) {
            CurrentPage = new object();
            Route = route;
        }

        public void Restore() => Calls.Add("restore");

        public void NotifyFailure() => Calls.Add("notify");
    }
}
