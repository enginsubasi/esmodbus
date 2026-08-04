using System.Text;
using EsModbus.Core.Profiles;

namespace EsModbus.Core.Values;

/// <summary>
/// Turns raw register words into engineering values: word order, then data type,
/// then optional bit selection, then scale and offset.
/// </summary>
public static class TagValueDecoder
{
    public static TagSample DecodeRegisters(
        TagDefinition tag,
        ushort[] registers,
        int offset,
        DateTimeOffset timestampUtc)
    {
        int needed = TagLayout.RegisterCount(tag);

        if (offset < 0 || offset + needed > registers.Length)
        {
            throw new ArgumentException(
                $"Tag '{tag.Name}' needs {needed} registers at offset {offset}, " +
                $"but only {registers.Length} were supplied.",
                nameof(registers));
        }

        if (tag.DataType == ModbusDataType.String)
        {
            return new TagSample(
                double.NaN,
                DecodeString(tag, registers, offset),
                TagQuality.Good,
                timestampUtc);
        }

        double raw = DecodeNumeric(tag, registers, offset);

        if (tag.BitIndex is int bitIndex)
        {
            // A selected bit is already the final answer; scaling it is meaningless.
            long bits = (long)raw;
            double bit = (bits & (1L << bitIndex)) != 0 ? 1 : 0;
            return new TagSample(bit, null, TagQuality.Good, timestampUtc);
        }

        return new TagSample(raw * tag.Scale + tag.Offset, null, TagQuality.Good, timestampUtc);
    }

    public static TagSample DecodeBit(
        TagDefinition tag,
        bool[] bits,
        int offset,
        DateTimeOffset timestampUtc)
    {
        if (offset < 0 || offset >= bits.Length)
        {
            throw new ArgumentException(
                $"Tag '{tag.Name}' reads bit {offset} of only {bits.Length} bits.",
                nameof(bits));
        }

        return new TagSample(bits[offset] ? 1 : 0, null, TagQuality.Good, timestampUtc);
    }

    private static double DecodeNumeric(TagDefinition tag, ushort[] registers, int offset)
    {
        switch (tag.DataType)
        {
            case ModbusDataType.Bool:
            case ModbusDataType.UInt16:
                return registers[offset];

            case ModbusDataType.Int16:
                return (short)registers[offset];

            case ModbusDataType.Int32:
                return (int)Combine(tag, registers, offset);

            case ModbusDataType.UInt32:
                return Combine(tag, registers, offset);

            case ModbusDataType.Float32:
                return BitConverter.UInt32BitsToSingle(Combine(tag, registers, offset));

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(tag), tag.DataType, "Unknown data type.");
        }
    }

    private static uint Combine(TagDefinition tag, ushort[] registers, int offset)
    {
        ushort first = registers[offset];
        ushort second = registers[offset + 1];

        return tag.WordOrder == WordOrder.HighWordFirst
            ? (uint)((first << 16) | second)
            : (uint)((second << 16) | first);
    }

    private static string DecodeString(TagDefinition tag, ushort[] registers, int offset)
    {
        int count = TagLayout.RegisterCount(tag);
        byte[] bytes = new byte[count * 2];

        for (int i = 0; i < count; i++)
        {
            bytes[i * 2] = (byte)(registers[offset + i] >> 8);
            bytes[(i * 2) + 1] = (byte)(registers[offset + i] & 0xFF);
        }

        return Encoding.ASCII
            .GetString(bytes, 0, Math.Min(tag.StringLength, bytes.Length))
            .TrimEnd('\0', ' ');
    }
}
