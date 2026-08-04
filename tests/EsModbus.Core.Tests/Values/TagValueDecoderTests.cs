using EsModbus.Core.Profiles;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Values;

public class TagValueDecoderTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    [Fact]
    public void UInt16DecodesDirectly()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt16 };

        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0xFFFF], 0, At);

        Assert.Equal(65535, sample.Value);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void Int16DecodesAsSigned()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.Int16 };

        Assert.Equal(-1, TagValueDecoder.DecodeRegisters(tag, [0xFFFF], 0, At).Value);
    }

    [Fact]
    public void UInt32HighWordFirstCombinesInRegisterOrder()
    {
        var tag = new TagDefinition
        {
            Name = "t",
            DataType = ModbusDataType.UInt32,
            WordOrder = WordOrder.HighWordFirst,
        };

        Assert.Equal(0x00010002u, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002], 0, At).Value);
    }

    [Fact]
    public void UInt32LowWordFirstSwapsTheWords()
    {
        var tag = new TagDefinition
        {
            Name = "t",
            DataType = ModbusDataType.UInt32,
            WordOrder = WordOrder.LowWordFirst,
        };

        Assert.Equal(0x00020001u, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002], 0, At).Value);
    }

    [Fact]
    public void Float32DecodesIeee754()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.Float32 };

        // 0x42480000 is 50.0f
        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0x4248, 0x0000], 0, At);

        Assert.Equal(50.0, sample.Value, 5);
    }

    [Fact]
    public void ScaleAndOffsetAreApplied()
    {
        var tag = new TagDefinition
        {
            Name = "temperature",
            DataType = ModbusDataType.Int16,
            Scale = 0.01,
            Offset = -5.0,
        };

        // 1234 * 0.01 - 5.0
        Assert.Equal(7.34, TagValueDecoder.DecodeRegisters(tag, [1234], 0, At).Value, 5);
    }

    [Fact]
    public void BitIndexSelectsOneBitOfAStatusWordAndIgnoresScaling()
    {
        var tag = new TagDefinition
        {
            Name = "fault",
            DataType = ModbusDataType.UInt16,
            BitIndex = 3,
            Scale = 100.0,
        };

        Assert.Equal(1, TagValueDecoder.DecodeRegisters(tag, [0b0000_1000], 0, At).Value);
        Assert.Equal(0, TagValueDecoder.DecodeRegisters(tag, [0b0000_0100], 0, At).Value);
    }

    [Fact]
    public void StringDecodesHighByteFirstAndTrimsPadding()
    {
        var tag = new TagDefinition
        {
            Name = "model",
            DataType = ModbusDataType.String,
            StringLength = 4,
        };

        // "AB" then "C\0"
        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0x4142, 0x4300], 0, At);

        Assert.Equal("ABC", sample.Text);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void OffsetSelectsTheRightWindowOfALargerRead()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt16 };

        Assert.Equal(0x0003, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002, 0x0003], 2, At).Value);
    }

    [Fact]
    public void DecodeBitReadsFromTheBitArray()
    {
        var tag = new TagDefinition { Name = "run", DataType = ModbusDataType.Bool };

        Assert.Equal(1, TagValueDecoder.DecodeBit(tag, [false, true], 1, At).Value);
        Assert.Equal(0, TagValueDecoder.DecodeBit(tag, [false, true], 0, At).Value);
    }

    [Fact]
    public void DecodeRegistersThrowsWhenTheWindowIsTooShort()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt32 };

        Assert.Throws<ArgumentException>(
            () => TagValueDecoder.DecodeRegisters(tag, [0x0001], 0, At));
    }
}
