using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// In-memory ring of recent samples per tag, the data source for trend charts.
/// Bounded twice: by age and by count, so a fast poll group cannot exhaust memory
/// over a long shift. Nothing here survives a restart.
/// </summary>
public sealed class TrendBuffer(TimeSpan window, int maxSamplesPerTag)
{
    private readonly object gate = new();
    private readonly Dictionary<TagKey, Queue<TagSample>> series = [];

    public int TagCount
    {
        get
        {
            lock (gate)
            {
                return series.Count;
            }
        }
    }

    public void Add(TagKey key, TagSample sample)
    {
        lock (gate)
        {
            if (!series.TryGetValue(key, out Queue<TagSample>? queue))
            {
                queue = new Queue<TagSample>();
                series[key] = queue;
            }

            queue.Enqueue(sample);
            Trim(queue, sample.TimestampUtc);
        }
    }

    public IReadOnlyList<TagSample> GetSeries(TagKey key)
    {
        lock (gate)
        {
            return series.TryGetValue(key, out Queue<TagSample>? queue) ? [.. queue] : [];
        }
    }

    public void Prune(DateTimeOffset utcNow)
    {
        lock (gate)
        {
            foreach (Queue<TagSample> queue in series.Values)
            {
                Trim(queue, utcNow);
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            series.Clear();
        }
    }

    private void Trim(Queue<TagSample> queue, DateTimeOffset utcNow)
    {
        while (queue.Count > 0 && utcNow - queue.Peek().TimestampUtc > window)
        {
            queue.Dequeue();
        }

        while (queue.Count > maxSamplesPerTag)
        {
            queue.Dequeue();
        }
    }
}
