using EsModbus.Core.Protocol;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>
/// What a tag means to the application itself, beyond being a value to show.
/// Product knowledge stays data: the profile says which tag plays the role, and
/// the application reacts the same way for every product.
/// </summary>
public enum TagRole
{
    /// <summary>An ordinary tag. What every profile written before roles existed means.</summary>
    None,

    /// <summary>
    /// The register holding the device's own slave address. A write to it moves the
    /// device: the read-back is skipped, because the device has left the address it
    /// would be sent to, and the workspace follows it to the new address.
    /// </summary>
    SlaveAddress,

    /// <summary>
    /// A command register that returns the device to its factory settings, which
    /// moves it to the profile's <see cref="DiscoveryHints.FactoryDefaultAddress"/>.
    /// Refused when another device on the channel already holds that address; the
    /// read-back is skipped and the workspace follows the device, as for
    /// <see cref="SlaveAddress"/>.
    /// </summary>
    FactoryReset,
}

/// <summary>A named set of tags polled together at one interval.</summary>
public sealed class PollGroupDefinition
{
    public required string Name { get; set; }

    public int IntervalMs { get; set; } = 1000;
}

public sealed class TagDefinition
{
    public required string Name { get; set; }

    public string Description { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public FunctionCode FunctionCode { get; set; } = FunctionCode.ReadHoldingRegisters;

    /// <summary>Zero-based PDU offset. 40001 is 0, 40010 is 9.</summary>
    public ushort Address { get; set; }

    public ModbusDataType DataType { get; set; } = ModbusDataType.UInt16;

    public WordOrder WordOrder { get; set; } = WordOrder.HighWordFirst;

    /// <summary>Selects one bit from a packed status word. Null means the whole value.</summary>
    public int? BitIndex { get; set; }

    /// <summary>Character count for <see cref="ModbusDataType.String"/> tags.</summary>
    public int StringLength { get; set; }

    public double Scale { get; set; } = 1.0;

    public double Offset { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public TagAccess Access { get; set; } = TagAccess.ReadOnly;

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public double? Min { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public double? Max { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public Dictionary<int, string>? EnumMap { get; set; }

    public string PollGroup { get; set; } = "default";

    /// <summary>Optional; omitted from a profile file means <see cref="TagRole.None"/>.</summary>
    public TagRole Role { get; set; } = TagRole.None;
}

/// <summary>One register block the Device Finder reads to identify a device.</summary>
public sealed class IdentificationRegister
{
    public required string Label { get; set; }

    public FunctionCode FunctionCode { get; set; } = FunctionCode.ReadInputRegisters;

    /// <summary>Zero-based PDU offset, like every other address in this application.</summary>
    public ushort Address { get; set; }

    public int RegisterCount { get; set; } = 1;
}

/// <summary>
/// What a product profile can tell the Device Finder. Product knowledge is data,
/// not code: a second model needs another profile file, not another class. Every
/// field is optional, and an empty one narrows nothing — a profile that says
/// nothing about discovery leaves the generic sweep exactly as it was.
/// </summary>
public sealed class DiscoveryHints
{
    /// <summary>Empty means the product does not restrict the baud rate axis.</summary>
    public List<int> BaudRates { get; set; } = [];

    /// <summary>Empty means the product does not restrict the character format axis.</summary>
    public List<CharacterFormat> Formats { get; set; } = [];

    /// <summary>Probed before anything else when set.</summary>
    public byte? FactoryDefaultAddress { get; set; }

    public List<IdentificationRegister> IdentificationRegisters { get; set; } = [];
}

public sealed class DeviceProfile
{
    public int SchemaVersion { get; set; } = 1;

    public required string Id { get; set; }

    public required string Name { get; set; }

    public string Vendor { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// The protocol allows 125 registers per read, but many devices answer with an
    /// exception well below that, so it is per profile.
    /// </summary>
    public int MaxRegistersPerRequest { get; set; } = 125;

    /// <summary>
    /// Optional. Null on every profile written before the Device Finder existed,
    /// which is why it is nullable rather than defaulted: a missing block and a
    /// present-but-empty block would otherwise be indistinguishable, and only the
    /// second is a deliberate statement that the product restricts nothing.
    /// </summary>
    public DiscoveryHints? Discovery { get; set; }

    public List<PollGroupDefinition> PollGroups { get; set; } = [];

    public List<TagDefinition> Tags { get; set; } = [];
}
