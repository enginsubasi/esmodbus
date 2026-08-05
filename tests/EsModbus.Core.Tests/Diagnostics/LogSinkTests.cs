using EsModbus.Core.Diagnostics;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Diagnostics;

public class LogSinkTests
{
    private static LogSink Create(int capacity = 100) =>
        new(capacity, new FakeClock(DateTimeOffset.UnixEpoch));

    [Fact]
    public void WrittenEntriesComeBackInOrder()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "bus-1", "Connected.");
        sink.Write(LogLevel.Error, "bus-1", "Port lost.");

        IReadOnlyList<LogEntry> entries = sink.Snapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Connected.", entries[0].Message);
        Assert.Equal(LogLevel.Error, entries[1].Level);
    }

    [Fact]
    public void TheRingDropsTheOldestEntryPastCapacity()
    {
        LogSink sink = Create(capacity: 3);

        for (int i = 0; i < 5; i++)
        {
            sink.Write(LogLevel.Info, "s", i.ToString());
        }

        Assert.Equal(["2", "3", "4"], sink.Snapshot().Select(e => e.Message));
    }

    [Fact]
    public void WritingRaisesTheWrittenEvent()
    {
        LogSink sink = Create();
        LogEntry? seen = null;
        sink.Written += (_, entry) => seen = entry;

        sink.Write(LogLevel.Warning, "bus-2", "Timeout.");

        Assert.Equal("Timeout.", seen!.Value.Message);
        Assert.Equal("bus-2", seen.Value.Source);
    }

    [Fact]
    public void EntriesAreStampedFromTheClock()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "s", "m");

        Assert.Equal(DateTimeOffset.UnixEpoch, sink.Snapshot()[0].TimestampUtc);
    }

    [Fact]
    public void ClearEmptiesTheRing()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "s", "m");

        sink.Clear();

        Assert.Empty(sink.Snapshot());
    }
}
