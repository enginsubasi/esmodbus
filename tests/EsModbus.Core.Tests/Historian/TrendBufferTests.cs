using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Historian;

public class TrendBufferTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static readonly TagKey Key = new("d1", "voltage");

    private static TagSample Sample(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void SamplesComeBackInInsertionOrder()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(Key, Sample(2, At.AddSeconds(1)));

        Assert.Equal([1, 2], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void AnUnknownTagReturnsAnEmptySeries()
    {
        Assert.Empty(new TrendBuffer(TimeSpan.FromMinutes(60), 1000).GetSeries(Key));
    }

    [Fact]
    public void SamplesOlderThanTheWindowAreDroppedOnAdd()
    {
        var buffer = new TrendBuffer(TimeSpan.FromSeconds(10), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(Key, Sample(2, At.AddSeconds(20)));

        Assert.Equal([2], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void TheSampleCapEvictsTheOldestFirst()
    {
        var buffer = new TrendBuffer(TimeSpan.FromHours(1), maxSamplesPerTag: 3);

        for (int i = 0; i < 5; i++)
        {
            buffer.Add(Key, Sample(i, At.AddSeconds(i)));
        }

        Assert.Equal([2, 3, 4], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void PruneDropsExpiredSamplesForEveryTag()
    {
        var buffer = new TrendBuffer(TimeSpan.FromSeconds(10), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(new TagKey("d2", "current"), Sample(2, At));

        buffer.Prune(At.AddSeconds(30));

        Assert.Empty(buffer.GetSeries(Key));
        Assert.Empty(buffer.GetSeries(new TagKey("d2", "current")));
    }

    [Fact]
    public void ClearDropsEverything()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));

        buffer.Clear();

        Assert.Equal(0, buffer.TagCount);
    }

    [Fact]
    public void GetSeriesReturnsASnapshotUnaffectedByLaterAdds()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));

        IReadOnlyList<TagSample> snapshot = buffer.GetSeries(Key);
        buffer.Add(Key, Sample(2, At.AddSeconds(1)));

        Assert.Single(snapshot);
    }
}
