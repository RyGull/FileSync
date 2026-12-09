namespace Mirrorline.Core;

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Source, string Message)
{
    public override string ToString() =>
        $"{Time:yyyy-MM-dd HH:mm:ss} [{Level.ToString().ToUpperInvariant()[..4]}] {(Source.Length > 0 ? Source + ": " : "")}{Message}";
}

public interface ILog
{
    void Write(LogLevel level, string source, string message);
}

public static class LogExtensions
{
    public static void Info(this ILog log, string source, string message) => log.Write(LogLevel.Info, source, message);
    public static void Warn(this ILog log, string source, string message) => log.Write(LogLevel.Warning, source, message);
    public static void Error(this ILog log, string source, string message) => log.Write(LogLevel.Error, source, message);
}

/// <summary>Writes daily log files and raises an event for live display. Thread-safe.</summary>
public sealed class FileLog : ILog
{
    private readonly object _lock = new();
    private readonly string? _directory;
    private readonly int _keepDays;

    public event Action<LogEntry>? EntryWritten;

    public FileLog(string? directory, int keepDays = 14)
    {
        _directory = directory;
        _keepDays = keepDays;
        if (_directory != null)
        {
            Directory.CreateDirectory(_directory);
            PurgeOldLogs();
        }
    }

    public void Write(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, source, message);
        if (_directory != null)
        {
            lock (_lock)
            {
                try
                {
                    File.AppendAllText(Path.Combine(_directory, $"mirrorline-{entry.Time:yyyyMMdd}.log"), entry + Environment.NewLine);
                }
                catch (IOException)
                {
                    // Logging must never break syncing.
                }
            }
        }
        EntryWritten?.Invoke(entry);
    }

    private void PurgeOldLogs()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-_keepDays);
            foreach (var file in Directory.EnumerateFiles(_directory!, "mirrorline-*.log"))
                if (File.GetLastWriteTime(file) < cutoff)
                    File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();
    public void Write(LogLevel level, string source, string message) { }
}
