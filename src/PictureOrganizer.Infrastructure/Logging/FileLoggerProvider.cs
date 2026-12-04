using Microsoft.Extensions.Logging;

namespace PictureOrganizer.Infrastructure.Logging;

/// <summary>
/// Minimal local file logger. Writes one line per entry to a date-based file inside the logs directory.
/// Privacy rules: this provider must never receive image bytes, embeddings, tokens, or secrets.
/// Callers are responsible for what they log; see docs/security-and-privacy.md.
/// Known limitation: one process-wide lock, acceptable for Milestone 0 volumes.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logsDirectory;
    private readonly object _gate = new();
    private bool _disposed;

    public FileLoggerProvider(string logsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logsDirectory);
        _logsDirectory = logsDirectory;
    }

    public ILogger CreateLogger(string categoryName) =>
        new FileLogger(this, categoryName);

    public void Dispose() => _disposed = true;

    private void Write(LogLevel logLevel, string category, string message, Exception? exception)
    {
        if (_disposed)
        {
            return;
        }

        var timestamp = DateTime.UtcNow.ToString("O");
        var line = $"{timestamp} [{logLevel}] {category}: {message}";
        if (exception is not null)
        {
            line += Environment.NewLine + exception;
        }

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                var fileName = $"app-{DateTime.UtcNow:yyyyMMdd}.log";
                File.AppendAllText(Path.Combine(_logsDirectory, fileName), line + Environment.NewLine);
            }
        }
        catch (IOException)
        {
            // Never let logging failures crash the application.
        }
        catch (UnauthorizedAccessException)
        {
            // Ditto: a broken log destination must not take the app down.
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string categoryName) : ILogger
    {
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            if (!IsEnabled(logLevel))
            {
                return;
            }

            owner.Write(logLevel, categoryName, formatter(state, exception), exception);
        }
    }
}
