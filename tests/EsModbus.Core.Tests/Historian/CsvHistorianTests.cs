using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Historian;

public sealed class CsvHistorianTests : IDisposable
{
    private static readonly DateTimeOffset At =
        new(2026, 8, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly TagKey Key = new("meter-1", "voltage");

    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private readonly FakeClock clock = new(At);

    private CsvHistorian Create(CsvHistorianOptions? options = null) =>
        new(root, "site-a", clock, options ?? new CsvHistorianOptions());

    private string[] ReadLines(string day = "20260804") =>
        File.ReadAllLines(Path.Combine(root, "site-a", $"{day}.csv"));

    private static TagSample Good(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void TheFirstRecordWritesAHeaderAndOneNarrowRow()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal("timestamp,device,tag,value,quality", lines[0]);
        Assert.Contains("meter-1,voltage,230.5,Good", lines[1]);
    }

    [Fact]
    public void TimestampsAreWrittenAsRoundTrippableUtc()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(1, At));
            historian.Flush();
        }

        Assert.StartsWith("2026-08-04T12:00:00", ReadLines()[1]);
    }

    [Fact]
    public void AnUnchangedValueIsNotRewritten()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(2, ReadLines().Length);
    }

    [Fact]
    public void AChangeSmallerThanTheDeadbandIsSuppressed()
    {
        var options = new CsvHistorianOptions { Deadband = 1.0 };

        using (CsvHistorian historian = Create(options))
        {
            historian.Record(Key, Good(230.0, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(232.0, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("232", lines[2]);
    }

    [Fact]
    public void AQualityChangeIsAlwaysWrittenEvenAtTheSameValue()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, new TagSample(230.5, null, TagQuality.Bad, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("Bad", lines[2]);
    }

    [Fact]
    public void TheHeartbeatWritesAnUnchangedValueOnceTheIntervalElapses()
    {
        var options = new CsvHistorianOptions { HeartbeatInterval = TimeSpan.FromMinutes(5) };

        using (CsvHistorian historian = Create(options))
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromMinutes(4));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            clock.Advance(TimeSpan.FromMinutes(2));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(3, ReadLines().Length);
    }

    [Fact]
    public void CrossingMidnightStartsANewDailyFile()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(1, At));
            clock.Advance(TimeSpan.FromHours(13));
            historian.Record(Key, Good(2, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(2, ReadLines("20260804").Length);
        Assert.Equal(2, ReadLines("20260805").Length);
    }

    [Fact]
    public void StringValuesAreQuotedAndEmbeddedQuotesDoubled()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(
                new TagKey("meter-1", "model"),
                new TagSample(double.NaN, "AC\"ME", TagQuality.Good, At));
            historian.Flush();
        }

        Assert.Contains("\"AC\"\"ME\"", ReadLines()[1]);
    }

    [Fact]
    public void WideExportWritesOneColumnPerTag()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("meter-1", "voltage"), Good(230.5, At));
        cache.Update(new TagKey("meter-1", "current"), Good(4.2, At));
        string path = Path.Combine(root, "export.csv");

        WideCsvExporter.Export(
            path,
            cache,
            [new TagKey("meter-1", "voltage"), new TagKey("meter-1", "current")],
            At);

        string[] lines = File.ReadAllLines(path);
        Assert.Equal("timestamp,meter-1/voltage,meter-1/current", lines[0]);
        Assert.Contains("230.5,4.2", lines[1]);
    }

    [Fact]
    public void RepeatedTextIsNotRewrittenButAChangedTextIsWritten()
    {
        var key = new TagKey("meter-1", "model");

        using (CsvHistorian historian = Create())
        {
            historian.Record(key, new TagSample(double.NaN, "ACME", TagQuality.Good, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(key, new TagSample(double.NaN, "ACME", TagQuality.Good, clock.UtcNow));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(key, new TagSample(double.NaN, "ACME-2", TagQuality.Good, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("ACME-2", lines[2]);
    }

    [Fact]
    public void ATextTagsQualityChangeIsWrittenEvenWhenTextIsUnchanged()
    {
        var key = new TagKey("meter-1", "model");

        using (CsvHistorian historian = Create())
        {
            historian.Record(key, new TagSample(double.NaN, "ACME", TagQuality.Good, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(key, new TagSample(double.NaN, "ACME", TagQuality.Bad, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("Bad", lines[2]);
    }

    [Fact]
    public void ConsecutiveBadNaNSamplesAreNotRewrittenUntilTheHeartbeatElapses()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, TagSample.Bad(At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, TagSample.Bad(clock.UtcNow));
            clock.Advance(TimeSpan.FromMinutes(5));
            historian.Record(Key, TagSample.Bad(clock.UtcNow));
            historian.Flush();
        }

        // header + first write + heartbeat write. If the second (unchanged NaN)
        // record were not deduplicated, this would be 4.
        Assert.Equal(3, ReadLines().Length);
    }

    [Fact]
    public void ATransitionBetweenNaNAndANumberIsAlwaysWritten()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, TagSample.Bad(At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, new TagSample(230.5, null, TagQuality.Bad, clock.UtcNow));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, new TagSample(double.NaN, null, TagQuality.Bad, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(4, ReadLines().Length);
    }

    [Fact]
    public void RecordAfterDisposeThrowsObjectDisposedException()
    {
        CsvHistorian historian = Create();
        historian.Record(Key, Good(230.5, At));
        historian.Dispose();

        Assert.Throws<ObjectDisposedException>(() => historian.Record(Key, Good(231.0, At)));
    }

    [Fact]
    public void FlushAfterDisposeThrowsObjectDisposedException()
    {
        CsvHistorian historian = Create();
        historian.Record(Key, Good(230.5, At));
        historian.Dispose();

        Assert.Throws<ObjectDisposedException>(() => historian.Flush());
    }

    [Fact]
    public void AValueContainingOnlyACarriageReturnIsQuoted()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(
                new TagKey("meter-1", "model"),
                new TagSample(double.NaN, "AC\rME", TagQuality.Good, At));
            historian.Flush();
        }

        string content = File.ReadAllText(Path.Combine(root, "site-a", "20260804.csv"));
        Assert.Contains("\"AC\rME\"", content);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
