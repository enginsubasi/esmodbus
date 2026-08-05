using EsModbus.Core.Time;

namespace EsModbus.Core.Engine;

/// <summary>
/// Decides which poll groups are due. Back-off is per key, so one dead register
/// block does not slow down the rest of the device.
/// </summary>
public sealed class PollScheduler(IClock clock, TimeSpan maxBackoff)
{
    private sealed class Entry(TimeSpan interval, DateTimeOffset nextDue)
    {
        public TimeSpan Interval { get; } = interval;

        public DateTimeOffset NextDue { get; set; } = nextDue;

        public int BackoffMultiplier { get; set; } = 1;
    }

    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = [];

    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (gate)
            {
                return [.. entries.Keys];
            }
        }
    }

    /// <summary>A new key is due at once, so a fresh channel starts polling immediately.</summary>
    public void Register(string key, TimeSpan interval)
    {
        lock (gate)
        {
            entries[key] = new Entry(interval, clock.UtcNow);
        }
    }

    public void Unregister(string key)
    {
        lock (gate)
        {
            entries.Remove(key);
        }
    }

    public IReadOnlyList<string> TakeDue()
    {
        DateTimeOffset now = clock.UtcNow;
        List<string> due = [];

        lock (gate)
        {
            foreach ((string key, Entry entry) in entries)
            {
                if (entry.NextDue <= now)
                {
                    due.Add(key);
                    entry.NextDue = now + EffectiveInterval(entry);
                }
            }
        }

        return due;
    }

    public void ReportSuccess(string key)
    {
        lock (gate)
        {
            if (entries.TryGetValue(key, out Entry? entry))
            {
                entry.BackoffMultiplier = 1;
                entry.NextDue = clock.UtcNow + entry.Interval;
            }
        }
    }

    public void ReportFailure(string key)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key, out Entry? entry))
            {
                return;
            }

            entry.BackoffMultiplier *= 2;
            entry.NextDue = clock.UtcNow + EffectiveInterval(entry);
        }
    }

    public TimeSpan TimeUntilNextDue()
    {
        DateTimeOffset now = clock.UtcNow;

        lock (gate)
        {
            if (entries.Count == 0)
            {
                return Timeout.InfiniteTimeSpan;
            }

            TimeSpan shortest = entries.Values.Min(entry => entry.NextDue - now);
            return shortest < TimeSpan.Zero ? TimeSpan.Zero : shortest;
        }
    }

    private TimeSpan EffectiveInterval(Entry entry)
    {
        TimeSpan scaled = entry.Interval * entry.BackoffMultiplier;
        return scaled > maxBackoff ? maxBackoff : scaled;
    }
}
