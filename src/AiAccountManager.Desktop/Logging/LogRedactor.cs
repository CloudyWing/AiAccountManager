using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudyWing.AiAccountManager.Desktop.Logging;

/// <summary>
/// 移除寫入記錄檔前的敏感文字。
/// </summary>
/// <remarks>
/// 以樣式取代只是第二道防線，不作為把帳號物件、授權回應或 HTTP 標頭寫入記錄的理由。
/// </remarks>
public static partial class LogRedactor {
    private const string Replacement = "[redacted]";

    /// <summary>
    /// 把電子郵件、JWT、Bearer 權杖、<c>sk-</c> 金鑰與 Cookie 內容取代為 <c>[redacted]</c>。
    /// </summary>
    /// <param name="message">原始訊息。</param>
    /// <returns>取代後的訊息。</returns>
    public static string Redact(string message) {
        ArgumentNullException.ThrowIfNull(message);
        // Cookie 的內容延伸到行尾，先處理，避免其中的值被其他樣式切成部分保留。
        string result = JsonCookiePattern().Replace(message, "$1" + Replacement);
        result = CookiePattern().Replace(result, "$1" + Replacement);
        result = BearerPattern().Replace(result, "$1" + Replacement);
        result = JwtPattern().Replace(result, Replacement);
        result = ApiKeyPattern().Replace(result, Replacement);
        return EmailPattern().Replace(result, Replacement);
    }

    /// <summary>
    /// 把例外整理為各層的型別、HResult 與堆疊，不含訊息、附加資料與檔案路徑。
    /// </summary>
    /// <param name="exception">要整理的例外。</param>
    /// <returns>多行摘要。</returns>
    public static string Summarize(Exception exception) {
        ArgumentNullException.ThrowIfNull(exception);
        StringBuilder summary = new();
        Append(summary, exception);
        return summary.ToString().TrimEnd();
    }

    private static void Append(StringBuilder summary, Exception exception) {
        summary.Append(exception.GetType().FullName)
            .Append(" 0x")
            .AppendLine(exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
        // 不讀取檔案資訊，堆疊才不會帶出建置機器或使用者的路徑。
        summary.AppendLine(new StackTrace(exception, fNeedFileInfo: false).ToString().TrimEnd());
        IEnumerable<Exception> inners = exception is AggregateException aggregate
            ? aggregate.InnerExceptions
            : exception.InnerException is { } inner ? [inner] : [];
        foreach (Exception child in inners) {
            summary.Append("---> ");
            Append(summary, child);
        }
    }

    // JSON 寫法的名稱與冒號之間隔著引號；只取代字串值，保留引號與後面的欄位。
    [GeneratedRegex(@"(""(?:Set-)?Cookie""\s*:\s*"")(?:\\.|[^""\\\r\n])+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonCookiePattern();

    [GeneratedRegex(@"((?:Set-)?Cookie\s*[:=]\s*)[^\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CookiePattern();

    [GeneratedRegex(@"(Bearer\s+)[^\s""',;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant)]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"sk-[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyPattern();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
