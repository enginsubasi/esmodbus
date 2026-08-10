using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Values;

/// <summary>What will actually go on the wire for one write.</summary>
public readonly record struct EncodedWrite(
    FunctionCode FunctionCode,
    ushort Address,
    ushort[] Registers,
    bool CoilValue,
    string RawDisplay);

/// <summary>
/// The exact inverse of <see cref="TagValueDecoder"/>. Anything encoded then
/// decoded must return the value that went in; the round-trip tests pin that.
/// </summary>
public static class TagValueEncoder
{
    /// <summary>A bit tag addresses one bit of a shared register, so it needs a read first.</summary>
    public static bool RequiresReadModifyWrite(TagDefinition tag) => tag.BitIndex is not null;

    public static ushort ApplyBit(ushort currentRegister, int bitIndex, bool set) =>
        set
            ? (ushort)(currentRegister | (1 << bitIndex))
            : (ushort)(currentRegister & ~(1 << bitIndex));

    public static EncodedWrite Encode(TagDefinition tag, double value)
    {
        if (tag.DataType == ModbusDataType.String)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tag), tag.DataType, "String tags cannot be written.");
        }

        double scaled = (value - tag.Offset) / tag.Scale;

        if (tag.FunctionCode.IsBitFunction() && tag.DataType == ModbusDataType.Bool)
        {
            bool on = scaled != 0;
            return new EncodedWrite(
                FunctionCode.WriteSingleCoil, tag.Address, [], on, on ? "1" : "0");
        }

        return TagLayout.RegisterCount(tag) == 2
            ? EncodeTwoRegisters(tag, scaled)
            : EncodeOneRegister(tag, scaled);
    }

    private static EncodedWrite EncodeOneRegister(TagDefinition tag, double scaled)
    {
        // Integer registers round rather than truncate, so 237.5 becomes 238 —
        // and RawDisplay tells the operator so before they confirm.
        long rounded = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);

        ushort register = tag.DataType == ModbusDataType.Int16
            ? unchecked((ushort)(short)rounded)
            : unchecked((ushort)rounded);

        return new EncodedWrite(
            FunctionCode.WriteSingleRegister,
            tag.Address,
            [register],
            false,
            register.ToString(CultureInfo.InvariantCulture));
    }

    private static EncodedWrite EncodeTwoRegisters(TagDefinition tag, double scaled)
    {
        uint bits;
        string display;

        if (tag.DataType == ModbusDataType.Float32)
        {
            // No rounding here: the register pair carries an IEEE-754 float, and
            // rounding would destroy the precision the format exists to keep.
            float single = (float)scaled;
            bits = BitConverter.SingleToUInt32Bits(single);
            display = single.ToString("R", CultureInfo.InvariantCulture);
        }
        else
        {
            long rounded = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
            bits = tag.DataType == ModbusDataType.Int32
                ? unchecked((uint)(int)rounded)
                : unchecked((uint)rounded);
            display = rounded.ToString(CultureInfo.InvariantCulture);
        }

        ushort high = (ushort)(bits >> 16);
        ushort low = (ushort)(bits & 0xFFFF);

        ushort[] registers = tag.WordOrder == WordOrder.HighWordFirst
            ? [high, low]
            : [low, high];

        return new EncodedWrite(
            FunctionCode.WriteMultipleRegisters, tag.Address, registers, false, display);
    }
}
