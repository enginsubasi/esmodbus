using EsModbus.Core.Diagnostics;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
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
}

public sealed record ChannelHandle(string Id, ChannelWorker Worker, ChannelStats Stats);

/// <summary>
/// Everything the UI talks to: one worker per channel, the shared tag cache, the
/// historian and the trend buffer, plus coalesced change notification.
/// </summary>
public sealed class EngineHost : IDisposable
{
    private readonly IHistorian historian;
    private readonly IClock clock;
    private readonly EngineHostOptions options;
    private readonly List<ChannelHandle> channels = [];
    private readonly object gate = new();
    private readonly HashSet<TagKey> pending = [];

    private DateTimeOffset lastFlush;

    public EngineHost(
        Workspace workspace,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IHistorian historian,
        IClock clock,
        EngineHostOptions options,
        Func<ChannelConfig, ISerialTransport>? transportFactory = null)
    {
        this.historian = historian;
        this.clock = clock;
        this.options = options;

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
                config, profiles, () => factory(config), Cache, stats, clock);

            channels.Add(new ChannelHandle(config.Id, worker, stats));
        }
    }

    public TagCache Cache { get; }

    public TrendBuffer Trend { get; }

    public IReadOnlyList<ChannelHandle> Channels => channels;

    public event EventHandler<TagChangedEventArgs>? TagsChanged;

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
            handle.Worker.Dispose();
        }

        historian.Dispose();
    }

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
