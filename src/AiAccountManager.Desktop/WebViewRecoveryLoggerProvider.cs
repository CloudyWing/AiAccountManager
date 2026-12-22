using System.Globalization;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Desktop;

/// <summary>
/// 把套件 WebView 宿主的復原事件寫入既有的 <c>logs\webview-recovery.log</c>。
/// </summary>
/// <remarks>
/// 只記錄事件編號、例外型別與 HResult，不寫入訊息內容，因為訊息可能含路徑或頁面位置。
/// </remarks>
public sealed class WebViewRecoveryLoggerProvider : ILoggerProvider {
    /// <summary>接收記錄的類別名稱。</summary>
    public const string CategoryName = "CloudyWing.DesktopKit.Wpf.BlazorWebViewHost";

    private readonly UserDataDirectory directory;
    private readonly Func<DateTimeOffset>? now;
    private readonly Lock gate = new();
    private WebViewRecoveryLog? log;

    /// <summary>
    /// 建立寫入指定資料目錄的記錄提供者。
    /// </summary>
    /// <param name="directory">使用者資料目錄。</param>
    /// <param name="now">取得目前時間；未指定時使用系統時間。</param>
    public WebViewRecoveryLoggerProvider(UserDataDirectory directory, Func<DateTimeOffset>? now = null) {
        ArgumentNullException.ThrowIfNull(directory);
        this.directory = directory;
        this.now = now;
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) {
        return new RecoveryLogger(this, string.Equals(categoryName, CategoryName, StringComparison.Ordinal));
    }

    /// <inheritdoc/>
    public void Dispose() {
    }

    private void Write(string eventText) {
        WebViewRecoveryLog? target;
        lock (gate) {
            if (log is null) {
                try {
                    log = new WebViewRecoveryLog(directory.EnsureCreated(), now);
                } catch (Exception) {
                    // 記錄不得讓呼叫端失敗。略過這一筆且不建立任何目錄，下一筆再試。
                    return;
                }
            }

            target = log;
        }

        target.Write(eventText);
    }

    private sealed class RecoveryLogger : ILogger {
        private readonly WebViewRecoveryLoggerProvider provider;
        private readonly bool isAccepted;

        public RecoveryLogger(WebViewRecoveryLoggerProvider provider, bool isAccepted) {
            this.provider = provider;
            this.isAccepted = isAccepted;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) {
            return isAccepted && logLevel != LogLevel.None && logLevel >= LogLevel.Information;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) {
            if (!IsEnabled(logLevel)) {
                return;
            }

            string text = "webview-event:" + eventId.Id.ToString(CultureInfo.InvariantCulture);
            if (exception is not null) {
                text += ":" + exception.GetType().FullName + ":0x"
                    + exception.HResult.ToString("X8", CultureInfo.InvariantCulture);
            }

            provider.Write(text);
        }
    }
}
