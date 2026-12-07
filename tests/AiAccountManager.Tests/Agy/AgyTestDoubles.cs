using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Application.Runtime;

namespace CloudyWing.AiAccountManager.Tests.Agy;

internal static class AgyTestData {
    public static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public static string ReadFixture(string name) {
        return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Agy", "Fixtures", name));
    }

    public static AgyQuotaSnapshot CreateSnapshot(int geminiWeeklyPercent = 86, DateTimeOffset? retrievedAtUtc = null) {
        return new AgyQuotaSnapshot(
            retrievedAtUtc ?? Now,
            [
                new AgyQuotaSnapshot.Group(
                    "Gemini Models",
                    new AgyQuotaSnapshot.Window(100, true, new DateTimeOffset(2026, 12, 5, 20, 35, 58, TimeSpan.Zero)),
                    new AgyQuotaSnapshot.Window(
                        geminiWeeklyPercent,
                        false,
                        new DateTimeOffset(2026, 12, 8, 14, 39, 8, TimeSpan.Zero)
                    )
                ),
                new AgyQuotaSnapshot.Group(
                    "Claude and GPT models",
                    new AgyQuotaSnapshot.Window(100, true, null),
                    new AgyQuotaSnapshot.Window(100, true, null)
                )
            ]
        );
    }

    public static AgyQuotaSnapshot.View CreateFreshView(int geminiWeeklyPercent = 86) {
        return new AgyQuotaSnapshot.View(
            CreateSnapshot(geminiWeeklyPercent),
            AgyQuotaSnapshot.RefreshStatus.Fresh,
            Now,
            null
        );
    }
}

internal sealed class AgyTestClock : IClock {
    public DateTimeOffset UtcNow { get; set; } = AgyTestData.Now;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        UtcNow += delay;
        return Task.CompletedTask;
    }
}

internal sealed class AgyTestUsageClient : IAgyUsageClient {
    private int running;
    private int maxConcurrent;
    private int callCount;

    public int CallCount => Volatile.Read(ref callCount);

    public int MaxConcurrent => Volatile.Read(ref maxConcurrent);

    public Func<CancellationToken, Task<AgyUsageResult>> Handler { get; set; }
        = _ => Task.FromResult(new AgyUsageResult(AgyUsageOutcome.Success, AgyTestData.ReadFixture("usage-success.json")));

    public void Returns(AgyUsageResult result) {
        Handler = _ => Task.FromResult(result);
    }

    public async Task<AgyUsageResult> QueryAsync(CancellationToken cancellationToken) {
        Interlocked.Increment(ref callCount);
        int current = Interlocked.Increment(ref running);
        int observed;
        do {
            observed = Volatile.Read(ref maxConcurrent);
        } while (current > observed && Interlocked.CompareExchange(ref maxConcurrent, current, observed) != observed);

        try {
            return await Handler(cancellationToken);
        } finally {
            Interlocked.Decrement(ref running);
        }
    }
}

internal sealed class AgyTestQuotaRepository : IAgyQuotaRepository {
    private IAgyQuotaRepository.Snapshot? stored;
    private long version;

    public int SaveCallCount { get; private set; }

    public bool ThrowOnSave { get; set; }

    public bool ThrowOnLoad { get; set; }

    public bool ConflictOnNextSave { get; set; }

    // 設定後，下一次回報衝突的同時改寫保存檔，模擬其他作業在保存前寫入保存檔。
    public AgyQuotaSnapshot.View? RewriteOnConflict { get; set; }

    public int LoadCount { get; private set; }

    // 每次讀取回傳結果之後呼叫，參數為累計的讀取次數；模擬保存檔在這次讀取之後才被其他作業改寫。
    public Action<int>? AfterLoad { get; set; }

    public AgyQuotaSnapshot.View? StoredView => stored?.View;

    public void Seed(AgyQuotaSnapshot.View view) {
        version++;
        stored = new IAgyQuotaRepository.Snapshot(view, $"quota-{version}");
    }

    public void SeedCorrupt() {
        version++;
        stored = new IAgyQuotaRepository.Snapshot(null, $"quota-{version}");
    }

    public Task<IAgyQuotaRepository.Snapshot?> LoadAsync(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowOnLoad) {
            throw new IOException("load failed");
        }

        IAgyQuotaRepository.Snapshot? loaded = stored;
        AfterLoad?.Invoke(++LoadCount);
        return Task.FromResult(loaded);
    }

    public Task<IAgyQuotaRepository.SaveResult> SaveAsync(
        AgyQuotaSnapshot.View view,
        string? expectedSha256,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        SaveCallCount++;
        if (ThrowOnSave) {
            throw new IOException("save failed");
        }

        if (ConflictOnNextSave) {
            ConflictOnNextSave = false;
            if (RewriteOnConflict is not null) {
                Seed(RewriteOnConflict);
                RewriteOnConflict = null;
            }

            return Task.FromResult(new IAgyQuotaRepository.SaveResult(false, null, true));
        }

        if (!string.Equals(expectedSha256, stored?.Sha256, StringComparison.Ordinal)) {
            return Task.FromResult(new IAgyQuotaRepository.SaveResult(false, stored, true));
        }

        version++;
        stored = new IAgyQuotaRepository.Snapshot(view, $"quota-{version}");
        return Task.FromResult(new IAgyQuotaRepository.SaveResult(true, stored, false));
    }
}

internal sealed class AgyTestLocator : IAgyExecutableLocator {
    private readonly string? path;

    public AgyTestLocator(string? path) {
        this.path = path;
    }

    public string? Locate() => path;
}
