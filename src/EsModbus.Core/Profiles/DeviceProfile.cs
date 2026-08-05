using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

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

    public List<PollGroupDefinition> PollGroups { get; set; } = [];

    public List<TagDefinition> Tags { get; set; } = [];
}
