using EsModbus.Core.Audit;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class ChannelWorkerWriteExecutionTests
{
    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Record(AuditEntry entry) => Entries.Add(entry);

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static TagDefinition WritableTag() => new()
    {
        Name = "setpoint",
        Address = 0,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
    };

    private static ChannelConfig Config(int retryCount = 1, byte? neighbourSlaveId = null)
    {
        var config = new ChannelConfig
        {
            Id = "bus-1",
            Serial = new SerialSettings { PortName = "COM9" },
            RetryCount = retryCount,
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

        if (neighbourSlaveId is byte neighbour)
        {
            // Disabled, so the settle poll only ever talks to meter-1.
            config.Devices.Add(new DeviceInstance
            {
                Id = "meter-2",
                DisplayName = "Meter 2",
                ProfileId = "p",
                SlaveId = neighbour,
                Enabled = false,
            });
        }

        return config;
    }

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public TagCache Cache { get; } = new();

        public ChannelStats Stats { get; } = new();

        public RecordingAuditLog Audit { get; } = new();

        public List<FakeSerialTransport> Transports { get; } = [];

        public int SleepCount { get; private set; }

        /// <summary>How many frames had been written when each sleep happened.</summary>
        public List<int> SleepsAtFrame { get; } = [];

        public TagDefinition Tag { get; init; } = WritableTag();

        /// <summary>One attempt by default, matching the channel default of 1.</summary>
        public int RetryCount { get; init; } = 1;

        /// <summary>A second device on the same channel, at this address, when set.</summary>
        public byte? NeighbourSlaveId { get; init; }

        /// <summary>The profile's factory default address, when set.</summary>
        public byte? FactoryDefaultAddress { get; init; }

        public FakeSerialTransport Transport => Transports[0];

        public AuditEntry LastEntry => Audit.Entries[^1];

        public ChannelWorker Create() => new(
            Config(RetryCount, NeighbourSlaveId),
            new Dictionary<string, DeviceProfile>
            {
                ["p"] = new()
                {
                    Id = "p",
                    Name = "P",
                    PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
                    Tags = [Tag],
                    Discovery = FactoryDefaultAddress is null
                        ? null
                        : new DiscoveryHints { FactoryDefaultAddress = FactoryDefaultAddress },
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
            sleep: _ =>
            {
                SleepCount++;
                SleepsAtFrame.Add(Transports.Count == 0 ? -1 : Transport.Written.Count);
            },
            auditLog: Audit,
            user: "tester");

        /// <summary>
        /// Connects, then spends one tick polling so the group is no longer due.
        /// Every write assertion afterwards sees only the write's own traffic.
        /// </summary>
        public ChannelWorker Settled(ushort initialValue = 230)
        {
            ChannelWorker worker = Create();
            worker.RunOnce();
            Transport.EnqueueResponse(ReadEcho(initialValue));
            worker.RunOnce();
            Transport.Written.Clear();
            return worker;
        }
    }

    private static byte[] ReadEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x03, 0x02, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static byte[] WriteEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x06, 0x00, 0x00, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static byte[] ExceptionEcho() => ModbusCrc.Append([0x01, 0x86, 0x02]);

    private static WriteRequest Request(TagDefinition tag, double value) =>
        new()
        {
            DeviceInstanceId = "meter-1",
            Tag = tag,
            Value = value,
            EnqueuedUtc = DateTimeOffset.UnixEpoch,
        };

    private static TagKey Key => new("meter-1", "setpoint");

    [Fact]
    public void AWrittenValueIsReadBackAndCached()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueResponse(ReadEcho(238));

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal("238", entry.SentValue);
        Assert.Equal("238", entry.ReadBackValue);
        Assert.Equal("230", entry.OldValue);
        Assert.Equal("tester", entry.User);

        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Good, sample.Quality);
        Assert.Equal(238, sample.Value);
    }

    [Fact]
    public void ADeviceThatClampsProducesDifferingSentAndReadBackValues()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(500));
        harness.Transport.EnqueueResponse(ReadEcho(100));

        worker.EnqueueWrite(Request(harness.Tag, 500));
        worker.RunOnce();

        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal("500", entry.SentValue);
        Assert.Equal("100", entry.ReadBackValue);

        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(100, sample.Value);
    }

    [Fact]
    public void APolicyDenialNeverReachesTheWire()
    {
        TagDefinition tag = WritableTag();
        tag.Access = TagAccess.ReadOnly;
        var harness = new Harness { Tag = tag };
        using ChannelWorker worker = harness.Settled();

        worker.EnqueueWrite(Request(tag, 42));
        worker.RunOnce();

        Assert.Empty(harness.Transport.Written);
        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Rejected, entry.Result);
        Assert.Contains("read-only", entry.Reason);
    }

    [Fact]
    public void AWriteOnlyTagSkipsReadBack()
    {
        TagDefinition tag = WritableTag();
        tag.Access = TagAccess.WriteOnly;
        var harness = new Harness { Tag = tag };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(42));

        worker.EnqueueWrite(Request(tag, 42));
        worker.RunOnce();

        Assert.Single(harness.Transport.Written);
        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal("", entry.ReadBackValue);
        Assert.Contains("WriteOnly", entry.Reason);

        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Uncertain, sample.Quality);
    }

    [Fact]
    public void AFailedReadBackIsStillAWrittenWrite()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueTimeout();

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal("", entry.ReadBackValue);
        Assert.NotEqual("", entry.Reason);

        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Uncertain, sample.Quality);
    }

    [Fact]
    public void AModbusExceptionIsLoggedAsFailed()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(ExceptionEcho());

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        Assert.Equal(WriteOutcome.Failed, harness.LastEntry.Result);

        // The poll's value survives: a rejected write changes nothing on the device.
        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(230, sample.Value);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void ABitWriteReadsModifiesAndWritesTheWholeRegister()
    {
        TagDefinition tag = WritableTag();
        tag.BitIndex = 3;
        var harness = new Harness { Tag = tag };
        using ChannelWorker worker = harness.Settled(initialValue: 0b0011);

        harness.Transport.EnqueueResponse(ReadEcho(0b0011));   // read-modify-write: read
        harness.Transport.EnqueueResponse(WriteEcho(0b1011));  // the modified register
        harness.Transport.EnqueueResponse(ReadEcho(0b1011));   // read-back

        worker.EnqueueWrite(Request(tag, 1));
        worker.RunOnce();

        // THE ASSERTION THIS TEST EXISTS FOR: the write frame carries the whole
        // modified register (0b1011 = 11), not the bit value (1). A naive
        // implementation that writes the bit passes every other test here.
        byte[] writeFrame = Assert.Single(
            harness.Transport.Written.Where(frame => frame[1] == 0x06));
        Assert.Equal(0x00, writeFrame[4]);
        Assert.Equal(0x0B, writeFrame[5]);

        AuditEntry entry = harness.LastEntry;
        Assert.Equal("3", entry.OldValue);
        Assert.Equal("11", entry.SentValue);
        Assert.Equal("11", entry.ReadBackValue);
    }

    [Fact]
    public void ATimedOutWriteIsRetriedAndCanStillSucceed()
    {
        var harness = new Harness { RetryCount = 3 };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueTimeout();              // first attempt lost
        harness.Transport.EnqueueResponse(WriteEcho(238)); // retry lands
        harness.Transport.EnqueueResponse(ReadEcho(238));

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        // Spec: a timeout is retried per the channel's RetryCount, exactly like a
        // read. Without the retry a marginal bus loses setpoints the read path
        // would have recovered.
        Assert.Equal(2, harness.Transport.Written.Count(frame => frame[1] == 0x06));
        Assert.Equal(WriteOutcome.Written, harness.LastEntry.Result);
    }

    [Fact]
    public void AnExceptionResponseToAWriteIsNeverRetried()
    {
        var harness = new Harness { RetryCount = 3 };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(ExceptionEcho());
        harness.Transport.EnqueueResponse(WriteEcho(238)); // would be taken by a retry

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        // The slave rejected the request itself; repeating it is pure bus noise.
        Assert.Single(harness.Transport.Written.Where(frame => frame[1] == 0x06));
        Assert.Equal(WriteOutcome.Failed, harness.LastEntry.Result);
    }

    [Fact]
    public void AWriteTimeoutIsCountedAsATimeoutNotAnExceptionResponse()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueTimeout();
        harness.Transport.EnqueueTimeout();

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        // Channel Health is a diagnostic a technician trusts to tell cabling
        // faults from a device refusing a request. Filing every write fault under
        // "exception response" makes it lie about which one they are looking at.
        StatsSnapshot counters = harness.Stats.PerSlave()[1];
        Assert.True(counters.Timeouts > 0, "timeout was not counted");
        Assert.Equal(0, counters.ExceptionResponses);
    }

    [Fact]
    public void AWriteAbandonedOnADisconnectedChannelIsAuditedAsFailed()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce(); // never connected

        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Failed, entry.Result);
        Assert.Equal(string.Empty, entry.SentValue);
        Assert.Contains("disconnected", entry.Reason);
    }

    [Fact]
    public void EveryWriteOutcomeRaisesWriteCompleted()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        List<WriteCompletedEventArgs> raised = [];
        worker.WriteCompleted += (_, e) => raised.Add(e);

        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueResponse(ReadEcho(100)); // device clamped
        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        // Without this the operator is told "queued" and never told anything else,
        // so a write that never landed looks exactly like one that did.
        WriteCompletedEventArgs done = Assert.Single(raised);
        Assert.Equal(WriteOutcome.Written, done.Outcome);
        Assert.Equal("238", done.SentValue);
        Assert.Equal("100", done.ReadBackValue);
        Assert.Equal("setpoint", done.TagName);
    }

    [Fact]
    public void AWriteAbandonedWhileDisconnectedAlsoRaisesWriteCompleted()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        List<WriteCompletedEventArgs> raised = [];
        worker.WriteCompleted += (_, e) => raised.Add(e);

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce(); // never connected

        Assert.Equal(WriteOutcome.Failed, Assert.Single(raised).Outcome);
    }

    [Fact]
    public void AThrowingWriteCompletedSubscriberDoesNotStopTheWorker()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        worker.WriteCompleted += (_, _) => throw new InvalidOperationException("boom");

        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueResponse(ReadEcho(238));
        worker.EnqueueWrite(Request(harness.Tag, 238));

        // A broken subscriber is not a reason to stop polling a live bus.
        worker.RunOnce();

        Assert.Equal(WriteOutcome.Written, harness.LastEntry.Result);
    }

    [Fact]
    public void TheInterFrameGapRunsOnEveryWriteOutcome()
    {
        // Denied: nothing reaches the wire, but the gap still runs.
        TagDefinition readOnly = WritableTag();
        readOnly.Access = TagAccess.ReadOnly;
        var denied = new Harness { Tag = readOnly };
        using (ChannelWorker worker = denied.Settled())
        {
            int before = denied.SleepCount;
            worker.EnqueueWrite(Request(readOnly, 42));
            worker.RunOnce();
            Assert.True(denied.SleepCount > before, "denied write did not sleep");
        }

        // Failed: the slave rejected the request.
        var failed = new Harness();
        using (ChannelWorker worker = failed.Settled())
        {
            failed.Transport.EnqueueResponse(ExceptionEcho());
            int before = failed.SleepCount;
            worker.EnqueueWrite(Request(failed.Tag, 238));
            worker.RunOnce();
            Assert.True(failed.SleepCount > before, "failed write did not sleep");
        }

        // Written: the ordinary path.
        var written = new Harness();
        using (ChannelWorker worker = written.Settled())
        {
            written.Transport.EnqueueResponse(WriteEcho(238));
            written.Transport.EnqueueResponse(ReadEcho(238));
            int before = written.SleepCount;
            worker.EnqueueWrite(Request(written.Tag, 238));
            worker.RunOnce();
            Assert.True(written.SleepCount > before, "successful write did not sleep");
        }
    }

    [Fact]
    public void ATimedOutReadBackIsRetriedAndThenConfirms()
    {
        var harness = new Harness { RetryCount = 3 };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueTimeout();
        harness.Transport.EnqueueResponse(ReadEcho(238));

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal("238", entry.ReadBackValue);
        Assert.Equal("", entry.Reason);
        Assert.Equal(3, harness.Transport.Written.Count);

        Assert.True(harness.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void AReadBackThatTimesOutOnEveryAttemptIsSentButNotConfirmed()
    {
        var harness = new Harness { RetryCount = 2 };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueTimeout();
        harness.Transport.EnqueueTimeout();

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        Assert.Equal(WriteOutcome.Written, harness.LastEntry.Result);
        Assert.Equal("", harness.LastEntry.ReadBackValue);
        Assert.NotEqual("", harness.LastEntry.Reason);
        Assert.Equal(3, harness.Transport.Written.Count);
    }

    [Fact]
    public void AnExceptionResponseToTheReadBackIsNotRetried()
    {
        var harness = new Harness { RetryCount = 3 };
        using ChannelWorker worker = harness.Settled();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x83, 0x02]));

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        Assert.Equal(2, harness.Transport.Written.Count);
        Assert.Equal(WriteOutcome.Written, harness.LastEntry.Result);
        Assert.Equal("", harness.LastEntry.ReadBackValue);
    }

    [Fact]
    public void TheReadBackWaitsForTheInterFrameGapAfterTheWrite()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Settled();
        harness.SleepsAtFrame.Clear();
        harness.Transport.EnqueueResponse(WriteEcho(238));
        harness.Transport.EnqueueResponse(ReadEcho(238));

        worker.EnqueueWrite(Request(harness.Tag, 238));
        worker.RunOnce();

        // A sleep while exactly one frame, the write, had been sent.
        Assert.Contains(1, harness.SleepsAtFrame);
    }

    [Fact]
    public void AReadModifyWriteWaitsBetweenItsReadAndItsWrite()
    {
        TagDefinition tag = WritableTag();
        tag.DataType = ModbusDataType.Bool;
        tag.BitIndex = 2;
        var harness = new Harness { Tag = tag };
        using ChannelWorker worker = harness.Settled(initialValue: 0);
        harness.SleepsAtFrame.Clear();
        harness.Transport.EnqueueResponse(ReadEcho(0));
        harness.Transport.EnqueueResponse(WriteEcho(4));
        harness.Transport.EnqueueResponse(ReadEcho(4));

        worker.EnqueueWrite(Request(tag, 1));
        worker.RunOnce();

        Assert.Equal(WriteOutcome.Written, harness.LastEntry.Result);
        Assert.Contains(1, harness.SleepsAtFrame);
        Assert.Contains(2, harness.SleepsAtFrame);
    }

    private static TagDefinition AddressTag()
    {
        TagDefinition tag = WritableTag();
        tag.Role = TagRole.SlaveAddress;
        return tag;
    }

    [Fact]
    public void ASlaveAddressWriteSkipsTheReadBack()
    {
        var harness = new Harness { Tag = AddressTag() };
        using ChannelWorker worker = harness.Settled(initialValue: 1);
        harness.Transport.EnqueueResponse(WriteEcho(4));

        worker.EnqueueWrite(Request(harness.Tag, 4));
        worker.RunOnce();

        Assert.Single(harness.Transport.Written);
        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal(SlaveAddressPolicy.MovedReason, entry.Reason);
        Assert.Equal("", entry.ReadBackValue);
    }

    [Fact]
    public void TheWorkerRefusesACollidingSlaveAddress()
    {
        var harness = new Harness { Tag = AddressTag(), NeighbourSlaveId = 4 };
        using ChannelWorker worker = harness.Settled(initialValue: 1);

        worker.EnqueueWrite(Request(harness.Tag, 4));
        worker.RunOnce();

        Assert.Empty(harness.Transport.Written);
        Assert.Equal(WriteOutcome.Rejected, harness.LastEntry.Result);
        Assert.Contains("meter-2", harness.LastEntry.Reason);
    }

    private static TagDefinition ResetTag()
    {
        TagDefinition tag = WritableTag();
        tag.Role = TagRole.FactoryReset;
        return tag;
    }

    [Fact]
    public void AFactoryResetSkipsTheReadBack()
    {
        // meter-1 already sits at the factory address, so the reset moves it nowhere new.
        var harness = new Harness { Tag = ResetTag(), FactoryDefaultAddress = 1 };
        using ChannelWorker worker = harness.Settled(initialValue: 0);
        harness.Transport.EnqueueResponse(WriteEcho(0xFAC7));

        worker.EnqueueWrite(Request(harness.Tag, 0xFAC7));
        worker.RunOnce();

        Assert.Single(harness.Transport.Written);
        AuditEntry entry = harness.LastEntry;
        Assert.Equal(WriteOutcome.Written, entry.Result);
        Assert.Equal(SlaveAddressPolicy.FactoryResetReason, entry.Reason);
        Assert.Equal("", entry.ReadBackValue);
    }

    [Fact]
    public void TheWorkerRefusesAFactoryResetOntoAnOccupiedAddress()
    {
        var harness = new Harness { Tag = ResetTag(), FactoryDefaultAddress = 4, NeighbourSlaveId = 4 };
        using ChannelWorker worker = harness.Settled(initialValue: 0);

        worker.EnqueueWrite(Request(harness.Tag, 0xFAC7));
        worker.RunOnce();

        Assert.Empty(harness.Transport.Written);
        Assert.Equal(WriteOutcome.Rejected, harness.LastEntry.Result);
        Assert.Contains("meter-2", harness.LastEntry.Reason);
    }

    [Fact]
    public void TheWorkerRefusesAFactoryResetWhenTheProfileGivesNoFactoryAddress()
    {
        var harness = new Harness { Tag = ResetTag() };
        using ChannelWorker worker = harness.Settled(initialValue: 0);

        worker.EnqueueWrite(Request(harness.Tag, 0xFAC7));
        worker.RunOnce();

        Assert.Empty(harness.Transport.Written);
        Assert.Equal(WriteOutcome.Rejected, harness.LastEntry.Result);
        Assert.Contains("factory default address", harness.LastEntry.Reason);
    }
}
