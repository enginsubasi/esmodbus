using System.Globalization;
using EsModbus.Core.Audit;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

/// <summary>
/// Owns one COM port on one thread and runs one transaction at a time, because
/// RS-485 is half-duplex and concurrent transactions on a bus are collisions
/// rather than races that locking could resolve.
/// </summary>
public sealed class ChannelWorker : IDisposable
{
    private sealed record ScheduledGroup(
        DeviceInstance Device,
        IReadOnlyList<PollRequest> Requests,
        IReadOnlyList<TagKey> TagKeys);

    private static readonly TimeSpan MinReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

    private readonly ChannelConfig config;
    private readonly Func<ISerialTransport> transportFactory;
    private readonly TagCache cache;
    private readonly ChannelStats stats;
    private readonly IClock clock;
    private readonly Action<TimeSpan> sleep;
    private readonly PollScheduler scheduler;
    private readonly Dictionary<string, ScheduledGroup> groups = [];
    private readonly List<TagKey> tagKeys = [];
    private readonly TimeSpan interFrameDelay;
    private readonly TimeSpan responseTimeout;

    /// <summary>
    /// A burst of writes must not stop the bus reading anything, so the worker
    /// drains at most this many per tick and then polls regardless.
    /// </summary>
    public const int MaxWritesPerTick = 4;

    private readonly object writeGate = new();
    private readonly Queue<WriteRequest> writeQueue = new();
    private readonly IAuditLog? auditLog;
    private readonly string user;

    private readonly object stateGate = new();

    /// <summary>
    /// Guards <see cref="burst"/> and <see cref="burstBuffer"/>: set from the UI
    /// thread, read by the worker thread on every tick.
    /// </summary>
    private readonly object burstGate = new();
    private BurstRequest? burst;
    private BurstBuffer? burstBuffer;
    private DateTimeOffset nextBurstDue = DateTimeOffset.MinValue;

    /// <summary>Longest single sleep while waiting for the next burst read, so Stop stays responsive.</summary>
    private static readonly TimeSpan MaxBurstWait = TimeSpan.FromMilliseconds(100);

    private ISerialTransport? transport;
    private ModbusRtuClient? client;
    private CancellationTokenSource? cancellation;
    private Thread? thread;
    private TimeSpan reconnectDelay = MinReconnectDelay;
    private DateTimeOffset nextConnectAttempt = DateTimeOffset.MinValue;
    private ChannelState state = ChannelState.Stopped;

    /// <summary>
    /// Each device's factory default address, from its profile, for the factory
    /// reset check. Absent or null where the profile gives none.
    /// </summary>
    private readonly Dictionary<string, byte?> factoryAddresses = new(StringComparer.OrdinalIgnoreCase);

    public ChannelWorker(
        ChannelConfig config,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        Func<ISerialTransport> transportFactory,
        TagCache cache,
        ChannelStats stats,
        IClock clock,
        Action<TimeSpan>? sleep = null,
        IAuditLog? auditLog = null,
        string? user = null)
    {
        this.config = config;
        this.transportFactory = transportFactory;
        this.cache = cache;
        this.stats = stats;
        this.clock = clock;
        this.sleep = sleep ?? Thread.Sleep;
        this.auditLog = auditLog;
        this.user = user ?? Environment.UserName;

        interFrameDelay = config.InterFrameDelay();
        responseTimeout = TimeSpan.FromMilliseconds(config.ResponseTimeoutMs);
        scheduler = new PollScheduler(clock, MaxReconnectDelay);

        foreach (DeviceInstance device in config.Devices)
        {
            factoryAddresses[device.Id] = profiles.TryGetValue(device.ProfileId, out DeviceProfile? profile)
                ? profile.Discovery?.FactoryDefaultAddress
                : null;
        }

        BuildSchedule(profiles);
    }

    /// <summary>
    /// Read by the caller's thread (<see cref="Stop"/>) and written by the worker
    /// thread (<see cref="TryConnect"/>, <see cref="PollGroup"/>,
    /// <see cref="HandlePortLoss"/>), so both sides go through <see cref="stateGate"/>
    /// - the same guarded-field pattern as <c>TagCache</c> and <c>LogSink</c>.
    /// Against a non-responding slave, one poll group's retries alone can run past
    /// <see cref="Stop"/>'s join timeout, so this is a routine race, not a rare one.
    /// </summary>
    public ChannelState State
    {
        get
        {
            lock (stateGate)
            {
                return state;
            }
        }
    }

    /// <summary>The COM port this worker owns exclusively.</summary>
    public string PortName => config.Serial.PortName;

    /// <summary>
    /// False when <see cref="Stop"/> could not join the worker thread inside its
    /// two-second timeout, in which case that thread may still hold the port open —
    /// <see cref="Stop"/> deliberately leaves <c>thread</c> in place in exactly that
    /// case. Anything that intends to take the port over must check this rather than
    /// trusting <see cref="State"/>, which reads <c>Stopped</c> either way. Written
    /// only by <see cref="Start"/> and <see cref="Stop"/>, both of which run on the
    /// caller's thread, so a caller that stops and then reads this sees its own write.
    /// </summary>
    public bool IsPortReleased => thread is null;

    public event EventHandler<ChannelStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Raised once per write attempt, on the worker thread and outside every lock,
    /// under the same contract as <see cref="StateChanged"/>.
    /// </summary>
    public event EventHandler<WriteCompletedEventArgs>? WriteCompleted;

    public IReadOnlyList<TagKey> TagKeys => tagKeys;

    /// <summary>
    /// Replaces normal polling on this channel with repeated reads of one tag, or
    /// with null returns to normal polling. Writes keep draining first either way.
    /// Every other tag on the channel stops updating while a burst runs, and goes
    /// stale if it runs long enough: that is the price of the bus time, and the
    /// grid says so rather than hiding it.
    /// </summary>
    public void SetBurst(BurstRequest? request, BurstBuffer? buffer)
    {
        lock (burstGate)
        {
            burst = request is not null && buffer is not null ? request : null;
            burstBuffer = burst is null ? null : buffer;
            nextBurstDue = DateTimeOffset.MinValue;
        }
    }

    public bool IsBursting
    {
        get
        {
            lock (burstGate)
            {
                return burst is not null;
            }
        }
    }

    public void Start()
    {
        if (thread is not null)
        {
            return;
        }

        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;

        thread = new Thread(() =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    bool didWork;

                    try
                    {
                        didWork = RunOnce();
                    }
                    catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                    {
                        // A genuinely lost or concurrently-disposed port. Nothing may
                        // escape this thread: an unhandled exception here terminates
                        // the whole process, not just this channel. Faults become
                        // observable state instead, exactly like any other lost port,
                        // including the reconnect back-off so a persistent fault does
                        // not spin the loop hot.
                        SafelyHandleFault(() => HandlePortLoss(exception));
                        didWork = false;
                    }
                    catch (Exception exception)
                    {
                        // An unexpected, non-transport fault (a decode bug, say). The
                        // port itself may still be healthy, so this does not tear it
                        // down or force a reconnect cycle on the rest of the channel -
                        // it only makes the fault observable. Nothing may escape this
                        // thread regardless of cause.
                        SafelyHandleFault(() => SetState(ChannelState.Disconnected, exception.Message));
                        didWork = false;
                    }

                    if (!didWork)
                    {
                        TimeSpan wait = scheduler.TimeUntilNextDue();
                        sleep(wait == Timeout.InfiniteTimeSpan || wait > MinReconnectDelay
                            ? MinReconnectDelay
                            : wait);
                    }
                }
            }
            finally
            {
                // Whoever is still running owns the port. The worker closes its own
                // transport as its loop exits so a stopping thread that gave up on
                // Join never disposes a transport this thread might still be using.
                CloseTransport();
            }
        })
        {
            IsBackground = true,
            Name = $"esmodbus-{config.Id}",
        };

        thread.Start();
    }

    public void Stop()
    {
        cancellation?.Cancel();

        bool joined = thread is null || thread.Join(TimeSpan.FromSeconds(2));

        if (joined)
        {
            // The worker thread has genuinely exited (or never existed) and is no
            // longer touching the transport, so it is safe to tear everything down
            // from here.
            thread = null;
            cancellation?.Dispose();
            cancellation = null;
            CloseTransport();
        }

        // If the join timed out, `thread` and `cancellation` are deliberately left
        // in place rather than cleared: cancellation is already requested, so a
        // later Stop() call re-joins and re-evaluates instead of wrongly assuming
        // the thread already exited just because the field was nulled. Clearing
        // them here unconditionally previously let a second Stop() (or the
        // Dispose() that calls into this) believe it was safe to close the
        // transport while the worker thread was still running and still using it
        // - exactly the disposal race this method exists to prevent. The worker
        // thread closes its own transport in its own `finally` as its loop exits.

        SafelyHandleFault(() => SetState(ChannelState.Stopped, "Stopped by request."));
    }

    /// <summary>
    /// Executes at most one scheduler tick. Returns true when work was done.
    /// <see cref="Start"/> calls this in a loop; tests call it directly.
    /// </summary>
    public bool RunOnce()
    {
        if (transport is null || !transport.IsOpen)
        {
            // No write survives a disconnected channel. Held here, a queued write
            // would fire whenever the port next came back - minutes or hours
            // later, at a device whose situation may have changed - which is
            // exactly the silent replay the design rules out. Failing now costs
            // no bus time and lets the operator see it and decide.
            FailQueuedWrites("Channel is disconnected; the write was not sent.");
            return TryConnect();
        }

        // Writes drain first: an operator pressing send should not wait behind a
        // poll cycle. The cap is what stops that from starving monitoring.
        List<WriteRequest> writes = TakeWrites();

        foreach (WriteRequest request in writes)
        {
            if (!ExecuteWrite(request))
            {
                // The port vanished; abandon the rest of this tick.
                return true;
            }
        }

        BurstRequest? activeBurst;
        BurstBuffer? activeBuffer;

        lock (burstGate)
        {
            activeBurst = burst;
            activeBuffer = burstBuffer;
        }

        if (activeBurst is not null && activeBuffer is not null)
        {
            return RunBurst(activeBurst, activeBuffer) || writes.Count > 0;
        }

        IReadOnlyList<string> due = scheduler.TakeDue();

        if (due.Count == 0)
        {
            return writes.Count > 0;
        }

        foreach (string key in due)
        {
            if (!groups.TryGetValue(key, out ScheduledGroup? group))
            {
                continue;
            }

            bool completed;

            try
            {
                completed = PollGroup(key, group);
            }
            catch
            {
                // Anything reaching here is a non-transport fault: PollGroup /
                // ExecuteWithRetries already handle IOException/ObjectDisposedException
                // internally and return false rather than throwing, and TakeDue()
                // already advanced this key's NextDue once regardless of outcome. Without
                // this, a persistent fault (a decode bug, say) would retry this specific
                // group at full poll cadence forever instead of backing off like every
                // other kind of failure. State handling for the fault itself remains
                // Start()'s loop's responsibility; this only adds the missing scheduling
                // back-off before letting the exception continue on its way there.
                scheduler.ReportFailure(key);
                throw;
            }

            if (!completed)
            {
                // The port vanished; abandon the rest of this tick.
                return true;
            }
        }

        return true;
    }

    /// <summary>
    /// One burst read, or a short wait when the next one is not due yet. Never
    /// retried: a burst exists to show what the bus does right now, and a retry
    /// would hide exactly the faults someone watching it is looking for. A failed
    /// read is counted in the buffer and in <see cref="ChannelStats"/>.
    /// </summary>
    private bool RunBurst(BurstRequest request, BurstBuffer buffer)
    {
        DateTimeOffset now = clock.UtcNow;

        if (now < nextBurstDue)
        {
            TimeSpan wait = nextBurstDue - now;
            sleep(wait > MaxBurstWait ? MaxBurstWait : wait);
            return true;
        }

        DeviceInstance? device = config.Devices.FirstOrDefault(candidate => string.Equals(
            candidate.Id, request.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));

        ModbusRtuClient? active = client;

        if (device is null || active is null)
        {
            buffer.AddError(device is null
                ? $"Device '{request.DeviceInstanceId}' is not on this channel."
                : "Channel has no open client.");
            sleep(MaxBurstWait);
            return true;
        }

        nextBurstDue = now + request.Interval;
        TagDefinition tag = request.Tag;

        try
        {
            TagSample sample;

            if (tag.FunctionCode.IsBitFunction())
            {
                bool[] bits = active.ReadBits(device.SlaveId, tag.FunctionCode, tag.Address, 1);
                sample = TagValueDecoder.DecodeBit(tag, bits, 0, clock.UtcNow);
            }
            else
            {
                ushort[] registers = active.ReadRegisters(
                    device.SlaveId, tag.FunctionCode, tag.Address, (ushort)TagLayout.RegisterCount(tag));
                sample = TagValueDecoder.DecodeRegisters(tag, registers, 0, clock.UtcNow);
            }

            stats.RecordSuccess(device.SlaveId);
            buffer.Add(new BurstSample(sample.TimestampUtc, sample.Value));
        }
        catch (ModbusExceptionResponseException exception)
        {
            stats.RecordExceptionResponse(device.SlaveId);
            buffer.AddError(exception.Message);
        }
        catch (ModbusTimeoutException exception)
        {
            stats.RecordTimeout(device.SlaveId);
            buffer.AddError(exception.Message);
        }
        catch (ModbusCrcException exception)
        {
            stats.RecordCrcError(device.SlaveId);
            buffer.AddError(exception.Message);
        }
        catch (ModbusFramingException exception)
        {
            stats.RecordFramingError(device.SlaveId);
            buffer.AddError(exception.Message);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            HandlePortLoss(exception);
            return true;
        }

        sleep(interFrameDelay);
        return true;
    }

    public void Dispose()
    {
        // Stop() already owns whether it is safe to close the transport here (it
        // is not, if the worker thread is still running past the join timeout).
        // Disposing it unconditionally here would reopen exactly the disposal
        // race Stop() exists to avoid.
        Stop();
    }

    private void BuildSchedule(IReadOnlyDictionary<string, DeviceProfile> profiles)
    {
        foreach (DeviceInstance device in config.Devices.Where(d => d.Enabled))
        {
            if (!profiles.TryGetValue(device.ProfileId, out DeviceProfile? profile))
            {
                // A workspace referencing a deleted profile must not crash the channel.
                continue;
            }

            foreach (PollGroupDefinition pollGroup in profile.PollGroups)
            {
                IReadOnlyList<PollRequest> requests =
                    PollGroupBuilder.Build(device, profile, pollGroup.Name);

                if (requests.Count == 0)
                {
                    continue;
                }

                int intervalMs = device.IntervalMsFor(pollGroup);

                if (intervalMs <= 0)
                {
                    // PollScheduler.Register throws on a non-positive interval. A single
                    // misconfigured poll group must not crash the whole channel any more
                    // than a device referencing a deleted profile should; skip just this
                    // group so every other device and poll group still runs.
                    continue;
                }

                List<TagKey> keys =
                [
                    .. requests
                        .SelectMany(request => request.Tags)
                        .Select(entry => new TagKey(device.Id, entry.Tag.Name)),
                ];

                // The poll-group-name half of this key must fold case (see
                // PollGroupBuilder): two PollGroupDefinitions differing only by
                // case - "Fast" and "fast" - describe tags PollGroupBuilder now
                // merges into an identical request set for either name, so both
                // loop iterations must land on the SAME schedule entry or the
                // group gets registered and polled twice, doubling traffic on a
                // half-duplex bus. Normalizing just this segment (rather than
                // making the dictionary itself OrdinalIgnoreCase) keeps device.Id
                // equality ordinal, matching every other place device ids are
                // compared - device ids are not one of the three name kinds
                // (profile id, tag name, poll-group name) the domain-wide
                // case-insensitive rule covers, and a case-insensitive dictionary
                // here would silently merge two distinct devices whose ids differ
                // only by case into one ScheduledGroup, silently dropping one
                // device's tags from the schedule entirely.
                string key = $"{device.Id}|{pollGroup.Name.ToUpperInvariant()}";
                groups[key] = new ScheduledGroup(device, requests, keys);
                tagKeys.AddRange(keys);

                scheduler.Register(key, TimeSpan.FromMilliseconds(intervalMs));
            }
        }
    }

    public int PendingWriteCount
    {
        get
        {
            lock (writeGate)
            {
                return writeQueue.Count;
            }
        }
    }

    /// <summary>Called from the UI thread while the worker thread drains.</summary>
    public void EnqueueWrite(WriteRequest request)
    {
        lock (writeGate)
        {
            writeQueue.Enqueue(request);
        }
    }

    /// <summary>
    /// Empties the queue and records each request as Failed. Uncapped, unlike the
    /// drain: the cap exists to protect bus time, and none is being spent here.
    /// </summary>
    private void FailQueuedWrites(string reason)
    {
        List<WriteRequest> abandoned;

        lock (writeGate)
        {
            if (writeQueue.Count == 0)
            {
                return;
            }

            abandoned = [.. writeQueue];
            writeQueue.Clear();
        }

        foreach (WriteRequest request in abandoned)
        {
            auditLog?.Record(new AuditEntry(
                clock.UtcNow,
                user,
                request.DeviceInstanceId,
                request.Tag.Name,
                CachedValue(new TagKey(request.DeviceInstanceId, request.Tag.Name)),
                string.Empty,
                string.Empty,
                WriteOutcome.Failed,
                reason));

            RaiseWriteCompleted(
                request, WriteOutcome.Failed, string.Empty, string.Empty, reason);
        }
    }

    private List<WriteRequest> TakeWrites()
    {
        List<WriteRequest> taken = [];

        lock (writeGate)
        {
            while (taken.Count < MaxWritesPerTick && writeQueue.Count > 0)
            {
                taken.Add(writeQueue.Dequeue());
            }
        }

        return taken;
    }

    /// <summary>
    /// Sends one write: policy gate, encode, write, read-back, audit, cache.
    /// Returns false only when the port was lost, which ends the tick.
    /// </summary>
    private bool ExecuteWrite(WriteRequest request)
    {
        // OrdinalIgnoreCase because WorkspaceValidator rejects device ids that
        // collide under that same comparer, so at most one device can match.
        DeviceInstance? device = config.Devices.FirstOrDefault(
            candidate => string.Equals(
                candidate.Id, request.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));

        if (device is null)
        {
            // No device on this channel can satisfy the request. Dropping it is the
            // only option that does not leave an unroutable write at the head of
            // the queue forever.
            return true;
        }

        TagKey key = new(request.DeviceInstanceId, request.Tag.Name);
        string oldValue = CachedValue(key);
        string sentValue = string.Empty;
        string readBackValue = string.Empty;
        string reason = string.Empty;
        WriteOutcome result = WriteOutcome.Failed;

        try
        {
            // The engine-side gate. WritePolicy is the same implementation the view
            // model calls, so the two cannot drift into disagreeing about what is
            // allowed on the wire.
            WriteCheck check = WritePolicy.Check(request.Tag, request.Value);

            if (check.Allowed)
            {
                check = SlaveAddressPolicy.Check(
                    config.Devices, request.DeviceInstanceId, request.Tag, request.Value,
                    factoryAddresses.GetValueOrDefault(request.DeviceInstanceId));
            }

            if (!check.Allowed)
            {
                result = WriteOutcome.Rejected;
                reason = check.Reason ?? string.Empty;
                return true;
            }

            ModbusRtuClient active = client
                ?? throw new IOException("Channel has no open client.");

            // Retried on timeout, CRC and framing faults exactly like a read, and
            // for the same reason: a marginal bus should not lose a setpoint that a
            // second attempt would land. Safe to repeat because FC 05, 06 and 16
            // are idempotent - the same frame twice leaves the same register value.
            // An exception response breaks out immediately: the slave rejected the
            // request itself, so repeating it is pure bus noise.
            bool sent = false;

            for (int attempt = 0; attempt < Math.Max(1, config.RetryCount) && !sent; attempt++)
            {
                try
                {
                    SendWrite(active, device, request, ref oldValue, ref sentValue);
                    stats.RecordSuccess(device.SlaveId);
                    sent = true;
                }
                catch (ModbusExceptionResponseException exception)
                {
                    stats.RecordExceptionResponse(device.SlaveId);
                    reason = exception.Message;
                    sleep(interFrameDelay);
                    break;
                }
                catch (ModbusTimeoutException exception)
                {
                    stats.RecordTimeout(device.SlaveId);
                    reason = exception.Message;
                    sleep(interFrameDelay);
                }
                catch (ModbusCrcException exception)
                {
                    stats.RecordCrcError(device.SlaveId);
                    reason = exception.Message;
                    sleep(interFrameDelay);
                }
                catch (ModbusFramingException exception)
                {
                    stats.RecordFramingError(device.SlaveId);
                    reason = exception.Message;
                    sleep(interFrameDelay);
                }
            }

            if (!sent)
            {
                return true;
            }

            result = WriteOutcome.Written;
            reason = string.Empty;

            if (request.Tag.Role == TagRole.SlaveAddress)
            {
                // The device answered from its old address and is about to leave
                // it, so a read-back sent there can only fail. The next poll at the
                // new address is the confirmation; the cache keeps the last read.
                reason = SlaveAddressPolicy.MovedReason;
            }
            else if (request.Tag.Role == TagRole.FactoryReset)
            {
                // The same: the device answered at its old address and line
                // settings and is leaving both.
                reason = SlaveAddressPolicy.FactoryResetReason;
            }
            else if (request.Tag.Access == TagAccess.WriteOnly)
            {
                // A WriteOnly tag cannot be verified by definition, and pretending
                // otherwise would be worse than saying so.
                reason = "WriteOnly tag, not verifiable";
                MarkUncertain(key, request.Value);
            }
            else
            {
                readBackValue = ReadBackWithRetry(active, device, request.Tag, key, out reason);

                if (readBackValue.Length == 0)
                {
                    // The write went out; what the device now holds is unknown. That
                    // is not a failed write, and recording it as one would mislead
                    // whoever reads the log later.
                    MarkUncertain(key, request.Value);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            reason = exception.Message;
            HandlePortLoss(exception);
            return false;
        }
        finally
        {
            auditLog?.Record(new AuditEntry(
                clock.UtcNow,
                user,
                request.DeviceInstanceId,
                request.Tag.Name,
                oldValue,
                sentValue,
                readBackValue,
                result,
                reason));

            // On EVERY outcome, matching the fix Phase 1's final review applied to
            // Execute. A write path that skipped the 3.5-character silence would
            // reintroduce the bug that was just closed.
            sleep(interFrameDelay);

            RaiseWriteCompleted(request, result, sentValue, readBackValue, reason);
        }

        return true;
    }

    /// <summary>
    /// Raised outside every lock and never allowed to escape: a subscriber
    /// marshalling to the UI thread would otherwise deadlock this worker, and one
    /// that throws would take down the poll loop with it.
    /// </summary>
    private void RaiseWriteCompleted(
        WriteRequest request,
        WriteOutcome outcome,
        string sentValue,
        string readBackValue,
        string reason)
    {
        try
        {
            WriteCompleted?.Invoke(this, new WriteCompletedEventArgs(
                request.DeviceInstanceId,
                request.Tag.Name,
                outcome,
                sentValue,
                readBackValue,
                reason));
        }
        catch
        {
            // A broken subscriber is not a reason to stop polling a live bus.
        }
    }

    /// <summary>
    /// One attempt at putting the value on the wire. Called inside the retry loop,
    /// so a bit tag re-reads its register on every attempt rather than reusing a
    /// value read before a fault - the register may have moved in between.
    /// </summary>
    private void SendWrite(
        ModbusRtuClient active,
        DeviceInstance device,
        WriteRequest request,
        ref string oldValue,
        ref string sentValue)
    {
        if (TagValueEncoder.RequiresReadModifyWrite(request.Tag))
        {
            // Modbus RTU is single-master and this application is the master, so
            // nothing else initiates traffic between this read and its write, and
            // no poll is interleaved. The residual hazard is the device changing
            // another bit of the register in that window; the audit row records
            // the whole register before and after so a clobbered bit is visible.
            ushort[] current = active.ReadRegisters(
                device.SlaveId, request.Tag.FunctionCode, request.Tag.Address, 1);

            oldValue = current[0].ToString(CultureInfo.InvariantCulture);

            ushort modified = TagValueEncoder.ApplyBit(
                current[0], request.Tag.BitIndex!.Value, request.Value != 0);

            sentValue = modified.ToString(CultureInfo.InvariantCulture);

            // Two transactions back to back: the device needs the inter-frame
            // silence after its own response before it will accept the next frame.
            sleep(interFrameDelay);
            active.WriteSingleRegister(device.SlaveId, request.Tag.Address, modified);

            return;
        }

        EncodedWrite encoded = TagValueEncoder.Encode(request.Tag, request.Value);
        sentValue = encoded.RawDisplay;

        switch (encoded.FunctionCode)
        {
            case FunctionCode.WriteSingleCoil:
                active.WriteSingleCoil(device.SlaveId, encoded.Address, encoded.CoilValue);
                break;
            case FunctionCode.WriteSingleRegister:
                active.WriteSingleRegister(device.SlaveId, encoded.Address, encoded.Registers[0]);
                break;
            default:
                active.WriteMultipleRegisters(device.SlaveId, encoded.Address, encoded.Registers);
                break;
        }
    }

    /// <summary>
    /// The read-back under the same fault policy as the write: timeout, CRC and
    /// framing faults are retried up to <see cref="ChannelConfig.RetryCount"/>,
    /// an exception response is not. A device that persists a setting stalls
    /// while it programs flash and drops the first frame after the write, so a
    /// single attempt would report nearly every configuration write as
    /// unconfirmed. Each attempt is preceded by the inter-frame silence the
    /// device needs after its own response. Returns the read-back value, or an
    /// empty string with <paramref name="reason"/> set when every attempt failed.
    /// </summary>
    private string ReadBackWithRetry(
        ModbusRtuClient active,
        DeviceInstance device,
        TagDefinition tag,
        TagKey key,
        out string reason)
    {
        reason = string.Empty;

        for (int attempt = 0; attempt < Math.Max(1, config.RetryCount); attempt++)
        {
            sleep(interFrameDelay);

            try
            {
                string value = ReadBack(active, device, tag, key);
                stats.RecordSuccess(device.SlaveId);
                reason = string.Empty;
                return value;
            }
            catch (ModbusExceptionResponseException exception)
            {
                stats.RecordExceptionResponse(device.SlaveId);
                reason = exception.Message;
                return string.Empty;
            }
            catch (ModbusTimeoutException exception)
            {
                stats.RecordTimeout(device.SlaveId);
                reason = exception.Message;
            }
            catch (ModbusCrcException exception)
            {
                stats.RecordCrcError(device.SlaveId);
                reason = exception.Message;
            }
            catch (ModbusFramingException exception)
            {
                stats.RecordFramingError(device.SlaveId);
                reason = exception.Message;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Reads the tag back through the same decode path a poll uses, so the grid
    /// shows what the device holds rather than what the operator typed.
    /// </summary>
    private string ReadBack(
        ModbusRtuClient active,
        DeviceInstance device,
        TagDefinition tag,
        TagKey key)
    {
        DateTimeOffset now = clock.UtcNow;

        // The tag's own read function code, not the write code it was just sent with.
        if (tag.FunctionCode.IsBitFunction())
        {
            bool[] bits = active.ReadBits(device.SlaveId, tag.FunctionCode, tag.Address, 1);
            TagSample sample = TagValueDecoder.DecodeBit(tag, bits, 0, now);
            cache.Update(key, sample);
            return Format(sample.Value);
        }

        ushort[] registers = active.ReadRegisters(
            device.SlaveId, tag.FunctionCode, tag.Address, (ushort)TagLayout.RegisterCount(tag));

        TagSample decoded = TagValueDecoder.DecodeRegisters(tag, registers, 0, now);
        cache.Update(key, decoded);

        // For a bit tag the audit records the WHOLE register, not the selected bit,
        // so a bit clobbered by the read-modify-write is visible afterwards. The
        // cache still gets the decoded bit, because that is what the grid shows.
        return tag.BitIndex is not null
            ? registers[0].ToString(CultureInfo.InvariantCulture)
            : Format(decoded.Value);
    }

    private void MarkUncertain(TagKey key, double value) =>
        cache.Update(key, new TagSample(value, null, TagQuality.Uncertain, clock.UtcNow));

    private string CachedValue(TagKey key) =>
        cache.TryGet(key, out TagSample sample) && sample.Quality != TagQuality.Bad
            ? Format(sample.Value)
            : string.Empty;

    // InvariantCulture, unlike WritePolicy's human-facing messages: these are data
    // fields in a CSV, and the historian sets the same precedent.
    private static string Format(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private bool TryConnect()
    {
        if (clock.UtcNow < nextConnectAttempt)
        {
            return false;
        }

        SetState(ChannelState.Connecting, $"Opening {config.Serial.PortName}.");

        try
        {
            transport = transportFactory();
            transport.Open();
            client = new ModbusRtuClient(transport, responseTimeout);
            reconnectDelay = MinReconnectDelay;
            SetState(ChannelState.Connected, null);
            return true;
        }
        catch (Exception exception)
        {
            CloseTransport();
            ScheduleReconnect();
            SetState(ChannelState.Disconnected, exception.Message);
            return false;
        }
    }

    private bool PollGroup(string schedulerKey, ScheduledGroup group)
    {
        bool allSucceeded = true;

        foreach (PollRequest request in group.Requests)
        {
            TransactionOutcome outcome = ExecuteWithRetries(request, group.Device.Id);

            if (outcome == TransactionOutcome.PortLost)
            {
                return false;
            }

            if (outcome == TransactionOutcome.Failed)
            {
                allSucceeded = false;
                cache.MarkBad(
                    request.Tags.Select(entry => new TagKey(group.Device.Id, entry.Tag.Name)),
                    clock.UtcNow);
            }
        }

        if (allSucceeded)
        {
            scheduler.ReportSuccess(schedulerKey);

            // A non-transport fault (a decode bug, say) sets Disconnected without
            // closing the transport - see the catch in Start()'s loop - so that an
            // otherwise-healthy port is not torn down over a bug that has nothing
            // to do with it. But that leaves nothing to ever report the channel as
            // working again: TryConnect() is the only other place that sets state,
            // and it never runs while the transport is still open. A poll group
            // that gets here has, by construction, just completed a fully
            // successful transaction on the still-open transport, which is
            // conclusive proof the channel is working - so report that. SetState
            // is a no-op when already Connected, so this stays silent in the
            // normal case and only fires on genuine recovery.
            if (State == ChannelState.Disconnected)
            {
                // Every other SetState call reachable from this thread is wrapped in
                // SafelyHandleFault; this was the one that was not. A throwing
                // StateChanged subscriber escaping here would land in RunOnce's
                // catch after scheduler.ReportSuccess already ran for this tick,
                // firing ReportFailure for the same success and then flipping back
                // to Disconnected right after a genuine recovery.
                SafelyHandleFault(() => SetState(ChannelState.Connected, null));
            }
        }
        else
        {
            scheduler.ReportFailure(schedulerKey);
        }

        return true;
    }

    private enum TransactionOutcome
    {
        Succeeded,
        Failed,
        PortLost,
    }

    private TransactionOutcome ExecuteWithRetries(PollRequest request, string deviceId)
    {
        for (int attempt = 0; attempt < Math.Max(1, config.RetryCount); attempt++)
        {
            try
            {
                Execute(request, deviceId);
                stats.RecordSuccess(request.SlaveId);
                return TransactionOutcome.Succeeded;
            }
            catch (ModbusExceptionResponseException)
            {
                // The slave rejected the request itself. Repeating it is pure bus noise.
                stats.RecordExceptionResponse(request.SlaveId);
                return TransactionOutcome.Failed;
            }
            catch (ModbusTimeoutException)
            {
                stats.RecordTimeout(request.SlaveId);
            }
            catch (ModbusCrcException)
            {
                stats.RecordCrcError(request.SlaveId);
            }
            catch (ModbusFramingException)
            {
                stats.RecordFramingError(request.SlaveId);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // ObjectDisposedException means a concurrent Stop()/Close() disposed
                // the transport out from under an in-flight transaction. That is a
                // lost port exactly like an IOException, not a bug to crash on.
                HandlePortLoss(exception);
                return TransactionOutcome.PortLost;
            }
        }

        return TransactionOutcome.Failed;
    }

    private void Execute(PollRequest request, string deviceId)
    {
        try
        {
            ModbusRtuClient active = client
                ?? throw new IOException("Channel has no open client.");

            DateTimeOffset now = clock.UtcNow;
            List<KeyValuePair<TagKey, TagSample>> updates = [];

            if (request.FunctionCode.IsBitFunction())
            {
                bool[] bits = active.ReadBits(
                    request.SlaveId, request.FunctionCode, request.StartAddress, request.Quantity);

                foreach (PollRequestTag entry in request.Tags)
                {
                    updates.Add(new(
                        new TagKey(deviceId, entry.Tag.Name),
                        TagValueDecoder.DecodeBit(entry.Tag, bits, entry.RegisterOffset, now)));
                }
            }
            else
            {
                ushort[] registers = active.ReadRegisters(
                    request.SlaveId, request.FunctionCode, request.StartAddress, request.Quantity);

                foreach (PollRequestTag entry in request.Tags)
                {
                    updates.Add(new(
                        new TagKey(deviceId, entry.Tag.Name),
                        TagValueDecoder.DecodeRegisters(entry.Tag, registers, entry.RegisterOffset, now)));
                }
            }

            cache.UpdateMany(updates);
        }
        finally
        {
            // RTU requires 3.5 character times of silence between frames. This must
            // run after every transaction outcome, not just success: a CRC error,
            // a framing error and an exception response all reach here via this
            // finally on their way back out to ExecuteWithRetries, and skipping the
            // gap on exactly those paths means the next attempt - a retry, or the
            // next request in the group - transmits with zero silence after a
            // corrupted frame's last byte, degrading an already-marginal bus
            // further. (A timeout already leaves the bus silent for the whole
            // timeout, so the extra gap in that one case is harmless, not required.)
            sleep(interFrameDelay);
        }
    }

    private void HandlePortLoss(Exception exception)
    {
        CloseTransport();
        cache.MarkBad(tagKeys, clock.UtcNow);
        ScheduleReconnect();
        SetState(ChannelState.Disconnected, exception.Message);
    }

    private void ScheduleReconnect()
    {
        nextConnectAttempt = clock.UtcNow + reconnectDelay;
        reconnectDelay = reconnectDelay * 2 > MaxReconnectDelay
            ? MaxReconnectDelay
            : reconnectDelay * 2;
    }

    private void CloseTransport()
    {
        transport?.Dispose();
        transport = null;
        client = null;
    }

    private void SetState(ChannelState newState, string? reason)
    {
        lock (stateGate)
        {
            if (state == newState)
            {
                return;
            }

            state = newState;
        }

        // Raised outside the lock: StateChanged runs arbitrary caller code (the
        // UI's marshalling, logging, ...), and invoking that while still holding
        // stateGate would risk a deadlock against anything that reads State from
        // inside its own handler.
        StateChanged?.Invoke(this, new ChannelStateChangedEventArgs(newState, reason));
    }

    /// <summary>
    /// Runs a fault-handling step (a state transition, closing the transport, ...)
    /// and swallows anything it throws. <see cref="StateChanged"/> subscribers run
    /// arbitrary caller code; a bug in one must not propagate out of a fault handler
    /// and crash the caller of <see cref="Stop"/>, or, worse, terminate the whole
    /// process from inside <see cref="Start"/>'s background thread. There is nowhere
    /// lower to report it to in Phase 1, so it is dropped here.
    /// </summary>
    private static void SafelyHandleFault(Action action)
    {
        try
        {
            action();
        }
        catch
        {
        }
    }
}
