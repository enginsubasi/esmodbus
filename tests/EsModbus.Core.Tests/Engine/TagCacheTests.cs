using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Engine;

public class TagCacheTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static TagSample Good(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void UpdateThenTryGetReturnsTheSample()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "voltage");

        cache.Update(key, Good(230.5, At));

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(230.5, sample.Value);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void TryGetReturnsFalseForAnUnknownKey()
    {
        Assert.False(new TagCache().TryGet(new TagKey("d1", "missing"), out _));
    }

    [Fact]
    public void UpdateManyRaisesChangedOnceForTheWholeBatch()
    {
        var cache = new TagCache();
        int raised = 0;
        int reported = 0;

        cache.Changed += (_, e) =>
        {
            raised++;
            reported += e.Keys.Count;
        };

        cache.UpdateMany(
        [
            new(new TagKey("d1", "a"), Good(1, At)),
            new(new TagKey("d1", "b"), Good(2, At)),
            new(new TagKey("d1", "c"), Good(3, At)),
        ]);

        Assert.Equal(1, raised);
        Assert.Equal(3, reported);
    }

    [Fact]
    public void MarkBadPreservesTheLastValueButDowngradesQuality()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "voltage");
        cache.Update(key, Good(230.5, At));

        cache.MarkBad([key], At.AddSeconds(5));

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(230.5, sample.Value);
        Assert.Equal(TagQuality.Bad, sample.Quality);
        Assert.Equal(At.AddSeconds(5), sample.TimestampUtc);
    }

    [Fact]
    public void MarkBadOnAnUnknownKeyCreatesABadEntry()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "never-read");

        cache.MarkBad([key], At);

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
        Assert.True(double.IsNaN(sample.Value));
    }

    [Fact]
    public void MarkStaleOlderThanDowngradesOnlyGoodSamplesPastTheAge()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("d1", "fresh"), Good(1, At.AddSeconds(9)));
        cache.Update(new TagKey("d1", "old"), Good(2, At));

        int changed = cache.MarkStaleOlderThan(TimeSpan.FromSeconds(5), At.AddSeconds(10));

        Assert.Equal(1, changed);
        Assert.True(cache.TryGet(new TagKey("d1", "old"), out TagSample stale));
        Assert.Equal(TagQuality.Stale, stale.Quality);
        Assert.Equal(2, stale.Value);
        Assert.True(cache.TryGet(new TagKey("d1", "fresh"), out TagSample fresh));
        Assert.Equal(TagQuality.Good, fresh.Quality);
    }

    [Fact]
    public void MarkStaleOlderThanLeavesBadSamplesAlone()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "broken");
        cache.MarkBad([key], At);

        Assert.Equal(0, cache.MarkStaleOlderThan(TimeSpan.FromSeconds(1), At.AddSeconds(10)));
        cache.TryGet(key, out TagSample sample);
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void KeysReturnsASnapshotThatLaterUpdatesDoNotMutate()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("d1", "a"), Good(1, At));

        IReadOnlyList<TagKey> snapshot = cache.Keys;
        cache.Update(new TagKey("d1", "b"), Good(2, At));

        Assert.Single(snapshot);
        Assert.Equal(2, cache.Keys.Count);
    }
}
