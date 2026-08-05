using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class EngineHostTests
{
    private static readonly TagKey Key = new("meter-1", "voltage");

    private sealed class RecordingHistorian : IHistorian
    {
        public List<(TagKey Key, TagSample Sample)> Records { get; } = [];

        public void Record(TagKey key, TagSample sample) => Records.Add((key, sample));

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [new TagDefinition { Name = "voltage", Address = 0, DataType = ModbusDataType.UInt16 }],
    };

    private static Workspace Workspace(int channels = 1) => new()
    {
        Name = "site-a",
        Channels =
        [
            .. Enumerable.Range(1, channels).Select(i => new ChannelConfig
            {
                Id = $"bus-{i}",
                Serial = new SerialSettings { PortName = $"COM{i}" },
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = i == 1 ? "meter-1" : $"meter-{i}",
                        DisplayName = $"Meter {i}",
                        ProfileId = "p",
                        SlaveId = (byte)i,
                    },
                ],
            }),
        ],
    };

    [Fact]
    public void OneChannelHandleIsCreatedPerConfiguredChannel()
    {
        using EngineHost host = CreateHost(Workspace(channels: 3), out _, out _);

        Assert.Equal(["bus-1", "bus-2", "bus-3"], host.Channels.Select(c => c.Id));
    }

    [Fact]
    public void EachChannelGetsItsOwnStatsObject()
    {
        using EngineHost host = CreateHost(Workspace(channels: 2), out _, out _);

        Assert.NotSame(host.Channels[0].Stats, host.Channels[1].Stats);
    }

    [Fact]
    public void ACacheUpdateReachesTheHistorianAndTheTrendBuffer()
    {
        using EngineHost host = CreateHost(Workspace(), out RecordingHistorian historian, out _);

        host.Cache.Update(Key, new TagSample(230.5, null, TagQuality.Good, DateTimeOffset.UnixEpoch));

        Assert.Single(historian.Records);
        Assert.Single(host.Trend.GetSeries(Key));
    }

    [Fact]
    public void TagsChangedIsCoalescedAndOnlyFiresWhenPumped()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        int reported = 0;
        host.TagsChanged += (_, e) =>
        {
            raised++;
            reported += e.Keys.Count;
        };

        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));
        host.Cache.Update(Key, new TagSample(2, null, TagQuality.Good, clock.UtcNow));

        Assert.Equal(0, raised);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        host.PumpNotifications();

        Assert.Equal(1, raised);
        Assert.Equal(1, reported); // the same key twice collapses to one entry
    }

    [Fact]
    public void PumpingBeforeTheFlushIntervalDoesNotFire()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        host.TagsChanged += (_, _) => raised++;

        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));
        clock.Advance(TimeSpan.FromMilliseconds(10));
        host.PumpNotifications();

        Assert.Equal(0, raised);
    }

    [Fact]
    public void PumpingWithNothingPendingDoesNotFire()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        host.TagsChanged += (_, _) => raised++;

        clock.Advance(TimeSpan.FromSeconds(1));
        host.PumpNotifications();

        Assert.Equal(0, raised);
    }

    [Fact]
    public void PumpMarksTagsStaleOnceTheyPassTheStaleAge()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));

        clock.Advance(TimeSpan.FromSeconds(31));
        host.PumpNotifications();

        Assert.True(host.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Stale, sample.Quality);
    }

    [Fact]
    public void PumpPrunesTrendSamplesForATagThatHasStoppedUpdating()
    {
        // EngineHostOptions.TrendWindow defaults to 60 minutes.
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));

        // Flush the pending batch immediately, exactly as the UI's timer would
        // within its 100 ms UiFlushInterval - this empties `pending`, so the
        // second PumpNotifications call below (simulating a tag that never
        // updates again) takes the early-return path guarded by
        // `pending.Count == 0`. Trend.Prune must not be gated behind that same
        // check, or an idle tag's old samples are never aged out.
        clock.Advance(TimeSpan.FromMilliseconds(150));
        host.PumpNotifications();
        Assert.Single(host.Trend.GetSeries(Key));

        clock.Advance(TimeSpan.FromMinutes(61));
        host.PumpNotifications();

        Assert.Empty(host.Trend.GetSeries(Key));
    }

    private static EngineHost CreateHost(
        Workspace workspace,
        out RecordingHistorian historian,
        out FakeClock clock)
    {
        historian = new RecordingHistorian();
        clock = new FakeClock(DateTimeOffset.UnixEpoch);

        return new EngineHost(
            workspace,
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            historian,
            clock,
            new EngineHostOptions(),
            _ => new FakeSerialTransport());
    }
}
