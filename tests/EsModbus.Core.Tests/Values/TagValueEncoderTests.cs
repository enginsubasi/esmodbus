using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Values;

public class TagValueEncoderTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static TagDefinition Tag(
        ModbusDataType dataType,
        FunctionCode functionCode = FunctionCode.ReadHoldingRegisters,
        double scale = 1.0,
        double offset = 0.0,
        WordOrder wordOrder = WordOrder.HighWordFirst) =>
        new()
        {
            Name = "t",
            Address = 10,
            DataType = dataType,
            FunctionCode = functionCode,
            Scale = scale,
            Offset = offset,
            WordOrder = wordOrder,
            Access = TagAccess.ReadWrite,
        };

    [Fact]
    public void ACoilTagEncodesAsWriteSingleCoil()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.Bool, FunctionCode.ReadCoils), 1);

        Assert.Equal(FunctionCode.WriteSingleCoil, encoded.FunctionCode);
        Assert.Equal(10, encoded.Address);
        Assert.True(encoded.CoilValue);
    }

    [Fact]
    public void ACoilTagEncodesZeroAsOff()
    {
        Assert.False(TagValueEncoder
            .Encode(Tag(ModbusDataType.Bool, FunctionCode.ReadCoils), 0).CoilValue);
    }

    [Fact]
    public void ASingleRegisterTagEncodesAsWriteSingleRegister()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.UInt16), 1234);

        Assert.Equal(FunctionCode.WriteSingleRegister, encoded.FunctionCode);
        Assert.Equal([(ushort)1234], encoded.Registers);
    }

    [Fact]
    public void ATwoRegisterTagEncodesAsWriteMultipleRegisters()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.UInt32), 0x00010002);

        Assert.Equal(FunctionCode.WriteMultipleRegisters, encoded.FunctionCode);
        Assert.Equal([(ushort)0x0001, (ushort)0x0002], encoded.Registers);
    }

    [Fact]
    public void LowWordFirstSwapsTheRegisterOrder()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.UInt32, wordOrder: WordOrder.LowWordFirst), 0x00010002);

        Assert.Equal([(ushort)0x0002, (ushort)0x0001], encoded.Registers);
    }

    [Fact]
    public void ScaleAndOffsetAreReversed()
    {
        // Decode is raw * 0.01 - 5.0, so 7.34 must encode back to 1234.
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.Int16, scale: 0.01, offset: -5.0), 7.34);

        Assert.Equal([(ushort)1234], encoded.Registers);
    }

    [Fact]
    public void AValueThatDoesNotDivideEvenlyRoundsToNearest()
    {
        // 23.75 / 0.1 is 237.5, which rounds away from zero to 238.
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.UInt16, scale: 0.1), 23.75);

        Assert.Equal([(ushort)238], encoded.Registers);
        Assert.Equal("238", encoded.RawDisplay);
    }

    [Fact]
    public void ANegativeValueEncodesAsTwosComplement()
    {
        Assert.Equal(
            [(ushort)0xFFFF],
            TagValueEncoder.Encode(Tag(ModbusDataType.Int16), -1).Registers);
    }

    [Fact]
    public void Float32EncodesIeee754WithoutRounding()
    {
        // 50.5f is 0x424A0000.
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.Float32), 50.5);

        Assert.Equal([(ushort)0x424A, (ushort)0x0000], encoded.Registers);
    }

    [Fact]
    public void EncodeThenDecodeRoundTripsForEveryNumericType()
    {
        (ModbusDataType Type, double Value)[] cases =
        [
            (ModbusDataType.Int16, -1234),
            (ModbusDataType.UInt16, 4321),
            (ModbusDataType.Int32, -70000),
            (ModbusDataType.UInt32, 300000),
            (ModbusDataType.Float32, 12.5),
        ];

        foreach ((ModbusDataType type, double value) in cases)
        {
            TagDefinition tag = Tag(type);
            EncodedWrite encoded = TagValueEncoder.Encode(tag, value);
            TagSample decoded = TagValueDecoder.DecodeRegisters(tag, encoded.Registers, 0, At);

            Assert.Equal(value, decoded.Value, 3);
        }
    }

    [Fact]
    public void EncodeThenDecodeRoundTripsWithScaleAndOffset()
    {
        TagDefinition tag = Tag(ModbusDataType.Int16, scale: 0.1, offset: -20.0);

        EncodedWrite encoded = TagValueEncoder.Encode(tag, 15.3);
        TagSample decoded = TagValueDecoder.DecodeRegisters(tag, encoded.Registers, 0, At);

        Assert.Equal(15.3, decoded.Value, 3);
    }

    [Fact]
    public void RequiresReadModifyWriteIsTrueOnlyForBitIndexTags()
    {
        TagDefinition plain = Tag(ModbusDataType.UInt16);
        TagDefinition bit = Tag(ModbusDataType.UInt16);
        bit.BitIndex = 3;

        Assert.False(TagValueEncoder.RequiresReadModifyWrite(plain));
        Assert.True(TagValueEncoder.RequiresReadModifyWrite(bit));
    }

    [Fact]
    public void ApplyBitSetsAndClearsWithoutDisturbingOtherBits()
    {
        Assert.Equal((ushort)0b1011, TagValueEncoder.ApplyBit(0b0011, 3, set: true));
        Assert.Equal((ushort)0b0011, TagValueEncoder.ApplyBit(0b1011, 3, set: false));
        Assert.Equal((ushort)0b1011, TagValueEncoder.ApplyBit(0b1011, 3, set: true));
    }

    [Fact]
    public void EncodingAStringTagThrows()
    {
        TagDefinition tag = Tag(ModbusDataType.String);
        tag.StringLength = 8;

        Assert.Throws<ArgumentOutOfRangeException>(() => TagValueEncoder.Encode(tag, 1));
    }
}
