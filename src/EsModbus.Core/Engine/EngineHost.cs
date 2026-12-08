using System.Globalization;
using EsModbus.Core.Audit;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

public sealed class EngineHostOptions
{
    /// <summary>
    /// Change notifications are batched to this rate. Two hundred tags at 115200
    /// baud would otherwise saturate the WPF render thread.
    /// </summary>
    public TimeSpan UiFlushInterval { get; set; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan TrendWindow { get; set; } = TimeSpan.FromMinutes(60);

    public int MaxTrendSamplesPerTag { get; set; } = 5000;

    /// <summary>A Good sample older than this is downgraded to Stale.</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How each worker waits between ticks. Null means <see cref="Thread.Sleep(TimeSpan)"/>,
    /// which is what production wants. Injected for the same reason
    /// <c>transportFactory</c> is: a test that starts real workers would otherwise
    /// spend the worker's idle second per channel in real time, and no test in this
    /// solution waits in real time.
    /// </summary>
    public Action<TimeSpan>? WorkerSleep { get; set; }
}

public sealed record ChannelHandle(string Id, ChannelWorker Worker, ChannelStats Stats);

/// <summary>
/// Exclusive use of one COM port, borrowed from the channels that own it. A
/// <see cref="ChannelWorker"/> owns its port exclusively and RS-485 is half-duplex,
/// so a scan and a running channel on the same port are a bus collision, not a race
/// that locking resolves. Dispose restarts whatever was running when the lease was
/// taken; leaving a channel stopped after a scan is a defect, so callers put this in
/// a <c>using</c> or a <c>finally</c> and never in a bare block.
/// </summary>
public sealed class PortLease : IDisposable
{
    private readonly List<ChannelWorker> restart;
    private bool released;

    internal PortLease(List<ChannelWorker> restart) => this.restart = restart;

    public void Dispose()
    {
        if (released)
        {
            return;
        }

        released = true;

        foreach (ChannelWorker worker in restart)
        {
            worker.Start();
        }
    }
}

/// <summary>
/// Everything the UI talks to: one worker per channel, the shared tag cache, the
/// historian and the trend buffer, plus coalesced change notification.
/// </summary>
public sealed class EngineHost : IDisposable
{
    private readonly IHistorian historian;
    private readonly IAuditLog? auditLog;
    private readonly IClock clock;
    private readonly EngineHostOptions options;
    private readonly List<ChannelHandle> channels = [];

    private readonly Dictionary<string, ChannelWorker> workersByDevice =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The devices sharing each device's bus, for the slave address collision check.</summary>
    private readonly Dictionary<string, IReadOnlyList<DeviceInstance>> channelDevicesByDevice =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each device's factory default address, for the factory reset collision check.</summary>
    private readonly Dictionary<string, byte?> factoryAddressByDevice =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolved once and shared with every worker, so all audit rows agree.</summary>
    private readonly string user = Environment.UserName;
    private readonly object gate = new();
    private readonly HashSet<TagKey> pending = [];

    private DateTimeOffset lastFlush;

    public EngineHost(
        Workspace workspace,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IHistorian historian,
        IClock clock,
        EngineHostOptions options,
        Func<ChannelConfig, ISerialTransport>? transportFactory = null,
        IAuditLog? auditLog = null)
    {
        this.historian = historian;
        this.clock = clock;
        this.options = options;
        this.auditLog = auditLog;

        Cache = new TagCache();
        Trend = new TrendBuffer(options.TrendWindow, options.MaxTrendSamplesPerTag);
        lastFlush = clock.UtcNow;

        Cache.Changed += OnCacheChanged;

        Func<ChannelConfig, ISerialTransport> factory =
            transportFactory ?? (config => new SerialPortTransport(config.Serial));

        foreach (ChannelConfig config in workspace.Channels.Where(c => c.Enabled))
        {
            var stats = new ChannelStats();
            var worker = new ChannelWorker(
                config, profiles, () => factory(config), Cache, stats, clock,
                sleep: options.WorkerSleep, auditLog: auditLog, user: user);

            worker.WriteCompleted += OnWriteCompleted;
            channels.Add(new ChannelHandle(config.Id, worker, stats));

            // Writes are addressed by device, not by channel, so the routing table
            // is built here rather than searched on every write. OrdinalIgnoreCase
            // matches WorkspaceValidator, which rejects device ids colliding under
            // that comparer - so no two devices can contend for one slot.
            foreach (DeviceInstance device in config.Devices)
            {
                workersByDevice[device.Id] = worker;
                channelDevicesByDevice[device.Id] = config.Devices;
                factoryAddressByDevice[device.Id] =
                    profiles.TryGetValue(device.ProfileId, out DeviceProfile? profile)
                        ? profile.Discovery?.FactoryDefaultAddress
                        : null;
            }
        }
    }

    public TagCache Cache { get; }

    /// <summary>
    /// Starts a burst on the channel that owns the device, ending any burst already
    /// running anywhere: one burst at a time keeps "which bus is not polling" a
    /// single, obvious answer. Returns the buffer the samples arrive in, or null
    /// when no enabled channel has that device.
    /// </summary>
    public BurstBuffer? StartBurst(string deviceInstanceId, TagDefinition tag, TimeSpan interval)
    {
        StopBurst();

        if (!workersByDevice.TryGetValue(deviceInstanceId, out ChannelWorker? worker))
        {
            return null;
        }

        var buffer = new BurstBuffer();
        worker.SetBurst(new BurstRequest(deviceInstanceId, tag, interval), buffer);
        return buffer;
    }

    /// <summary>Returns every channel to normal polling.</summary>
    public void StopBurst()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.SetBurst(null, null);
        }
    }

    public TrendBuffer Trend { get; }

    public IReadOnlyList<ChannelHandle> Channels => channels;

    public event EventHandler<TagChangedEventArgs>? TagsChanged;

    /// <summary>
    /// Every write attempt on every channel, so the UI can tell the operator what
    /// became of a value they sent. Raised on a worker thread, unbatched: writes
    /// are rare, and each one is a deliberate act somebody is waiting on.
    /// </summary>
    public event EventHandler<WriteCompletedEventArgs>? WriteCompleted;

    /// <summary>
    /// The pre-flight gate, for a caller that wants to reject a value before
    /// asking the operator to confirm it. A denial is recorded in the audit trail
    /// here, because a value refused at the UI never reaches a channel worker and
    /// would otherwise leave no trace at all — and an operator repeatedly pushing
    /// a value past its limit is exactly what the trail exists to reveal.
    /// </summary>
    public WriteCheck CheckWrite(string deviceInstanceId, TagDefinition tag, double value)
    {
        WriteCheck check = WritePolicy.Check(tag, value);

        if (check.Allowed && channelDevicesByDevice.TryGetValue(
                deviceInstanceId, out IReadOnlyList<DeviceInstance>? channelDevices))
        {
            check = SlaveAddressPolicy.Check(
                channelDevices, deviceInstanceId, tag, value,
                factoryAddressByDevice.GetValueOrDefault(deviceInstanceId));
        }

        if (!check.Allowed)
        {
            RecordDenial(
                deviceInstanceId, tag, WriteOutcome.Rejected, check.Reason ?? string.Empty);
        }

        return check;
    }

    /// <summary>
    /// Queues one operator-initiated write on the worker that owns the device.
    /// Returns the policy verdict; a denial never reaches the wire.
    /// </summary>
    public WriteCheck Write(string deviceInstanceId, TagDefinition tag, double value)
    {
        // The same check CheckWrite ran, so a caller that skipped it is still
        // safe, and ChannelWorker runs it once more immediately before building
        // the frame. One implementation, three callers, no room to drift.
        WriteCheck check = CheckWrite(deviceInstanceId, tag, value);

        if (!check.Allowed)
        {
            return check;
        }

        if (!workersByDevice.TryGetValue(deviceInstanceId, out ChannelWorker? worker))
        {
            // A reason, not an exception: faults are observable state, never
            // something thrown into the UI. Recorded as Failed rather than
            // Rejected - nothing was wrong with the value, the route was missing.
            string reason = $"Device '{deviceInstanceId}' is not on any enabled channel.";
            RecordDenial(deviceInstanceId, tag, WriteOutcome.Failed, reason);

            return WriteCheck.Deny(reason);
        }

        worker.EnqueueWrite(new WriteRequest
        {
            DeviceInstanceId = deviceInstanceId,
            Tag = tag,
            Value = value,
            EnqueuedUtc = clock.UtcNow,
        });

        return WriteCheck.Ok();
    }

    /// <summary>
    /// An attempt that never reached a channel worker. Sent and read-back columns
    /// are empty because nothing went out; the old value comes from the cache so
    /// the row still says what the operator was looking at when they tried.
    /// </summary>
    private void RecordDenial(
        string deviceInstanceId,
        TagDefinition tag,
        WriteOutcome outcome,
        string reason)
    {
        string oldValue = Cache.TryGet(new TagKey(deviceInstanceId, tag.Name), out TagSample sample)
            && sample.Quality != TagQuality.Bad
                ? sample.Value.ToString("0.###", CultureInfo.InvariantCulture)
                : string.Empty;

        auditLog?.Record(new AuditEntry(
            clock.UtcNow,
            user,
            deviceInstanceId,
            tag.Name,
            oldValue,
            string.Empty,
            string.Empty,
            outcome,
            reason));
    }

    public void Start()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.Start();
        }
    }

    public void Stop()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.Stop();
        }

        historian.Flush();
        auditLog?.Flush();
    }

    /// <summary>
    /// Stops every channel on <paramref name="portName"/> and hands the port to the
    /// caller. Returns null, with <paramref name="reason"/> explaining why, when a
    /// worker did not release the port — rejected with a clear message rather than
    /// attempted anyway and left to silently corrupt the bus. Anything already
    /// stopped stays stopped when the lease is disposed.
    ///
    /// OrdinalIgnoreCase: Windows treats <c>com3</c> and <c>COM3</c> as one port, and
    /// a channel missed because of case is a channel still driving the bus during a
    /// scan.
    /// </summary>
    public PortLease? TryAcquirePort(string portName, out string reason)
    {
        List<ChannelWorker> matching =
        [
            .. channels
                .Select(handle => handle.Worker)
                .Where(worker => string.Equals(
                    worker.PortName, portName, StringComparison.OrdinalIgnoreCase)),
        ];

        List<ChannelWorker> restart = [];

        foreach (ChannelWorker worker in matching)
        {
            bool wasRunning = !worker.IsPortReleased;
            worker.Stop();

            if (!worker.IsPortReleased)
            {
                // Put back whatever this attempt already stopped: a failed
                // acquisition must leave the engine exactly as it found it.
                foreach (ChannelWorker started in restart)
                {
                    started.Start();
                }

                reason = $"Channel on {worker.PortName} did not release the port; " +
                    "stop it and try again.";
                return null;
            }

            if (wasRunning)
            {
                restart.Add(worker);
            }
        }

        reason = string.Empty;
        return new PortLease(restart);
    }

    /// <summary>
    /// Flushes any pending coalesced batch and ages out stale tags. The UI timer
    /// calls this; tests call it directly.
    /// </summary>
    public void PumpNotifications()
    {
        DateTimeOffset now = clock.UtcNow;
        Cache.MarkStaleOlderThan(options.StaleAfter, now);

        // Must run unconditionally, above the pending-batch gate below, not
        // inside it: TrendBuffer.Trim otherwise only ever runs from Add, so a
        // tag that stops updating (and therefore never again has anything
        // pending to flush) would keep every sample past the configured trend
        // window in memory indefinitely.
        Trend.Prune(now);

        TagKey[] batch;

        lock (gate)
        {
            if (pending.Count == 0 || now - lastFlush < options.UiFlushInterval)
            {
                return;
            }

            batch = [.. pending];
            pending.Clear();
            lastFlush = now;
        }

        TagsChanged?.Invoke(this, new TagChangedEventArgs(batch));
    }

    public void Dispose()
    {
        Cache.Changed -= OnCacheChanged;
        Stop();

        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.WriteCompleted -= OnWriteCompleted;
            handle.Worker.Dispose();
        }

        historian.Dispose();
        auditLog?.Dispose();
    }

    private void OnWriteCompleted(object? sender, WriteCompletedEventArgs e) =>
        WriteCompleted?.Invoke(this, e);

    private void OnCacheChanged(object? sender, TagChangedEventArgs e)
    {
        foreach (TagKey key in e.Keys)
        {
            if (Cache.TryGet(key, out TagSample sample))
            {
                historian.Record(key, sample);
                Trend.Add(key, sample);
            }
        }

        lock (gate)
        {
            foreach (TagKey key in e.Keys)
            {
                pending.Add(key);
            }
        }
    }
}
