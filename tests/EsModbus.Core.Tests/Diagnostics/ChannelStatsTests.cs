using EsModbus.Core.Diagnostics;

namespace EsModbus.Core.Tests.Diagnostics;

public class ChannelStatsTests
{
    [Fact]
    public void EachRecordCallCountsOneTransaction()
    {
        var stats = new ChannelStats();

        stats.RecordSuccess(1);
        stats.RecordTimeout(1);
        stats.RecordCrcError(1);
        stats.RecordExceptionResponse(1);
        stats.RecordFramingError(1);

        StatsSnapshot snapshot = stats.Channel;
        Assert.Equal(5, snapshot.Transactions);
        Assert.Equal(1, snapshot.Successes);
        Assert.Equal(1, snapshot.Timeouts);
        Assert.Equal(1, snapshot.CrcErrors);
        Assert.Equal(1, snapshot.ExceptionResponses);
        Assert.Equal(1, snapshot.FramingErrors);
    }

    [Fact]
    public void SuccessRateIsSuccessesOverTransactions()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordTimeout(1);

        Assert.Equal(0.75, stats.Channel.SuccessRate, 5);
    }

    [Fact]
    public void SuccessRateIsZeroBeforeAnyTransaction()
    {
        Assert.Equal(0.0, new ChannelStats().Channel.SuccessRate);
    }

    [Fact]
    public void PerSlaveKeepsSeparateCountersAndSumsToTheChannel()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordTimeout(2);

        IReadOnlyDictionary<byte, StatsSnapshot> perSlave = stats.PerSlave();

        Assert.Equal(2, perSlave[1].Successes);
        Assert.Equal(0, perSlave[1].Timeouts);
        Assert.Equal(1, perSlave[2].Timeouts);
        Assert.Equal(3, stats.Channel.Transactions);
    }

    [Fact]
    public void ResetClearsChannelAndPerSlaveCounters()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);

        stats.Reset();

        Assert.Equal(0, stats.Channel.Transactions);
        Assert.Empty(stats.PerSlave());
    }
}
