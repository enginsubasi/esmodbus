using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Workspaces;

/// <summary>One physical slave on a bus, bound to the profile that describes it.</summary>
public sealed class DeviceInstance
{
    public required string Id { get; set; }

    public required string DisplayName { get; set; }

    public required string ProfileId { get; set; }

    public required byte SlaveId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Per-poll-group interval overrides. The same device type is polled at
    /// different rates at different sites.
    /// </summary>
    public Dictionary<string, int> PollIntervalOverridesMs { get; set; } = [];

    public int IntervalMsFor(PollGroupDefinition group) =>
        PollIntervalOverridesMs.TryGetValue(group.Name, out int interval)
            ? interval
            : group.IntervalMs;
}

/// <summary>One COM port and everything on it.</summary>
public sealed class ChannelConfig
{
    public required string Id { get; set; }

    public required SerialSettings Serial { get; set; }

    public int ResponseTimeoutMs { get; set; } = 1000;

    public int RetryCount { get; set; } = 3;

    /// <summary>Null means derive 3.5 character times from the serial settings.</summary>
    public int? InterFrameDelayMsOverride { get; set; }

    public bool Enabled { get; set; } = true;

    public List<DeviceInstance> Devices { get; set; } = [];

    public TimeSpan InterFrameDelay() =>
        InterFrameDelayMsOverride is int milliseconds
            ? TimeSpan.FromMilliseconds(milliseconds)
            : Serial.InterFrameDelay();
}

/// <summary>What is wired up at this site.</summary>
public sealed class Workspace
{
    public int SchemaVersion { get; set; } = 1;

    public required string Name { get; set; }

    public List<ChannelConfig> Channels { get; set; } = [];
}
