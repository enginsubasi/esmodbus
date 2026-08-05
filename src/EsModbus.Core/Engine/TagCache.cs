using EsModbus.Core.Values;

namespace EsModbus.Core.Engine;

/// <summary>
/// Current value and quality for every tag. Written by channel worker threads,
/// read by the UI thread, so every operation is locked. <see cref="Changed"/>
/// fires once per batch rather than once per tag.
/// </summary>
public sealed class TagCache
{
    private readonly object gate = new();
    private readonly Dictionary<TagKey, TagSample> samples = [];

    public event EventHandler<TagChangedEventArgs>? Changed;

    public IReadOnlyList<TagKey> Keys
    {
        get
        {
            lock (gate)
            {
                return [.. samples.Keys];
            }
        }
    }

    public void Update(TagKey key, TagSample sample) => UpdateMany([new(key, sample)]);

    public void UpdateMany(IEnumerable<KeyValuePair<TagKey, TagSample>> updates)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach ((TagKey key, TagSample sample) in updates)
            {
                samples[key] = sample;
                touched.Add(key);
            }
        }

        Raise(touched);
    }

    /// <summary>
    /// Keeps the last known value but downgrades quality, so the UI can show what
    /// the value was while making clear it is no longer trustworthy.
    /// </summary>
    public void MarkBad(IEnumerable<TagKey> keys, DateTimeOffset utcNow)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach (TagKey key in keys)
            {
                samples[key] = samples.TryGetValue(key, out TagSample previous)
                    ? previous with { Quality = TagQuality.Bad, TimestampUtc = utcNow }
                    : TagSample.Bad(utcNow);

                touched.Add(key);
            }
        }

        Raise(touched);
    }

    public int MarkStaleOlderThan(TimeSpan maxAge, DateTimeOffset utcNow)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach ((TagKey key, TagSample sample) in samples.ToList())
            {
                if (sample.Quality == TagQuality.Good && utcNow - sample.TimestampUtc > maxAge)
                {
                    samples[key] = sample with { Quality = TagQuality.Stale };
                    touched.Add(key);
                }
            }
        }

        Raise(touched);
        return touched.Count;
    }

    public bool TryGet(TagKey key, out TagSample sample)
    {
        lock (gate)
        {
            return samples.TryGetValue(key, out sample);
        }
    }

    private void Raise(List<TagKey> touched)
    {
        if (touched.Count > 0)
        {
            Changed?.Invoke(this, new TagChangedEventArgs(touched));
        }
    }
}
