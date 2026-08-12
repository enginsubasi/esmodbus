using EsModbus.Core.Protocol;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum DiscoveryMode
{
    /// <summary>The finder probed this address and it answered.</summary>
    ActiveProbe,

    /// <summary>A CRC-valid frame carrying this address was seen without probing it.</summary>
    PassiveObservation,
}

public enum ProbeOutcomeKind
{
    DataReturned,
    ExceptionResponse,
}

/// <summary>
/// What the identification chain could establish. <see cref="Detail"/> is a single
/// display string because what is available differs per device: a Report Server ID
/// payload, a set of profile-configured registers, or nothing.
/// </summary>
public sealed record DeviceIdentification(string Source, string Detail);

/// <summary>
/// One discovered device. Directly usable to create a channel and a device entry,
/// so the user is never asked to retype what the finder just discovered.
/// </summary>
public sealed record FinderResult
{
    public required byte SlaveAddress { get; init; }

    /// <summary>The settings it answered on, ready to hand to a <c>ChannelConfig</c>.</summary>
    public required SerialSettings SerialSettings { get; init; }

    public required LineSetting LineSetting { get; init; }

    /// <summary>True for 8N1, so the user can see why a device may be flaky.</summary>
    public bool NonStandardFormat { get; init; }

    /// <summary>False when stage 3 could not reproduce the response.</summary>
    public bool Confirmed { get; init; }

    public DiscoveryMode DiscoveryMode { get; init; }

    public ProbeOutcomeKind ProbeOutcome { get; init; }

    /// <summary><see cref="ModbusExceptionCode.None"/> unless the device rejected the probe.</summary>
    public ModbusExceptionCode ExceptionCode { get; init; }

    public DeviceIdentification? Identification { get; init; }

    public DateTimeOffset FirstSeen { get; init; }

    /// <summary>For diagnosing a marginal bus.</summary>
    public TimeSpan ResponseTime { get; init; }
}
