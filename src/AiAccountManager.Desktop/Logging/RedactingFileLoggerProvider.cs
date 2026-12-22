using System.IO;
using CloudyWing.DesktopKit.Core;
using Microsoft.Extensions.Logging;

namespace CloudyWing.AiAccountManager.Desktop.Logging;

/// <summary>
/// 遮蔽敏感內容後，把記錄寫入資料目錄的 <c>logs\app.log</c>。
/// </summary>
/// <remarks>
/// <c>CloudyWing.</c> 開頭的類別記錄 <see cref="LogLevel.Information"/> 以上，其他類別只記錄
/// <see cref="LogLevel.Warning"/> 以上。第一次寫入前先建立套用存取限制的資料目錄，建構時不做任何 I/O。
/// </remarks>
public sealed class RedactingFileLoggerProvider : ILoggerProvider {
    private const long DefaultMaxFileBytes = 1024 * 1024;
    private const int RetainedFileCount = 3;

    private readonly UserDataDirectory directory;
    private readonly long maxFileBytes;
    private readonly Lock gate = new();
    private FileLoggerProvider? inner;
    private bool disposed;

    /// <summary>
    /// 建立寫入指定資料目錄的記錄提供者。
    /// </summary>
    /// <param name="directory">使用者資料目錄。</param>
    /// <param name="maxFileBytes">單一記錄檔的大小上限。</param>
    public RedactingFileLoggerProvider(UserDataDirectory directory, long maxFileBytes = DefaultMaxFileBytes) {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        this.directory = directory;
        this.maxFileBytes = maxFileBytes;
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) {
        ArgumentNullException.ThrowIfNull(categoryName);
        return new RedactingLogger(this, categoryName);
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (gate) {
            disposed = true;
            inner?.Dispose();
            inner = null;
        }
    }

    private FileLoggerProvider? GetInner() {
        lock (gate) {
            if (disposed || inner is not null) {
                return inner;
            }

            try {
                string root = directory.EnsureCreated();
                inner = new FileLoggerProvider(new FileLoggerOptions {
                    FilePath = Path.Combine(root, "logs", "app.log"),
                    MaxFileBytes = maxFileBytes,
                    RetainedFileCount = RetainedFileCount,
                    // 例外訊息可能含帳號資料，只寫型別、HResult 與堆疊。
                    ExceptionFormatter = LogRedactor.Summarize
                });
            } catch (Exception) {
                // 記錄不得讓呼叫端失敗。略過這一筆且不建立任何目錄，下一筆再試。
            }

            return inner;
        }
    }

    private sealed class RedactingLogger : ILogger {
        private readonly RedactingFileLoggerProvider provider;
        private readonly string categoryName;
        private readonly LogLevel minimumLevel;

        public RedactingLogger(RedactingFileLoggerProvider provider, string categoryName) {
            this.provider = provider;
            this.categoryName = categoryName;
            minimumLevel = categoryName.StartsWith("CloudyWing.", StringComparison.Ordinal)
                ? LogLevel.Information
                : LogLevel.Warning;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= minimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel) || provider.GetInner() is not { } target) {
                return;
            }

            // 格式化函式可能把例外文字併入訊息，因此傳入 null，例外另交給 ExceptionFormatter。
            string message = LogRedactor.Redact(formatter(state, null) ?? "");
            target.CreateLogger(categoryName).Log(logLevel, eventId, message, exception, static (text, _) => text);
        }
    }
}
