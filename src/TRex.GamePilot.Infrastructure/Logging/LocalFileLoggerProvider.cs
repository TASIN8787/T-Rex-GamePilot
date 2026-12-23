using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Infrastructure.Diagnostics;

namespace TRex.GamePilot.Infrastructure.Logging;

/// <summary>
/// Minimal, bounded, thread-safe local log file provider writing daily redacted logs under local app data.
/// </summary>
public sealed class LocalFileLoggerProvider : ILoggerProvider
{
    private const int MaxRetainedLogFiles = 7;
    private const long MaxDailyLogBytes = 5L * 1024L * 1024L;
    private readonly IAppPaths _paths;
    private readonly ISystemClock _clock;
    private readonly LogLevel _minimumLevel;
    private readonly IPathRedactor _pathRedactor;
    private readonly Lock _writeLock = new();
    private bool _disposed;

    public LocalFileLoggerProvider(
        IAppPaths paths,
        ISystemClock clock,
        LogLevel minimumLevel = LogLevel.Information,
        IPathRedactor? pathRedactor = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(clock);

        _paths = paths;
        _clock = clock;
        _minimumLevel = minimumLevel;
        _pathRedactor = pathRedactor ?? new PersonalPathRedactor();
        _paths.EnsureDirectoriesExist();
        PruneOldLogFiles();
    }

    public ILogger CreateLogger(string categoryName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new LocalFileLogger(this, categoryName);
    }

    internal bool IsEnabled(LogLevel logLevel) => !_disposed && logLevel >= _minimumLevel && logLevel != LogLevel.None;

    internal void WriteEntry(LogLevel logLevel, string categoryName, EventId eventId, string message, Exception? exception)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var now = _clock.UtcNow;
        var fileName = $"gamepilot-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log";
        var fullPath = Path.Combine(_paths.LogsDirectory, fileName);

        var builder = new StringBuilder(256);
        builder.Append(now.ToString("O", CultureInfo.InvariantCulture));
        builder.Append(" [");
        builder.Append(logLevel);
        builder.Append("] ");
        builder.Append(categoryName);
        if (eventId.Id != 0)
        {
            builder.Append(" (");
            builder.Append(eventId.Id);
            builder.Append(')');
        }

        builder.Append(": ");
        builder.AppendLine(_pathRedactor.RedactPersonalPaths(message));

        if (exception is not null)
        {
            builder.AppendLine(_pathRedactor.RedactPersonalPaths(exception.ToString()));
        }

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (File.Exists(fullPath) && new FileInfo(fullPath).Length >= MaxDailyLogBytes)
                {
                    return;
                }

                File.AppendAllText(fullPath, builder.ToString(), Encoding.UTF8);
            }
            catch (IOException)
            {
                // Avoid crashing host application if local log file is transiently locked.
            }
            catch (UnauthorizedAccessException)
            {
                // Avoid crashing host application if log directory permissions change at runtime.
            }
        }
    }

    private void PruneOldLogFiles()
    {
        try
        {
            var files = new DirectoryInfo(_paths.LogsDirectory)
                .EnumerateFiles("gamepilot-*.log")
                .OrderByDescending(static f => f.Name, StringComparer.Ordinal)
                .Skip(MaxRetainedLogFiles);

            foreach (var file in files)
            {
                try
                {
                    file.Delete();
                }
                catch (IOException)
                {
                    // Ignore transiently locked historical log file.
                }
            }
        }
        catch (IOException)
        {
            // Non-fatal during startup pruning.
        }
        catch (UnauthorizedAccessException)
        {
            // Non-fatal during startup pruning.
        }
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            _disposed = true;
        }
    }

    private sealed class LocalFileLogger(LocalFileLoggerProvider provider, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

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

            var message = formatter(state, exception);
            provider.WriteEntry(logLevel, categoryName, eventId, message, exception);
        }
    }
}
