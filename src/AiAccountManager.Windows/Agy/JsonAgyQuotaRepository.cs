using System.Text.Json;
using System.Text.Json.Serialization;
using CloudyWing.AiAccountManager.Application.Accounts;
using CloudyWing.AiAccountManager.Application.Agy;
using CloudyWing.AiAccountManager.Windows.Storage;
using CloudyWing.DesktopKit.Core;

namespace CloudyWing.AiAccountManager.Windows.Agy;

/// <summary>
/// 以單一 JSON 檔保存 Antigravity 額度查詢快照。
/// </summary>
public sealed class JsonAgyQuotaRepository : IAgyQuotaRepository {
    private const int MaximumSnapshotBytes = 1024 * 1024;
    private const int MaximumGroups = 8;
    private const int MaximumGroupNameLength = 100;
    private const int MaximumMessageLength = 500;
    private const int MaximumFailureCount = 30;
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private static readonly string RelativePath = Path.Combine("agy-quota", "quota.json");
    private readonly AtomicFileStore fileStore;

    /// <summary>
    /// 建立 Antigravity 額度 JSON repository。
    /// </summary>
    /// <param name="fileStore">提供原子 JSON 寫入的檔案 store。</param>
    public JsonAgyQuotaRepository(AtomicFileStore fileStore) {
        this.fileStore = fileStore ?? throw new ArgumentNullException(nameof(fileStore));
    }

    /// <inheritdoc />
    public async Task<IAgyQuotaRepository.Snapshot?> LoadAsync(CancellationToken cancellationToken) {
        FileReadResult file = await fileStore.ReadAsync(RelativePath, cancellationToken);
        if (!file.Exists) {
            return null;
        }

        // 內容無效時仍回傳雜湊，讓服務可以用下一次的查詢結果覆寫損毀的檔案。
        if (file.Content.Length > MaximumSnapshotBytes) {
            return new IAgyQuotaRepository.Snapshot(null, file.Sha256!);
        }

        QuotaDocument? document = TryDeserialize(file.Content);
        if (document is null || document.SchemaVersion != 1 || document.View is null || !IsValidView(document.View)) {
            return new IAgyQuotaRepository.Snapshot(null, file.Sha256!);
        }

        return new IAgyQuotaRepository.Snapshot(document.View, file.Sha256!);
    }

    /// <inheritdoc />
    public async Task<IAgyQuotaRepository.SaveResult> SaveAsync(
        AgyQuotaSnapshot.View view,
        string? expectedSha256,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(view);
        if (expectedSha256 is not null && !IsSha256(expectedSha256)) {
            throw new ArgumentException("The Antigravity quota snapshot hash is invalid.", nameof(expectedSha256));
        }

        if (!IsValidView(view)) {
            throw new ArgumentException("Antigravity quota snapshot is invalid.", nameof(view));
        }

        byte[] content = JsonSerializer.SerializeToUtf8Bytes(new QuotaDocument(1, view), JsonOptions);
        AtomicWriteResult write = await fileStore.SaveExpectedAsync(
            RelativePath,
            expectedSha256,
            content,
            IsValidDocument,
            cancellationToken
        );
        if (write.Status != AtomicWriteStatus.Saved) {
            return new IAgyQuotaRepository.SaveResult(false, null, true);
        }

        return new IAgyQuotaRepository.SaveResult(
            true,
            new IAgyQuotaRepository.Snapshot(view, write.Sha256!),
            false
        );
    }

    private static JsonSerializerOptions CreateJsonOptions() {
        // 沒有預設值的建構式參數視為必要欄位。缺少 remainingPercent 這類值型別欄位時，若不要求必要欄位，
        // 反序列化會填入 0 而被當成有效的 0%。
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) {
            WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        };
        options.Converters.Add(new JsonStringEnumConverter<AgyQuotaSnapshot.RefreshStatus>(JsonNamingPolicy.CamelCase));
        return options;
    }

    private static QuotaDocument? TryDeserialize(byte[] content) {
        try {
            return JsonSerializer.Deserialize<QuotaDocument>(content, JsonOptions);
        } catch (JsonException) {
            return null;
        }
    }

    private static bool IsValidDocument(byte[] content) {
        QuotaDocument? document = TryDeserialize(content);
        return document is not null
            && document.SchemaVersion == 1
            && document.View is not null
            && IsValidView(document.View);
    }

    private static bool IsValidView(AgyQuotaSnapshot.View view) {
        if (!Enum.IsDefined(view.Status)
            || view.Status == AgyQuotaSnapshot.RefreshStatus.Refreshing
            || (view.Message is not null && view.Message.Length > MaximumMessageLength)
            || view.FailureCount is < 0 or > MaximumFailureCount
            || (view.LastAttemptAtUtc is DateTimeOffset attempt && !IsUtc(attempt))
        ) {
            return false;
        }

        if (view.RetryAtUtc is DateTimeOffset retryAt) {
            if (!IsUtc(retryAt)
                || view.Status is not (AgyQuotaSnapshot.RefreshStatus.Stale
                    or AgyQuotaSnapshot.RefreshStatus.Error
                    or AgyQuotaSnapshot.RefreshStatus.Incomplete)
            ) {
                return false;
            }
        }

        if (view.Snapshot is null) {
            return view.Status is not (AgyQuotaSnapshot.RefreshStatus.Fresh or AgyQuotaSnapshot.RefreshStatus.Stale);
        }

        return IsValidSnapshot(view.Snapshot);
    }

    private static bool IsValidSnapshot(AgyQuotaSnapshot snapshot) {
        if (!IsUtc(snapshot.RetrievedAtUtc)
            || snapshot.Groups is null
            || snapshot.Groups.Count is < 1 or > MaximumGroups
        ) {
            return false;
        }

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (AgyQuotaSnapshot.Group? group in snapshot.Groups) {
            if (group is null
                || string.IsNullOrWhiteSpace(group.Name)
                || group.Name.Length > MaximumGroupNameLength
                || !names.Add(group.Name)
                || !IsValidWindow(group.FiveHour)
                || !IsValidWindow(group.Weekly)
            ) {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidWindow(AgyQuotaSnapshot.Window? window) {
        if (window is null
            || window.RemainingPercent is < 0 or > 100
            || window.IsFull != (window.RemainingPercent == 100)
            || (window.ResetsAtUtc is DateTimeOffset resetsAt && !IsUtc(resetsAt))
        ) {
            return false;
        }

        return true;
    }

    private static bool IsSha256(string value) {
        return value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    private static bool IsUtc(DateTimeOffset value) => value.Offset == TimeSpan.Zero;

    private sealed record QuotaDocument(int SchemaVersion, AgyQuotaSnapshot.View? View);
}
