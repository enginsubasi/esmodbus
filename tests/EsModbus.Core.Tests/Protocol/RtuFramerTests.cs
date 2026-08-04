using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerTests
{
    [Fact]
    public void BuildReadRequestProducesSlaveFunctionAddressQuantityAndCrc()
    {
        byte[] frame = RtuFramer.BuildReadRequest(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 0x0003);

        // The canonical Modbus spec example. CRC value 0x8776, transmitted low
        // byte first, so the frame ends 0x76 0x87.
        Assert.Equal(new byte[] { 0x11, 0x03, 0x00, 0x6B, 0x00, 0x03, 0x76, 0x87 }, frame);
    }

    [Fact]
    public void ParseReadResponseReturnsPayloadBytes()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x06, 0xAE, 0x41, 0x56, 0x52, 0x43, 0x40 });

        byte[] payload = RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters);

        Assert.Equal(new byte[] { 0xAE, 0x41, 0x56, 0x52, 0x43, 0x40 }, payload);
    }

    [Fact]
    public void ParseReadResponseThrowsOnBadCrc()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A });
        frame[^1] ^= 0xFF;

        Assert.Throws<ModbusCrcException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Fact]
    public void ParseReadResponseThrowsOnExceptionResponseAndCarriesTheCode()
    {
        // Function code 0x03 with the high bit set, exception 0x02 illegal data address.
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x83, 0x02 });

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ParseReadResponseThrowsWhenSlaveIdDoesNotMatch()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x12, 0x03, 0x02, 0x00, 0x2A });

        Assert.Throws<ModbusFramingException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Fact]
    public void ParseReadResponseThrowsWhenByteCountDisagreesWithFrameLength()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x06, 0x00, 0x2A });

        Assert.Throws<ModbusFramingException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Theory]
    [InlineData(FunctionCode.ReadCoils, true)]
    [InlineData(FunctionCode.ReadDiscreteInputs, true)]
    [InlineData(FunctionCode.ReadHoldingRegisters, false)]
    [InlineData(FunctionCode.ReadInputRegisters, false)]
    public void IsBitFunctionClassifiesReadFunctions(FunctionCode functionCode, bool expected)
    {
        Assert.Equal(expected, functionCode.IsBitFunction());
    }
}
