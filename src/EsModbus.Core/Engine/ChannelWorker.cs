using EsModbus.Core.Diagnostics;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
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

    private ISerialTransport? transport;
    private ModbusRtuClient? client;
    private CancellationTokenSource? cancellation;
    private Thread? thread;
    private TimeSpan reconnectDelay = MinReconnectDelay;
    private DateTimeOffset nextConnectAttempt = DateTimeOffset.MinValue;

    public ChannelWorker(
        ChannelConfig config,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        Func<ISerialTransport> transportFactory,
        TagCache cache,
        ChannelStats stats,
        IClock clock,
        Action<TimeSpan>? sleep = null)
    {
        this.config = config;
        this.transportFactory = transportFactory;
        this.cache = cache;
        this.stats = stats;
        this.clock = clock;
        this.sleep = sleep ?? Thread.Sleep;

        interFrameDelay = config.InterFrameDelay();
        responseTimeout = TimeSpan.FromMilliseconds(config.ResponseTimeoutMs);
        scheduler = new PollScheduler(clock, MaxReconnectDelay);

        BuildSchedule(profiles);
    }

    public ChannelState State { get; private set; } = ChannelState.Stopped;

    public event EventHandler<ChannelStateChangedEventArgs>? StateChanged;

    public IReadOnlyList<TagKey> TagKeys => tagKeys;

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
                    catch (Exception exception)
                    {
                        // Nothing may escape this thread: an unhandled exception here
                        // terminates the whole process, not just this channel. Faults
                        // become observable state instead, exactly like a lost port,
                        // including the reconnect back-off so a persistent fault does
                        // not spin the loop hot.
                        HandlePortLoss(exception);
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

        thread = null;
        cancellation?.Dispose();
        cancellation = null;

        if (joined)
        {
            // The worker thread has exited (or never existed) and is no longer
            // touching the transport, so it is safe to close it from here.
            CloseTransport();
        }

        // If the join timed out, the worker thread is still running and still owns
        // the transport; it will close it itself in its own `finally` as its loop
        // exits. Closing it here too would race whatever transaction is in flight.

        SetState(ChannelState.Stopped, "Stopped by request.");
    }

    /// <summary>
    /// Executes at most one scheduler tick. Returns true when work was done.
    /// <see cref="Start"/> calls this in a loop; tests call it directly.
    /// </summary>
    public bool RunOnce()
    {
        if (transport is null || !transport.IsOpen)
        {
            return TryConnect();
        }

        IReadOnlyList<string> due = scheduler.TakeDue();

        if (due.Count == 0)
        {
            return false;
        }

        foreach (string key in due)
        {
            if (!groups.TryGetValue(key, out ScheduledGroup? group))
            {
                continue;
            }

            if (!PollGroup(key, group))
            {
                // The port vanished; abandon the rest of this tick.
                return true;
            }
        }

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

                string key = $"{device.Id}|{pollGroup.Name}";
                groups[key] = new ScheduledGroup(device, requests, keys);
                tagKeys.AddRange(keys);

                scheduler.Register(key, TimeSpan.FromMilliseconds(intervalMs));
            }
        }
    }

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

        // RTU requires 3.5 character times of silence between frames. Skipping this
        // produces intermittent, unreproducible corruption on busy buses.
        sleep(interFrameDelay);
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

    private void SetState(ChannelState state, string? reason)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(this, new ChannelStateChangedEventArgs(state, reason));
    }
}
