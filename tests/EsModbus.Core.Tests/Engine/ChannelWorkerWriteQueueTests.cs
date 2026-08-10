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

public class ChannelWorkerWriteQueueTests
{
    private static TagDefinition WritableTag() => new()
    {
        Name = "setpoint",
        Address = 0,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
    };

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [WritableTag()],
    };

    private static ChannelConfig Config() => new()
    {
        Id = "bus-1",
        Serial = new SerialSettings { PortName = "COM9" },
        RetryCount = 1,
        Devices =
        [
            new DeviceInstance
            {
                Id = "meter-1",
                DisplayName = "Meter 1",
                ProfileId = "p",
                SlaveId = 1,
            },
        ],
    };

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public TagCache Cache { get; } = new();

        public ChannelStats Stats { get; } = new();

        public List<FakeSerialTransport> Transports { get; } = [];

        public ChannelWorker Create() => new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                var transport = new FakeSerialTransport();
                Transports.Add(transport);
                return transport;
            },
            Cache,
            Stats,
            Clock,
            sleep: _ => { });
    }

    /// <summary>Echo for a WriteSingleRegister at address 0, slave 1.</summary>
    private static byte[] WriteEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x06, 0x00, 0x00, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static byte[] ReadEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x03, 0x02, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static WriteRequest Request(double value) =>
        new()
        {
            DeviceInstanceId = "meter-1",
            Tag = WritableTag(),
            Value = value,
            EnqueuedUtc = DateTimeOffset.UnixEpoch,
        };

    [Fact]
    public void AnEnqueuedWriteIsCounted()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();

        worker.EnqueueWrite(Request(5));

        Assert.Equal(1, worker.PendingWriteCount);
    }

    [Fact]
    public void AWriteIsSentAheadOfThePoll()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce(); // connect
        worker.EnqueueWrite(Request(5));
        harness.Transports[0].EnqueueResponse(WriteEcho(5));
        harness.Transports[0].EnqueueResponse(ReadEcho(5));
        harness.Transports[0].EnqueueResponse(ReadEcho(5));

        worker.RunOnce();

        // The first frame on the wire is the write (FC 06), not the poll (FC 03).
        Assert.Equal(0x06, harness.Transports[0].Written[0][1]);
    }

    [Fact]
    public void TheQueueDrainsAtMostMaxWritesPerTick()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce();

        for (int i = 0; i < ChannelWorker.MaxWritesPerTick + 3; i++)
        {
            worker.EnqueueWrite(Request(i));
        }

        for (int i = 0; i < 40; i++)
        {
            harness.Transports[0].EnqueueResponse(WriteEcho(0));
        }

        worker.RunOnce();

        Assert.Equal(3, worker.PendingWriteCount);
    }

    [Fact]
    public void PollingStillHappensInATickThatDrainsAFullQueue()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce();

        for (int i = 0; i < ChannelWorker.MaxWritesPerTick + 3; i++)
        {
            worker.EnqueueWrite(Request(i));
        }

        for (int i = 0; i < 40; i++)
        {
            harness.Transports[0].EnqueueResponse(WriteEcho(0));
        }

        worker.RunOnce();

        // A poll read (FC 03) must appear even though the queue was over-full.
        Assert.Contains(harness.Transports[0].Written, frame => frame[1] == 0x03);
    }

    [Fact]
    public void AWriteQueuedWhileDisconnectedIsAbandonedRatherThanReplayed()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.EnqueueWrite(Request(5));

        // Never connected: RunOnce spends this tick on TryConnect.
        worker.RunOnce();

        // Not held for the next connection. A setpoint delivered minutes late, to
        // a device whose situation may have changed, is the silent replay the
        // design rules out - so the queue is emptied instead.
        Assert.Equal(0, worker.PendingWriteCount);
        Assert.Empty(harness.Transports[0].Written);
    }
}
