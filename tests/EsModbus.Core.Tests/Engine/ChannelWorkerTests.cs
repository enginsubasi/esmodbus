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

    // --- Fix round 2: Stop()'s thread field was cleared even on a timed-out join ---
    //
    // Review found that Stop() computed `joined` correctly but then nulled
    // `thread` (and disposed `cancellation`) unconditionally on the very next
    // line, regardless of whether the join actually succeeded. A second Stop()
    // call (or the Dispose() that routes through it) would then see `thread is
    // null` and wrongly conclude the worker had exited, proceeding to
    // CloseTransport() while the worker thread might still be running and still
    // using that transport - reopening the exact unsynchronized concurrent
    // disposal fix round 1 exists to close. The fix: only clear `thread` and
    // `cancellation` inside the `if (joined)` branch, so a timed-out join leaves
    // them in place for a later Stop() to re-join and re-evaluate.
    //
    // Two smaller items from the same review, addressed here too: the catch in
    // Start()'s loop now only routes IOException/ObjectDisposedException through
    // HandlePortLoss (which tears down the transport); any other exception sets
    // Disconnected without disposing an otherwise-healthy port. And every call
    // that can run StateChanged subscriber code from a fault-handling path
    // (Start()'s loop, and Stop()'s own transition to Stopped) is now wrapped so
    // a throwing subscriber cannot escape and crash the caller or the
    // background thread.

    private sealed class DisposeCountingTransport(FakeSerialTransport inner) : ISerialTransport
    {
        public int DisposeCount { get; private set; }

        public bool IsOpen => inner.IsOpen;

        public void Open() => inner.Open();

        public void Close() => inner.Close();

        public void DiscardBuffers() => inner.DiscardBuffers();

        public void Write(byte[] data) => inner.Write(data);

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout) =>
            inner.Read(buffer, offset, count, timeout);

        public void Dispose()
        {
            DisposeCount++;
            inner.Dispose();
        }
    }

    [Fact]
    public void StartThenStopThenStopAgainIsSafeAndDisposesTheTransportExactlyOnce()
    {
        // Real threading, but no wall-clock wait: a ManualResetEventSlim signalled
        // from the StateChanged handler tells the test the background thread has
        // actually connected, rather than the test guessing at how long that
        // takes. Calling Stop() immediately after Start() with no such signal was
        // tried first and is genuinely racy - if the OS has not yet scheduled the
        // new thread to run its first loop iteration before Stop() requests
        // cancellation, the loop can observe cancellation before ever calling
        // RunOnce() once, and the transport is never created. That flake was
        // caught by an actual failing run during development (see fix report),
        // not by inspection.
        var harness = new Harness();
        DisposeCountingTransport? transport = null;
        using ManualResetEventSlim connected = new(initialState: false);

        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                transport = new DisposeCountingTransport(new FakeSerialTransport());
                return transport;
            },
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        worker.StateChanged += (_, e) =>
        {
            if (e.State == ChannelState.Connected)
            {
                connected.Set();
            }
        };

        worker.Start();
        bool signaled = connected.Wait(TimeSpan.FromSeconds(2));

        Exception? thrown = Record.Exception(() =>
        {
            worker.Stop();
            worker.Stop();
        });

        Assert.True(signaled, "The worker thread never reached Connected.");
        Assert.Null(thrown);
        Assert.Equal(ChannelState.Stopped, worker.State);
        Assert.NotNull(transport);
        Assert.Equal(1, transport!.DisposeCount);
    }

    [Fact]
    public void AFaultyStateChangedSubscriberDoesNotCrashTheWorkerThreadOrStop()
    {
        // Same determinism concern as above: without waiting for a signal that
        // the background thread actually reached a StateChanged invocation,
        // calling Stop() right after Start() can race ahead of the thread ever
        // running RunOnce() once, making the assertions below vacuous (or
        // outright wrong) depending on OS scheduling luck.
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        int invocations = 0;
        using ManualResetEventSlim firstInvocation = new(initialState: false);

        worker.StateChanged += (_, _) =>
        {
            Interlocked.Increment(ref invocations);
            firstInvocation.Set();
            throw new InvalidOperationException("Subscriber bug.");
        };

        worker.Start();
        bool signaled = firstInvocation.Wait(TimeSpan.FromSeconds(2));

        Exception? thrown = Record.Exception(() => worker.Stop());

        Assert.True(signaled, "The worker thread never reached a StateChanged invocation.");
        Assert.Null(thrown);
        // At least the Stopped->Connecting transition (signalled above), and the
        // fallback catch's own Connecting->Disconnected transition once the
        // subscriber's first throw escapes TryConnect's unwrapped
        // SetState(Connecting, ...) call - both guaranteed to have completed by
        // the time Stop()'s Join returns, since Join waits for the thread's
        // current iteration to actually finish, not just for the signal above.
        Assert.True(invocations >= 2, $"Expected at least 2 invocations, got {invocations}.");
        Assert.Equal(ChannelState.Stopped, worker.State);
    }

    private sealed class ThrowsOnReadTransport : ISerialTransport
    {
        public bool IsOpen { get; private set; }

        public int DisposeCount { get; private set; }

        public void Open() => IsOpen = true;

        public void Close() => IsOpen = false;

        public void DiscardBuffers()
        {
        }

        public void Write(byte[] data)
        {
        }

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout) =>
            throw new InvalidOperationException("Simulated non-transport bug (e.g. a decode fault).");

        public void Dispose()
        {
            DisposeCount++;
            IsOpen = false;
        }
    }

    [Fact]
    public void ANonTransportFaultSetsDisconnectedWithoutDisposingAHealthyPort()
    {
        var harness = new Harness();
        ThrowsOnReadTransport? transport = null;
        using ManualResetEventSlim disconnected = new(initialState: false);

        // Snapshotting these on the worker thread itself, at the exact moment of
        // the Disconnected transition and before signalling the test thread,
        // avoids reading the transport's state from a different thread while the
        // worker might still be spinning: ManualResetEventSlim.Set()/Wait() gives
        // a happens-before guarantee for what was written beforehand, the same
        // kind of guarantee Thread.Join already relies on elsewhere in this file.
        bool disposedBeforeStop = true;
        bool openBeforeStop = false;

        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                transport = new ThrowsOnReadTransport();
                return transport;
            },
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        worker.StateChanged += (_, e) =>
        {
            if (e.State == ChannelState.Disconnected)
            {
                disposedBeforeStop = transport!.DisposeCount > 0;
                openBeforeStop = transport.IsOpen;
                disconnected.Set();
            }
        };

        worker.Start();
        bool signaled = disconnected.Wait(TimeSpan.FromSeconds(2));
        worker.Stop();

        Assert.True(signaled, "Never reached Disconnected after the fault.");
        Assert.False(disposedBeforeStop, "A non-transport fault must not dispose an otherwise-healthy port.");
        Assert.True(openBeforeStop, "The port must remain open until Stop() closes it normally.");
    }

    // --- Fix round 3: no path back to Connected after a non-transport fault ---
    //
    // Round 2's narrowed catch (previous section) correctly stopped tearing down
    // a healthy port over a non-transport bug, but that also removed the only
    // thing that ever reported the channel as working again: TryConnect() is the
    // sole place that sets Connected, and RunOnce() only calls it while the
    // transport is null or closed - which it now never is on this path. Result:
    // one decode fault and the UI shows Disconnected forever while the channel
    // keeps polling and updating tags correctly behind that lie. Fixed in
    // PollGroup(): a fully successful poll group, on a transport that must still
    // be open to have gotten this far, is conclusive proof the channel is
    // working, so it reports Connected if the state was Disconnected.
    //
    // Related and fixed alongside it: the generic fault path bypasses PollGroup's
    // own ReportSuccess/ReportFailure bookkeeping entirely (the exception
    // propagates out of ExecuteWithRetries before ever reaching it), so a
    // persistent non-transport fault previously retried at full poll cadence
    // forever rather than backing off like every other kind of failure. RunOnce()
    // now reports the failure to the scheduler before letting the exception
    // continue to Start()'s loop, which still owns the state transition.

    private sealed class FaultsOnceThenSucceedsTransport(FakeSerialTransport inner) : ISerialTransport
    {
        private int readCalls;

        public bool IsOpen => inner.IsOpen;

        public int DisposeCount { get; private set; }

        public void Open() => inner.Open();

        public void Close() => inner.Close();

        public void DiscardBuffers() => inner.DiscardBuffers();

        public void Write(byte[] data) => inner.Write(data);

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
        {
            readCalls++;

            if (readCalls == 1)
            {
                throw new InvalidOperationException("Simulated one-off non-transport bug.");
            }

            return inner.Read(buffer, offset, count, timeout);
        }

        public void Dispose()
        {
            DisposeCount++;
            inner.Dispose();
        }
    }

    [Fact]
    public void AChannelRecoversToConnectedOnceAPollSucceedsAfterANonTransportFault()
    {
        var harness = new Harness();
        var inner = new FakeSerialTransport();
        inner.EnqueueResponse(GoodResponse());
        var transport = new FaultsOnceThenSucceedsTransport(inner);

        using ManualResetEventSlim connectedOnce = new(initialState: false);
        using ManualResetEventSlim disconnectedOnce = new(initialState: false);
        using ManualResetEventSlim reconnectedOnce = new(initialState: false);
        int connectedCount = 0;
        int disposeCountAtRecovery = -1;

        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () => transport,
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        worker.StateChanged += (_, e) =>
        {
            switch (e.State)
            {
                case ChannelState.Connected when Interlocked.Increment(ref connectedCount) == 1:
                    connectedOnce.Set();
                    break;
                case ChannelState.Connected:
                    // Snapshotted on the worker thread itself, before signalling the
                    // test thread, for the same happens-before reason documented on
                    // the test above.
                    disposeCountAtRecovery = transport.DisposeCount;
                    reconnectedOnce.Set();
                    break;
                case ChannelState.Disconnected:
                    disconnectedOnce.Set();
                    break;
            }
        };

        worker.Start();

        Assert.True(connectedOnce.Wait(TimeSpan.FromSeconds(2)), "Never connected initially.");
        Assert.True(disconnectedOnce.Wait(TimeSpan.FromSeconds(2)), "Never disconnected after the fault.");

        // The poll group's 1000ms interval doubled to 2000ms when RunOnce()
        // reported the fault as a failure (the related back-off fix below).
        // Advance the clock so the next attempt - now scripted to succeed -
        // becomes due.
        harness.Clock.Advance(TimeSpan.FromSeconds(2));

        bool recovered = reconnectedOnce.Wait(TimeSpan.FromSeconds(2));

        // Read State before Stop(), which always ends by transitioning to
        // Stopped regardless of what happened before it - checking afterward
        // would trivially see Stopped no matter what this fix does.
        ChannelState stateAtRecovery = worker.State;
        worker.Stop();

        Assert.True(recovered, "Never returned to Connected after a subsequent poll succeeded.");
        Assert.Equal(ChannelState.Connected, stateAtRecovery);
        Assert.Equal(0, disposeCountAtRecovery);
    }

    [Fact]
    public void APersistentNonTransportFaultBacksOffThePollGroupInterval()
    {
        var harness = new Harness();
        using ChannelWorker worker = new(
            Config(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () => new ThrowsOnReadTransport(),
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: _ => { });

        worker.RunOnce(); // connects

        Assert.Throws<InvalidOperationException>(() => worker.RunOnce());

        // The poll group's 1000ms interval should have doubled to 2000ms on that
        // failure, exactly like any other kind of poll failure. Too soon under
        // the doubled interval: nothing is due, so no fault fires and no work
        // happens at all.
        harness.Clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.False(worker.RunOnce());

        // Past the doubled interval: the group is due again and the same fault
        // fires again, proving it was rescheduled at the backed-off interval
        // rather than the plain 1000ms cadence.
        harness.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Throws<InvalidOperationException>(() => worker.RunOnce());
    }

    // --- Fix round 4: case-variant poll group names must not double-register ---
    //
    // PollGroupBuilder now matches tag.PollGroup to a poll group name
    // case-insensitively (poll-group names are one of the three kinds of name the
    // domain-wide OrdinalIgnoreCase rule covers - see CLAUDE.md). Made alone, that
    // fix is incomplete and actively harmful: two PollGroupDefinitions differing
    // only by case ("Fast" and "fast") would each independently ask
    // PollGroupBuilder for their tags and each get back the SAME merged request
    // set, so BuildSchedule's loop would register it twice under two
    // ordinal-distinct keys - doubling every transaction on a half-duplex bus.
    // The schedule key's poll-group-name segment is normalized (ToUpperInvariant)
    // alongside the PollGroupBuilder fix so both loop iterations land on the same
    // entry instead.

    [Fact]
    public void CaseVariantPollGroupNamesDoNotDoubleRegisterOrPollTwice()
    {
        DeviceProfile profile = new()
        {
            Id = "p",
            Name = "P",
            PollGroups =
            [
                new PollGroupDefinition { Name = "Fast", IntervalMs = 1000 },
                new PollGroupDefinition { Name = "fast", IntervalMs = 1000 },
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
                    PollGroup = "Fast",
                },
            ],
        };

        var harness = new Harness();
        Dictionary<string, DeviceProfile> profiles = new() { ["p"] = profile };
        using ChannelWorker worker = harness.Create(Config(), profiles);

        worker.RunOnce(); // connects
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        // A case-variant pair of poll group names describing the same tags must
        // collapse into ONE schedule entry, not two: before the schedule-key
        // normalization, this wrote the request to the wire twice for one due
        // tick.
        Assert.Single(harness.Transports[0].Written);
    }

    [Fact]
    public void DevicesWithCaseVariantIdsOnTheSameChannelAreNotMergedTogether()
    {
        // Device ids are deliberately NOT one of the three name kinds the
        // case-insensitive rule covers - only profile ids, tag names and
        // poll-group names are (see CLAUDE.md). The composite schedule key
        // "{device.Id}|{pollGroup.Name}" must therefore fold case only in its
        // poll-group-name half: folding the whole key case-insensitively (the
        // more obvious-looking fix) would silently merge two genuinely different
        // devices whose ids differ only by case into one ScheduledGroup, dropping
        // one device's tags from the schedule with no error whatsoever.
        ChannelConfig config = Config();
        config.Devices.Clear();
        config.Devices.Add(new DeviceInstance
        {
            Id = "Meter1",
            DisplayName = "Meter One",
            ProfileId = "p",
            SlaveId = 1,
        });
        config.Devices.Add(new DeviceInstance
        {
            Id = "meter1",
            DisplayName = "Meter One, Lowercase Id",
            ProfileId = "p",
            SlaveId = 2,
        });

        var harness = new Harness();
        using ChannelWorker worker = harness.Create(config);

        // tagKeys.AddRange(keys) (ChannelWorker.BuildSchedule) runs
        // unconditionally, completely independent of what groups[key] = ...
        // does right next to it - so both assertions below would still pass
        // even if `groups` silently merged the two devices into one entry.
        // This is exactly why the previous version of this test, which
        // checked only these two lines, could not fail no matter how the
        // composite key's case-folding was implemented.
        Assert.Contains(new TagKey("Meter1", "voltage"), worker.TagKeys);
        Assert.Contains(new TagKey("meter1", "voltage"), worker.TagKeys);

        // Driving actual polling is what tells the devices apart. If the
        // composite key folded its whole string case-insensitively (including
        // device.Id) instead of only its poll-group-name half, "Meter1|DEFAULT"
        // and "meter1|DEFAULT" collide: the second Register() call overwrites
        // the first in `groups`, and every lookup for either due key resolves
        // to the SAME ScheduledGroup - the one built from whichever device was
        // registered last. Device "Meter1" (slave id 1) would then never reach
        // the wire at all, no matter how many times the schedule fires.
        //
        // No scripted responses are needed to observe this: Write() happens
        // unconditionally before the response is even read (see
        // ModbusRtuClient.Transact), so the failure shows up as a missing
        // slave id in Written regardless of read outcome - both requests here
        // are left to time out (no response enqueued) purely to keep the test
        // from depending on which physical order the two due keys happen to
        // be processed in.
        worker.RunOnce(); // connects
        worker.RunOnce(); // both devices are due immediately on registration

        List<byte> slaveIdsWritten = [.. harness.Transports[0].Written.Select(frame => frame[0])];

        Assert.Contains((byte)1, slaveIdsWritten);
        Assert.Contains((byte)2, slaveIdsWritten);
    }

    // --- Fix round 5: inter-frame silence must follow every transaction outcome ---
    //
    // sleep(interFrameDelay) used to be the last statement of Execute, reached
    // only on success. A CRC error, a framing error, or an exception response all
    // used to skip it and go straight into the next attempt or the next request
    // with zero gap after the corrupted frame's last byte - degrading an already
    // marginal bus further, exactly backwards from what the retry exists to
    // achieve. Execute now runs the sleep in a finally, so it fires on every
    // outcome.

    [Fact]
    public void InterFrameDelayIsAppliedAfterACrcErrorNotJustAfterSuccess()
    {
        var harness = new Harness();
        List<TimeSpan> sleeps = [];

        using ChannelWorker worker = new(
            Config(retryCount: 2),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                var transport = new FakeSerialTransport();
                harness.Transports.Add(transport);
                return transport;
            },
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: sleeps.Add);

        worker.RunOnce(); // connects
        byte[] corrupt = GoodResponse();
        corrupt[^1] ^= 0xFF;
        harness.Transports[0].EnqueueResponse(corrupt);
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        // One sleep for the failed (CRC) attempt, one for the retry that
        // succeeded - the gap must follow every transaction outcome, not just a
        // successful one.
        Assert.Equal(2, sleeps.Count);
    }

    [Fact]
    public void InterFrameDelayIsAppliedAfterAnExceptionResponseWhichIsNeverRetried()
    {
        var harness = new Harness();
        List<TimeSpan> sleeps = [];

        using ChannelWorker worker = new(
            Config(retryCount: 3),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            () =>
            {
                var transport = new FakeSerialTransport();
                harness.Transports.Add(transport);
                return transport;
            },
            harness.Cache,
            harness.Stats,
            harness.Clock,
            sleep: sleeps.Add);

        worker.RunOnce(); // connects
        harness.Transports[0].EnqueueResponse(ModbusCrc.Append([0x01, 0x83, 0x02]));

        worker.RunOnce();

        // Not retried - an exception response is the slave rejecting the request
        // itself - so exactly one attempt, and the gap must still follow it.
        Assert.Single(sleeps);
    }
}
