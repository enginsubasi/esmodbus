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

public class ChannelWorkerTests
{
    private static readonly TagKey VoltageKey = new("meter-1", "voltage");

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Address = 0,
                DataType = ModbusDataType.UInt16,
                FunctionCode = FunctionCode.ReadHoldingRegisters,
                Scale = 0.1,
            },
        ],
    };

    private static ChannelConfig Config(int retryCount = 3) => new()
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

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public TagCache Cache { get; } = new();

        public ChannelStats Stats { get; } = new();

        public List<FakeSerialTransport> Transports { get; } = [];

        public ChannelWorker Create(ChannelConfig config)
        {
            return new ChannelWorker(
                config,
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

        public ChannelWorker Create(ChannelConfig config, IReadOnlyDictionary<string, DeviceProfile> profiles)
        {
            return new ChannelWorker(
                config,
                profiles,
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
    }

    /// <summary>Slave 1, function 3, one register holding 2305 (230.5 V after scaling).</summary>
    private static byte[] GoodResponse() =>
        ModbusCrc.Append([0x01, 0x03, 0x02, 0x09, 0x01]);

    [Fact]
    public void ASuccessfulPollDecodesAndCachesTheValue()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce(); // connects
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(230.5, sample.Value, 5);
        Assert.Equal(TagQuality.Good, sample.Quality);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void ConnectingTransitionsToConnected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        Assert.Equal(ChannelState.Stopped, worker.State);

        worker.RunOnce();

        Assert.Equal(ChannelState.Connected, worker.State);
        Assert.Equal(1, harness.Transports[0].OpenCount);
    }

    [Fact]
    public void ATimeoutIsRetriedUpToTheRetryCountThenMarksTagsBad()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 2));
        worker.RunOnce();
        harness.Transports[0].EnqueueTimeout();
        harness.Transports[0].EnqueueTimeout();

        worker.RunOnce();

        Assert.Equal(2, harness.Transports[0].Written.Count);
        Assert.Equal(2, harness.Stats.Channel.Timeouts);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ARetryThatSucceedsLeavesTheTagGood()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 3));
        worker.RunOnce();
        harness.Transports[0].EnqueueTimeout();
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Good, sample.Quality);
        Assert.Equal(1, harness.Stats.Channel.Timeouts);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void AnExceptionResponseIsNotRetriedBecauseTheRequestItselfIsRejected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 3));
        worker.RunOnce();
        harness.Transports[0].EnqueueResponse(ModbusCrc.Append([0x01, 0x83, 0x02]));

        worker.RunOnce();

        Assert.Single(harness.Transports[0].Written);
        Assert.Equal(1, harness.Stats.Channel.ExceptionResponses);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ACrcErrorIsCountedAndRetried()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 2));
        worker.RunOnce();
        byte[] corrupt = GoodResponse();
        corrupt[^1] ^= 0xFF;
        harness.Transports[0].EnqueueResponse(corrupt);
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.Equal(1, harness.Stats.Channel.CrcErrors);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void PortLossMarksEveryTagBadAndEntersDisconnected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();

        worker.RunOnce();

        Assert.Equal(ChannelState.Disconnected, worker.State);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ReconnectIsAttemptedOnceTheBackoffHasElapsed()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();
        worker.RunOnce();

        // Too soon: still backing off.
        worker.RunOnce();
        Assert.Single(harness.Transports);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        worker.RunOnce();

        Assert.Equal(2, harness.Transports.Count);
        Assert.Equal(ChannelState.Connected, worker.State);
    }

    [Fact]
    public void StateChangedFiresOnEveryTransition()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        List<ChannelState> observed = [];
        worker.StateChanged += (_, e) => observed.Add(e.State);

        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();
        worker.RunOnce();

        Assert.Contains(ChannelState.Connected, observed);
        Assert.Contains(ChannelState.Disconnected, observed);
    }

    [Fact]
    public void ADisabledDeviceIsNeverPolled()
    {
        ChannelConfig config = Config();
        config.Devices[0].Enabled = false;
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(config);

        worker.RunOnce();
        worker.RunOnce();

        Assert.Empty(harness.Transports[0].Written);
        Assert.Empty(worker.TagKeys);
    }

    [Fact]
    public void TagKeysListsEveryTagOnTheChannel()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());

        Assert.Equal([VoltageKey], worker.TagKeys);
    }

    [Fact]
    public void AMissingProfileLeavesTheDeviceUnpolledRatherThanCrashing()
    {
        ChannelConfig config = Config();
        config.Devices[0].ProfileId = "no-such-profile";
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(config);

        worker.RunOnce();
        worker.RunOnce();

        Assert.Empty(worker.TagKeys);
        Assert.Empty(harness.Transports[0].Written);
    }

    // --- Addition beyond the literal brief -----------------------------------
    //
    // Task 14 made PollScheduler.Register throw ArgumentOutOfRangeException for a
    // non-positive interval. A profile whose PollGroupDefinition.IntervalMs is 0 or
    // negative would otherwise take down construction of the whole channel. The
    // brief's own philosophy for a device referencing a deleted profile ("skipped
    // so the channel still starts, rather than crashing") is applied here at poll
    // group granularity: skip the offending group, keep everything else running.

    [Fact]
    public void APollGroupWithANonPositiveIntervalIsSkippedRatherThanCrashingTheChannel()
    {
        DeviceProfile profile = new()
        {
            Id = "p",
            Name = "P",
            PollGroups =
            [
                new PollGroupDefinition { Name = "default", IntervalMs = 1000 },
                new PollGroupDefinition { Name = "broken", IntervalMs = 0 },
            ],
            Tags =
            [
                new TagDefinition
                {
                    Name = "voltage",
                    Address = 0,
                    DataType = ModbusDataType.UInt16,
                    FunctionCode = FunctionCode.ReadHoldingRegisters,
                    Scale = 0.1,
                    PollGroup = "default",
                },
                new TagDefinition
                {
                    Name = "broken-tag",
                    Address = 10,
                    DataType = ModbusDataType.UInt16,
                    FunctionCode = FunctionCode.ReadHoldingRegisters,
                    PollGroup = "broken",
                },
            ],
        };

        var harness = new Harness();
        Dictionary<string, DeviceProfile> profiles = new() { ["p"] = profile };

        Exception? thrown = Record.Exception(() => harness.Create(Config(), profiles));

        Assert.Null(thrown);
    }

    [Fact]
    public void TagsFromASkippedPollGroupAreExcludedButOtherGroupsStillWork()
    {
        DeviceProfile profile = new()
        {
            Id = "p",
            Name = "P",
            PollGroups =
            [
                new PollGroupDefinition { Name = "default", IntervalMs = 1000 },
                new PollGroupDefinition { Name = "broken", IntervalMs = -1 },
            ],
            Tags =
            [
                new TagDefinition
                {
                    Name = "voltage",
                    Address = 0,
                    DataType = ModbusDataType.UInt16,
                    FunctionCode = FunctionCode.ReadHoldingRegisters,
                    Scale = 0.1,
                    PollGroup = "default",
                },
                new TagDefinition
                {
                    Name = "broken-tag",
                    Address = 10,
                    DataType = ModbusDataType.UInt16,
                    FunctionCode = FunctionCode.ReadHoldingRegisters,
                    PollGroup = "broken",
                },
            ],
        };

        var harness = new Harness();
        Dictionary<string, DeviceProfile> profiles = new() { ["p"] = profile };
        using ChannelWorker worker = harness.Create(Config(), profiles);

        Assert.Contains(VoltageKey, worker.TagKeys);
        Assert.DoesNotContain(new TagKey("meter-1", "broken-tag"), worker.TagKeys);

        worker.RunOnce(); // connects
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    // --- Fix round 1: Stop()/Dispose() thread-and-transport ownership --------
    //
    // Code review traced a process-crash path: Stop() discarded thread.Join's
    // return value and disposed the transport regardless, while a worker thread
    // that outlived the join window (easily possible: RetryCount attempts each
    // paying the full ResponseTimeoutMs, twice per attempt, per the
    // ModbusRtuClient contract) could still be mid-transaction against it,
    // producing an unhandled exception that terminates the process rather than
    // becoming observable channel state. Three changes closed this: (1) RunOnce()
    // is now called inside a try/catch in the Start() loop so nothing escapes
    // that thread; (2) SerialPortTransport.Read/Write snapshot the port field so
    // a race lands on ObjectDisposedException, now handled as port loss,
    // instead of NullReferenceException; (3) Stop() only closes the transport
    // when the join actually succeeded, otherwise the worker thread closes its
    // own transport as its loop exits.
    //
    // The crash path itself (a real background thread racing a real Stop() call
    // mid-transaction) needs real threading and real timing to reproduce and so
    // cannot be exercised under the no-real-time-wait rule; it is not tested
    // here. What follows locks in the properties that make it safe: Stop()/
    // Dispose() are idempotent no-ops when there was never a thread to race,
    // RunOnce() does not let an unexpected exception escape when called
    // directly, and the backoff math the reconnect path depends on is correct
    // both in the reset case (the highest silent-regression risk, previously
    // untested) and in the doubling/cap case.

    [Fact]
    public void StopIsSafeWhenNeverStarted()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());

        Exception? thrown = Record.Exception(() => worker.Stop());

        Assert.Null(thrown);
        Assert.Equal(ChannelState.Stopped, worker.State);
    }

    [Fact]
    public void StopIsSafeWhenCalledTwice()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.Stop();

        Exception? thrown = Record.Exception(() => worker.Stop());

        Assert.Null(thrown);
        Assert.Equal(ChannelState.Stopped, worker.State);
    }

    [Fact]
    public void RunOnceDoesNotLetAnUnexpectedExceptionEscape()
    {
        var harness = new Harness();
        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () => throw new InvalidOperationException("Unexpected failure constructing the transport."),
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        Exception? thrown = Record.Exception(() => worker.RunOnce());

        Assert.Null(thrown);
        Assert.Equal(ChannelState.Disconnected, worker.State);
    }

    [Fact]
    public void BackoffResetsToOneSecondAfterASuccessfulReconnect()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce(); // connects: transport #1

        harness.Transports[0].EnqueuePortLoss();
        worker.RunOnce(); // first port loss: schedules a 1s backoff, doubles to 2s for next time
        Assert.Equal(ChannelState.Disconnected, worker.State);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        worker.RunOnce(); // backoff elapsed: reconnects (transport #2), backoff resets to 1s
        Assert.Equal(ChannelState.Connected, worker.State);
        Assert.Equal(2, harness.Transports.Count);

        harness.Transports[1].EnqueuePortLoss();
        worker.RunOnce(); // second port loss
        Assert.Equal(ChannelState.Disconnected, worker.State);

        // Too soon under either a reset (1s) or a still-doubled (2s) backoff:
        // this only proves the clock moved without a reconnect happening yet.
        harness.Clock.Advance(TimeSpan.FromMilliseconds(500));
        worker.RunOnce();
        Assert.Equal(2, harness.Transports.Count);

        // Total elapsed since the second failure is now 1.1s: past a reset 1s
        // backoff, but still under a stale, still-doubled 2s one. A third
        // transport appearing here proves the backoff reset after the
        // successful reconnect rather than staying doubled.
        harness.Clock.Advance(TimeSpan.FromMilliseconds(600));
        worker.RunOnce();

        Assert.Equal(3, harness.Transports.Count);
        Assert.Equal(ChannelState.Connected, worker.State);
    }

    private sealed class AlwaysFailsToOpenTransport : ISerialTransport
    {
        public bool IsOpen => false;

        public void Open() => throw new IOException("Simulated failure to open the port.");

        public void Close()
        {
        }

        public void DiscardBuffers()
        {
        }

        public void Write(byte[] data) => throw new IOException("Port is not open.");

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout) =>
            throw new IOException("Port is not open.");

        public void Dispose()
        {
        }
    }

    [Fact]
    public void BackoffDoublesPastTheFirstStepAndCapsAtThirtySeconds()
    {
        var harness = new Harness();
        int openAttempts = 0;

        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                openAttempts++;
                return new AlwaysFailsToOpenTransport();
            },
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        worker.RunOnce(); // attempt #1: fails immediately, no prior backoff to wait out
        Assert.Equal(1, openAttempts);

        // Wait before each successive attempt, in seconds: 1, 2, 4, 8, 16, then
        // capped at 30 forever after.
        int[] expectedWaitsSeconds = [1, 2, 4, 8, 16, 30, 30];

        for (int i = 0; i < expectedWaitsSeconds.Length; i++)
        {
            TimeSpan wait = TimeSpan.FromSeconds(expectedWaitsSeconds[i]);

            // Not yet due: no new attempt.
            harness.Clock.Advance(wait - TimeSpan.FromMilliseconds(1));
            worker.RunOnce();
            Assert.Equal(i + 1, openAttempts);

            // Due now: exactly one more attempt.
            harness.Clock.Advance(TimeSpan.FromMilliseconds(1));
            worker.RunOnce();
            Assert.Equal(i + 2, openAttempts);
        }

        Assert.Equal(ChannelState.Disconnected, worker.State);
    }
}
