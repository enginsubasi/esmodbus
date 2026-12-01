using EsModbus.Core.Profiles;

namespace EsModbus.Core.Engine;

/// <summary>What a burst reads: one tag on one device, as often as <see cref="Interval"/> allows.</summary>
/// <param name="Interval">
/// Time from the start of one read to the start of the next. <see cref="TimeSpan.Zero"/>
/// means back to back, separated only by the inter-frame silence the bus requires.
/// </param>
public sealed record BurstRequest(string DeviceInstanceId, TagDefinition Tag, TimeSpan Interval);

public readonly record struct BurstSample(DateTimeOffset TimestampUtc, double Value);

/// <summary>
/// The samples one burst produced. Written by the channel worker's thread, read by
/// the UI, so every member goes through <see cref="gate"/>. Separate from
/// <c>TagCache</c> and <c>TrendBuffer</c> on purpose: a burst can produce hundreds
/// of samples a second, and none of them belong in the historian's archive.
/// </summary>
public sealed class BurstBuffer(int capacity = BurstBuffer.DefaultCapacity)
{
    /// <summary>About a minute of back-to-back reads at 115200 baud.</summary>
    public const int DefaultCapacity = 50_000;

    private readonly object gate = new();
    private readonly BurstSample[] ring = new BurstSample[capacity];
    private int start;
    private int count;
    private long samples;
    private long errors;
    private string lastError = string.Empty;

    public long SampleCount
    {
        get
        {
            lock (gate)
            {
                return samples;
            }
        }
    }

    /// <summary>Failed reads. A burst never retries; a failed read is counted and the next one goes out.</summary>
    public long ErrorCount
    {
        get
        {
            lock (gate)
            {
                return errors;
            }
        }
    }

    public string LastError
    {
        get
        {
            lock (gate)
            {
                return lastError;
            }
        }
    }

    public void Add(BurstSample sample)
    {
        lock (gate)
        {
            ring[(start + count) % ring.Length] = sample;

            if (count < ring.Length)
            {
                count++;
            }
            else
            {
                start = (start + 1) % ring.Length;
            }

            samples++;
        }
    }

    public void AddError(string message)
    {
        lock (gate)
        {
            errors++;
            lastError = message;
        }
    }

    /// <summary>The samples newer than <paramref name="sinceUtc"/>, oldest first.</summary>
    public IReadOnlyList<BurstSample> Since(DateTimeOffset sinceUtc)
    {
        lock (gate)
        {
            List<BurstSample> result = [];

            for (int i = 0; i < count; i++)
            {
                BurstSample sample = ring[(start + i) % ring.Length];

                if (sample.TimestampUtc > sinceUtc)
                {
                    result.Add(sample);
                }
            }

            return result;
        }
    }
}
