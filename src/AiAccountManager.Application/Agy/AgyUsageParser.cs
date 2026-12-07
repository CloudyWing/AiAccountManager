using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using CloudyWing.AiAccountManager.Application.Accounts;

namespace CloudyWing.AiAccountManager.Application.Agy;

/// <summary>
/// 將 <c>agy usage --json</c> 的輸出轉為額度快照。此格式不是 agy 的公開 API，
/// 解析採嚴格驗證，結構與預期不符時回報 <see cref="ParseOutcome.Incomplete" />，由呼叫端保留舊快照。
/// </summary>
public static class AgyUsageParser {
    private const int MaximumGroups = 8;
    private const int MaximumGroupNameLength = 100;
    private const string IncompleteMessage = "額度資料格式無法辨識。";

    /// <summary>
    /// 定義解析結果類別。
    /// </summary>
    public enum ParseOutcome {
        /// <summary>輸出完整且已轉為快照。</summary>
        Complete,

        /// <summary>agy 回報命令本身失敗。</summary>
        CliReportedFailure,

        /// <summary>輸出缺少必要欄位或數值不合法。</summary>
        Incomplete
    }

    /// <summary>
    /// 描述解析結果。
    /// </summary>
    /// <param name="Outcome">結果類別。</param>
    /// <param name="Snapshot">解析成功時的快照。</param>
    /// <param name="Message">不含 agy 輸出內容的固定說明。</param>
    public sealed record ParseResult(ParseOutcome Outcome, AgyQuotaSnapshot? Snapshot, string? Message);

    /// <summary>
    /// 解析 agy 額度輸出。
    /// </summary>
    /// <param name="root">輸出的根 JSON 元素。</param>
    /// <param name="retrievedAtUtc">擷取時間。</param>
    /// <returns>解析結果。</returns>
    public static ParseResult Parse(JsonElement root, DateTimeOffset retrievedAtUtc) {
        if (root.ValueKind != JsonValueKind.Object) {
            return Incomplete();
        }

        if (root.TryGetProperty("status", out JsonElement status)
            && (status.ValueKind != JsonValueKind.String
                || !string.Equals(status.GetString(), "SUCCESS", StringComparison.Ordinal))
        ) {
            return new ParseResult(ParseOutcome.CliReportedFailure, null, "agy 回報查詢失敗。");
        }

        if (!TryGetObject(root, "command", out JsonElement command)
            || !TryGetObject(command, "data", out JsonElement data)
            || !data.TryGetProperty("groups", out JsonElement groupElements)
            || groupElements.ValueKind != JsonValueKind.Array
        ) {
            return Incomplete();
        }

        int groupCount = groupElements.GetArrayLength();
        if (groupCount is < 1 or > MaximumGroups) {
            return Incomplete();
        }

        List<AgyQuotaSnapshot.Group> groups = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (JsonElement groupElement in groupElements.EnumerateArray()) {
            if (!TryParseGroup(groupElement, out AgyQuotaSnapshot.Group? group) || !names.Add(group.Name)) {
                return Incomplete();
            }

            groups.Add(group);
        }

        return new ParseResult(ParseOutcome.Complete, new AgyQuotaSnapshot(retrievedAtUtc, groups), null);
    }

    private static ParseResult Incomplete() {
        return new ParseResult(ParseOutcome.Incomplete, null, IncompleteMessage);
    }

    private static bool TryParseGroup(JsonElement element, [NotNullWhen(true)] out AgyQuotaSnapshot.Group? group) {
        group = null;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("name", out JsonElement nameElement)
            || nameElement.ValueKind != JsonValueKind.String
            || nameElement.GetString() is not string name
            || string.IsNullOrWhiteSpace(name)
            || name.Length > MaximumGroupNameLength
            || !element.TryGetProperty("buckets", out JsonElement buckets)
            || buckets.ValueKind != JsonValueKind.Array
        ) {
            return false;
        }

        AgyQuotaSnapshot.Window? fiveHour = null;
        AgyQuotaSnapshot.Window? weekly = null;
        foreach (JsonElement bucket in buckets.EnumerateArray()) {
            if (bucket.ValueKind != JsonValueKind.Object
                || !bucket.TryGetProperty("window", out JsonElement windowElement)
                || windowElement.ValueKind != JsonValueKind.String
            ) {
                return false;
            }

            string? windowName = windowElement.GetString();
            bool isFiveHour = string.Equals(windowName, "5h", StringComparison.Ordinal);
            bool isWeekly = string.Equals(windowName, "weekly", StringComparison.Ordinal);
            if (!isFiveHour && !isWeekly) {
                continue;
            }

            if (!TryParseWindow(bucket, out AgyQuotaSnapshot.Window? window)) {
                return false;
            }

            if (isFiveHour) {
                if (fiveHour is not null) {
                    return false;
                }

                fiveHour = window;
            } else {
                if (weekly is not null) {
                    return false;
                }

                weekly = window;
            }
        }

        if (fiveHour is null || weekly is null) {
            return false;
        }

        group = new AgyQuotaSnapshot.Group(name, fiveHour, weekly);
        return true;
    }

    private static bool TryParseWindow(JsonElement bucket, [NotNullWhen(true)] out AgyQuotaSnapshot.Window? window) {
        window = null;
        if (!bucket.TryGetProperty("remaining_fraction", out JsonElement fractionElement)
            || fractionElement.ValueKind != JsonValueKind.Number
            || !fractionElement.TryGetDouble(out double fraction)
            || !double.IsFinite(fraction)
            || fraction is < 0 or > 1
        ) {
            return false;
        }

        bool isFull = fraction >= 1.0;
        int percent = (int)Math.Round(fraction * 100, MidpointRounding.AwayFromZero);
        if (!isFull && percent == 100) {
            // 「100%」只對應完全未使用，因此尚有使用量時最多顯示 99%。
            percent = 99;
        }

        window = new AgyQuotaSnapshot.Window(percent, isFull, ParseResetTime(bucket));
        return true;
    }

    private static DateTimeOffset? ParseResetTime(JsonElement bucket) {
        if (!bucket.TryGetProperty("reset_time", out JsonElement resetElement)
            || resetElement.ValueKind != JsonValueKind.String
            || resetElement.GetString() is not string text
            || !DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset resetAt
            )
        ) {
            return null;
        }

        // agy 在未使用的視窗回報 Unix epoch 作為占位值，不是真實的重置時間。
        return resetAt > DateTimeOffset.UnixEpoch ? resetAt : null;
    }

    private static bool TryGetObject(JsonElement parent, string propertyName, out JsonElement value) {
        return parent.TryGetProperty(propertyName, out value) && value.ValueKind == JsonValueKind.Object;
    }
}
