using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>How many registers a tag occupies, and where it ends.</summary>
public static class TagLayout
{
    public static int RegisterCount(TagDefinition tag) => tag.DataType switch
    {
        ModbusDataType.Bool => 1,
        ModbusDataType.Int16 => 1,
        ModbusDataType.UInt16 => 1,
        ModbusDataType.Int32 => 2,
        ModbusDataType.UInt32 => 2,
        ModbusDataType.Float32 => 2,
        ModbusDataType.String => (tag.StringLength + 1) / 2,
        _ => throw new ArgumentOutOfRangeException(nameof(tag), tag.DataType, "Unknown data type."),
    };

    public static ushort EndAddressExclusive(TagDefinition tag) =>
        (ushort)(tag.Address + RegisterCount(tag));
}
