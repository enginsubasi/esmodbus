namespace EsModbus.Core.Values;

public enum ModbusDataType
{
    Bool,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float32,
    String,
}

/// <summary>Register order within a 32-bit value. Vendors disagree, so it is per tag.</summary>
public enum WordOrder
{
    HighWordFirst,
    LowWordFirst,
}

public enum TagQuality
{
    Good,
    Bad,
    Stale,
    Uncertain,
}

public enum TagAccess
{
    ReadOnly,
    ReadWrite,
    WriteOnly,
}

/// <summary>
/// One decoded reading. Numeric values, including booleans as 0 or 1, live in
/// <see cref="Value"/>; <see cref="Text"/> is populated only for string tags.
/// </summary>
public readonly record struct TagSample(
    double Value,
    string? Text,
    TagQuality Quality,
    DateTimeOffset TimestampUtc)
{
    public static TagSample Bad(DateTimeOffset timestampUtc) =>
        new(double.NaN, null, TagQuality.Bad, timestampUtc);
}
