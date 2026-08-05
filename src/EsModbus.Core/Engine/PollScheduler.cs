using EsModbus.Core.Time;

namespace EsModbus.Core.Engine;

/// <summary>
/// Decides which poll groups are due. Back-off is per key, so one dead register
/// block does not slow down the rest of the device.
/// </summary>
public sealed class PollScheduler
{
    private sealed class Entry(TimeSpan interval, DateTimeOffset nextDue)
    {
        public TimeSpan Interval { get; } = interval;

        public DateTimeOffset NextDue { get; set; } = nextDue;

        public long BackoffMultiplier { get; set; } = 1;
    }

    private readonly IClock clock;
    private readonly TimeSpan maxBackoff;
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = [];

    public PollScheduler(IClock clock, TimeSpan maxBackoff)
    {
        if (maxBackoff <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxBackoff), "maxBackoff must be positive");

        if (maxBackoff > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(maxBackoff), "maxBackoff must not exceed 1 day");

        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.maxBackoff = maxBackoff;
    }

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
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "interval must be positive");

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
                entry.NextDue = clock.UtcNow + EffectiveInterval(entry);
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

            // Only double if we haven't reached the cap yet
            TimeSpan currentEffective = EffectiveInterval(entry);
            if (currentEffective < maxBackoff)
            {
                entry.BackoffMultiplier *= 2;
                entry.NextDue = clock.UtcNow + EffectiveInterval(entry);
            }
            else
            {
                entry.NextDue = clock.UtcNow + currentEffective;
            }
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
        // Cap at maxBackoff and defend against negative/zero from overflow
        TimeSpan clamped = scaled > maxBackoff ? maxBackoff : scaled;
        return clamped > TimeSpan.Zero ? clamped : maxBackoff;
    }
}
