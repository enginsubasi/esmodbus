using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class ChannelWorkerBurstTests
{
    private static readonly TagDefinition Voltage = new()
    {
        Name = "voltage",
        Address = 0,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Scale = 0.1,
        PollGroup = "default",
    };

    private static readonly TagDefinition Setpoint = new()
    {
        Name = "setpoint",
        Address = 5,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
    };

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public TagCache Cache { get; } = new();

        public ChannelStats Stats { get; } = new();

        public List<FakeSerialTransport> Transports { get; } = [];

        public List<TimeSpan> Sleeps { get; } = [];

        public FakeSerialTransport Transport => Transports[0];

        public ChannelWorker Create() => new(
            new ChannelConfig
            {
                Id = "bus-1",
                Serial = new SerialSettings { PortName = "COM9" },
                RetryCount = 3,
                Devices =
                [
                    new DeviceInstance { Id = "meter-1", DisplayName = "Meter 1", ProfileId = "p", SlaveId = 1 },
                ],
            },
            new Dictionary<string, DeviceProfile>
            {
                ["p"] = new()
                {
                    Id = "p",
                    Name = "P",
                    PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
                    Tags = [Voltage, Setpoint],
                },
            },
            () =>
            {
                var transport = new FakeSerialTransport();
                Transports.Add(transport);
                return transport;
            },
            Cache,
            Stats,
            Clock,
            sleep: Sleeps.Add);

        /// <summary>Connected, with the normal poll group overdue so a missed burst would show as a poll.</summary>
        public ChannelWorker Connected()
        {
            ChannelWorker worker = Create();
            worker.RunOnce();
            Transport.Written.Clear();
            return worker;
        }
    }

    private static byte[] ReadEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x03, 0x02, (byte)(value >> 8), (byte)(value & 0xFF)]);

    /// <summary>The start address of a read request frame.</summary>
    private static int RequestAddress(byte[] frame) => (frame[2] << 8) | frame[3];

    [Fact]
    public void ABurstReadsOnlyItsTagAndNeverThePollGroup()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        var buffer = new BurstBuffer();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.Zero), buffer);

        harness.Transport.EnqueueResponse(ReadEcho(2300));
        harness.Transport.EnqueueResponse(ReadEcho(2310));
        worker.RunOnce();
        worker.RunOnce();

        Assert.Equal(2, harness.Transport.Written.Count);
        Assert.All(harness.Transport.Written, frame =>
        {
            Assert.Equal(0, RequestAddress(frame));
            Assert.Equal(1, (frame[4] << 8) | frame[5]);
        });

        IReadOnlyList<BurstSample> samples = buffer.Since(DateTimeOffset.MinValue);
        Assert.Equal([230.0, 231.0], samples.Select(sample => sample.Value));
        Assert.Equal(2, buffer.SampleCount);

        // Burst samples go to the buffer only, never to the cache the historian reads.
        Assert.False(harness.Cache.TryGet(new TagKey("meter-1", "voltage"), out _));
    }

    [Fact]
    public void AMaximumRateBurstWaitsOnlyTheInterFrameGap()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.Zero), new BurstBuffer());
        harness.Sleeps.Clear();

        harness.Transport.EnqueueResponse(ReadEcho(1));
        worker.RunOnce();

        TimeSpan gap = new ChannelConfig { Id = "x", Serial = new SerialSettings { PortName = "COM9" } }
            .InterFrameDelay();
        Assert.Equal([gap], harness.Sleeps);
    }

    [Fact]
    public void ABurstWithAnIntervalWaitsUntilTheNextReadIsDue()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.FromMilliseconds(50)), new BurstBuffer());

        harness.Transport.EnqueueResponse(ReadEcho(1));
        worker.RunOnce();
        harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
        worker.RunOnce();

        Assert.Single(harness.Transport.Written);

        harness.Clock.Advance(TimeSpan.FromMilliseconds(30));
        harness.Transport.EnqueueResponse(ReadEcho(2));
        worker.RunOnce();

        Assert.Equal(2, harness.Transport.Written.Count);
    }

    [Fact]
    public void AFailedBurstReadIsCountedAndNotRetried()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        var buffer = new BurstBuffer();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.Zero), buffer);

        harness.Transport.EnqueueTimeout();
        worker.RunOnce();

        Assert.Single(harness.Transport.Written);
        Assert.Equal(1, buffer.ErrorCount);
        Assert.NotEqual("", buffer.LastError);
        Assert.Equal(0, buffer.SampleCount);
    }

    [Fact]
    public void ClearingTheBurstReturnsToNormalPolling()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.Zero), new BurstBuffer());
        harness.Transport.EnqueueResponse(ReadEcho(1));
        worker.RunOnce();

        worker.SetBurst(null, null);
        harness.Transport.Written.Clear();
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        harness.Transport.EnqueueResponse(ReadEcho(1));
        harness.Transport.EnqueueResponse(ReadEcho(2));
        worker.RunOnce();

        Assert.False(worker.IsBursting);
        Assert.Contains(harness.Transport.Written, frame => RequestAddress(frame) == 5);
    }

    [Fact]
    public void WritesStillGoOutDuringABurst()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Connected();
        worker.SetBurst(new BurstRequest("meter-1", Voltage, TimeSpan.Zero), new BurstBuffer());

        harness.Transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x06, 0x00, 0x05, 0x00, 0x07]));
        harness.Transport.EnqueueResponse(ReadEcho(7));
        harness.Transport.EnqueueResponse(ReadEcho(2300));
        worker.EnqueueWrite(new WriteRequest
        {
            DeviceInstanceId = "meter-1",
            Tag = Setpoint,
            Value = 7,
            EnqueuedUtc = DateTimeOffset.UnixEpoch,
        });
        worker.RunOnce();

        Assert.Equal(0x06, harness.Transport.Written[0][1]);
        Assert.Equal(3, harness.Transport.Written.Count);
    }
}
