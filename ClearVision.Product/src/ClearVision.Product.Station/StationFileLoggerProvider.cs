using System.Text;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Station;

internal sealed class StationFileLoggerProvider : ILoggerProvider
{
    private const int DefaultRetainedDays = 14;

    private readonly string _logDirectory;
    private readonly LogLevel _minimumLevel;
    private readonly object _writeGate = new();
    private DateOnly _lastCleanupDate;
    private bool _disposed;

    public StationFileLoggerProvider(string logDirectory, LogLevel minimumLevel = LogLevel.Information)
    {
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearVisionStation",
                "logs")
            : logDirectory;
        _minimumLevel = minimumLevel;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new StationFileLogger(this, categoryName);
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            _disposed = true;
        }
    }

    internal bool IsEnabled(LogLevel logLevel) => !_disposed && logLevel >= _minimumLevel && logLevel != LogLevel.None;

    internal void WriteEntry(LogLevel logLevel, string categoryName, EventId eventId, string message, Exception? exception)
    {
        var now = DateTimeOffset.Now;
        var builder = new StringBuilder(256);
        builder.Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
            .Append(" [").Append(FormatLevel(logLevel)).Append("] ")
            .Append(categoryName);
        if (eventId.Id != 0)
        {
            builder.Append('(').Append(eventId.Id).Append(')');
        }

        builder.Append(": ").AppendLine(message);
        if (exception != null)
        {
            builder.AppendLine(exception.ToString());
        }

        var line = builder.ToString();
        lock (_writeGate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_logDirectory);
                var today = DateOnly.FromDateTime(now.DateTime);
                if (_lastCleanupDate != today)
                {
                    _lastCleanupDate = today;
                    CleanupExpiredFilesLocked(today);
                }

                var filePath = Path.Combine(_logDirectory, $"station-{today:yyyyMMdd}.log");
                using var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(line);
            }
            catch
            {
                // 文件日志写入失败不得影响工站主检测或同步流程
            }
        }
    }

    private void CleanupExpiredFilesLocked(DateOnly today)
    {
        try
        {
            var cutoffUtc = DateTime.UtcNow.AddDays(-DefaultRetainedDays);
            foreach (var path in Directory.EnumerateFiles(_logDirectory, "station-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoffUtc)
                    {
                        File.Delete(path);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static string FormatLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "INF"
    };

    private sealed class StationFileLogger(StationFileLoggerProvider provider, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception == null)
            {
                return;
            }

            provider.WriteEntry(logLevel, categoryName, eventId, message, exception);
        }
    }
}
