using EsModbus.Core.Time;

namespace EsModbus.Core.Diagnostics;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

public readonly record struct LogEntry(
    DateTimeOffset TimestampUtc,
    LogLevel Level,
    string Source,
    string Message);

/// <summary>Bounded ring, so an unattended overnight run cannot exhaust memory.</summary>
public sealed class LogSink(int capacity, IClock clock)
{
    private readonly object gate = new();
    private readonly Queue<LogEntry> entries = new();

    public event EventHandler<LogEntry>? Written;

    public void Write(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(clock.UtcNow, level, source, message);

        lock (gate)
        {
            entries.Enqueue(entry);

            while (entries.Count > capacity)
            {
                entries.Dequeue();
            }
        }

        Written?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (gate)
        {
            return [.. entries];
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
        }
    }
}
