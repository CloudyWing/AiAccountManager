namespace CloudyWing.AiAccountManager.Desktop.Hosting;

/// <summary>
/// 決定還原主視窗與導覽的先後順序，並處理逾時、連續要求與結束程式。
/// </summary>
/// <remarks>
/// 視窗由隱藏還原時套件會重建 WebView，並帶回重建當下的頁面。瀏覽器回報之前目前路由仍是舊頁面，
/// 還原後才導覽會被重建帶回舊頁面，因此先在隱藏狀態完成導覽，確認頁面已更新後才顯示視窗。
/// 頁面沒有回應而改為先顯示時，則在重建完成後確認仍停在要求的頁面。
/// 所有成員皆須在 UI 執行緒呼叫。
/// </remarks>
public sealed class MainWindowNavigator {
    // 約一秒，等待套件開始重建頁面。
    private const int SettledPollCount = 34;

    // 約 0.3 秒。套件還原頁面的重試間隔為 100 毫秒，新頁面停留超過此時間後的換頁是使用者自行前往。
    private const int RebuiltSettledPollCount = 10;

    private static readonly TimeSpan HiddenNavigationTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RebuildTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private readonly IMainWindowNavigationTarget target;
    private readonly TimeProvider timeProvider;
    private int latestRequest;
    private string latestRoute = "";
    private PageRebuild? rebuild;
    private bool isRestoring;

    /// <summary>
    /// 建立導覽流程。
    /// </summary>
    /// <param name="target">主視窗與頁面的操作。</param>
    /// <param name="timeProvider">計算等待時限的時間來源。</param>
    public MainWindowNavigator(IMainWindowNavigationTarget target, TimeProvider timeProvider) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.target = target;
        this.timeProvider = timeProvider;
    }

    /// <summary>
    /// 顯示視窗並前往指定頁面。連續要求時以最後一次為準；失敗時提示使用者，不擲出例外。
    /// </summary>
    /// <param name="route">頁面路由。</param>
    /// <returns>流程結束時完成的作業。</returns>
    public async Task OpenAsync(string route) {
        int request = ++latestRequest;
        latestRoute = route;
        try {
            // 從未顯示過的視窗還沒有載入頁面，第一次顯示也不會重建，直接顯示後導覽即可。
            bool willRebuild = target.IsHiddenAfterShown;
            object? previousPage = target.CurrentPage;
            // 讀取要早於導覽：重建帶回的是導覽生效前的頁面，之後用來分辨是重建帶回還是使用者自行換頁。
            Task<string?> previousRoute = willRebuild ? ReadRouteAsync() : Task.FromResult<string?>(null);
            bool isNavigated = willRebuild && await TryNavigateWhileHiddenAsync(request, route);

            // 等待期間有較新的要求時由它接手；正在結束程式時不再叫回視窗。
            if (IsSuperseded(request)) {
                return;
            }

            // 等待期間視窗已由其他入口還原時，重建帶回的可能是導覽前的頁面，須再導覽並確認。
            isNavigated = isNavigated && target.IsHiddenAfterShown;

            if (willRebuild) {
                rebuild = new PageRebuild(previousPage, previousRoute);
            }

            // 還原後立刻又有新的要求時重建可能還在進行，會帶回較早要求的頁面，因此較新的要求也須確認。
            // 帳號作業進行中時套件會延後重建，延後多久無法預期，因此不以時間判定重建是否結束。
            PageRebuild? activeRebuild = rebuild;
            activeRebuild?.RequestedRoutes.Add(route.TrimStart('/'));

            isRestoring = true;
            try {
                target.Restore();
            } finally {
                isRestoring = false;
            }

            if (!isNavigated) {
                isNavigated = await NavigateToLatestAsync();
                if (isNavigated && activeRebuild is not null) {
                    isNavigated = await KeepRouteAfterRebuildAsync(request, route, activeRebuild);
                }
            }

            if (!isNavigated && !IsSuperseded(request)) {
                target.NotifyFailure();
            }
        } catch (Exception) {
            if (!IsSuperseded(request)) {
                target.NotifyFailure();
            }
        }
    }

    /// <summary>
    /// 視窗由隱藏還原時呼叫，使之後的導覽確認頁面沒有被重建帶回。
    /// </summary>
    public void OnWindowRestored() {
        // 由導覽流程自行還原時已有記錄，且導覽前的頁面只有該流程知道。
        if (!isRestoring) {
            rebuild = new PageRebuild(target.CurrentPage, ReadRouteAsync());
        }
    }

    private async Task<string?> ReadRouteAsync() {
        try {
            return await target.GetRouteAsync();
        } catch (Exception) {
            // 頁面重建期間可能讀取失敗，視為暫時讀不到。
            return null;
        }
    }

    private async Task<bool> TryNavigateWhileHiddenAsync(int request, string route) {
        // 頁面沒有回應時不讓使用者一直等不到視窗，時限一到即改為先顯示再導覽。
        using CancellationTokenSource finished = new();
        Task deadline = Task.Delay(HiddenNavigationTimeout, timeProvider, finished.Token);
        try {
            Task<bool> navigation = target.NavigateAsync(route);
            await Task.WhenAny(navigation, deadline);
            if (!navigation.IsCompleted) {
                _ = ReturnToLatestAfterAsync(navigation, request);
                return false;
            }

            if (!await navigation) {
                return false;
            }

            while (!deadline.IsCompleted) {
                Task<bool> check = target.IsAtRouteAsync(route);
                await Task.WhenAny(check, deadline);
                if (check.IsCompletedSuccessfully && await check) {
                    return true;
                }

                await Task.WhenAny(Task.Delay(PollInterval, timeProvider, finished.Token), deadline);
            }

            return false;
        } catch (Exception) {
            // 隱藏時的失敗不代表顯示後也會失敗，仍先叫回視窗再導覽一次。
            return false;
        } finally {
            await finished.CancelAsync();
        }
    }

    // 放棄等待的導覽無法取消，套件仍會重試；若在較新的要求之後才完成，會蓋過較新的頁面。
    private async Task ReturnToLatestAfterAsync(Task<bool> navigation, int request) {
        try {
            if (await navigation && request != latestRequest && !target.IsExitInProgress) {
                await NavigateToLatestAsync();
            }
        } catch (Exception) {
            // 失敗與否由較新的要求自行提示。
        }
    }

    private async Task<bool> NavigateToLatestAsync() {
        int request;
        bool isNavigated;
        do {
            // 較早的導覽可能在重試後才完成而蓋過較新的要求，此時再前往最後一次要求的頁面。
            request = latestRequest;
            isNavigated = await target.NavigateAsync(latestRoute);
        } while (request != latestRequest);

        return isNavigated;
    }

    private bool IsSuperseded(int request) => request != latestRequest || target.IsExitInProgress;

    // 重建後的新頁面先停在首頁，再由套件還原重建前的頁面，兩者都可能蓋過已送出的導覽。
    // 只修正這兩種情況，其他頁面視為使用者自行前往。
    private async Task<bool> KeepRouteAfterRebuildAsync(
        int request,
        string route,
        PageRebuild activeRebuild
    ) {
        (object? previousPage, Task<string?> previousRoute) = activeRebuild;
        string expected = route.TrimStart('/');
        using CancellationTokenSource finished = new();
        Task deadline = Task.Delay(RebuildTimeout, timeProvider, finished.Token);
        try {
            object? page = previousPage;
            HashSet<string> correctedRoutes = [];
            int settledPolls = 0;
            bool hasArrived = false;
            while (settledPolls < (ReferenceEquals(page, previousPage) ? SettledPollCount : RebuiltSettledPollCount)) {
                await Task.WhenAny(Task.Delay(PollInterval, timeProvider, finished.Token), deadline);
                if (deadline.IsCompleted || IsSuperseded(request)) {
                    return true;
                }

                if (!ReferenceEquals(page, target.CurrentPage)) {
                    page = target.CurrentPage;
                    correctedRoutes.Clear();
                    settledPolls = 0;
                    hasArrived = false;
                }

                // 被取代的舊頁面可能永遠不回應，每次讀取都限時。
                Task<string?> read = ReadRouteAsync();
                await Task.WhenAny(read, Task.Delay(ReadTimeout, timeProvider, finished.Token), deadline);
                if (IsSuperseded(request)) {
                    return true;
                }

                if (!read.IsCompleted || !ReferenceEquals(page, target.CurrentPage) || await read is not { } current) {
                    settledPolls = 0;
                    continue;
                }

                if (current == expected) {
                    hasArrived = true;
                    settledPolls++;
                    continue;
                }

                settledPolls = 0;
                bool isBroughtBack = activeRebuild.RequestedRoutes.Contains(current)
                    || (previousRoute.IsCompleted && current == await previousRoute);
                bool isStartPage = current.Length == 0 && !hasArrived;
                if (!isBroughtBack && !isStartPage) {
                    return true;
                }

                // 舊頁面的導覽已送出，只是尚未生效；新頁面的同一種情況只修正一次，不與使用者反覆爭奪。
                if (!ReferenceEquals(page, previousPage)
                    && correctedRoutes.Add(current)
                    && !await target.NavigateAsync(route)
                ) {
                    return false;
                }
            }

            return true;
        } finally {
            await finished.CancelAsync();
        }
    }

    /// <summary>
    /// 最近一次由隱藏還原所引發的頁面重建。
    /// </summary>
    /// <param name="PreviousPage">重建前的頁面執行個體。</param>
    /// <param name="PreviousRoute">導覽前的路由；頁面沒有回應時不會完成。</param>
    private sealed record PageRebuild(object? PreviousPage, Task<string?> PreviousRoute) {
        /// <summary>取得重建期間要求過的路由，重建可能帶回其中較早的一個。</summary>
        public HashSet<string> RequestedRoutes { get; } = [];
    }
}
