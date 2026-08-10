using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerWriteTests
{
    [Fact]
    public void WriteSingleCoilOnUsesFf00()
    {
        byte[] frame = RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: true);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0xFF, 0x00]),
            frame);
    }

    [Fact]
    public void WriteSingleCoilOffUsesZeros()
    {
        byte[] frame = RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: false);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0x00, 0x00]),
            frame);
    }

    [Fact]
    public void WriteSingleRegisterCarriesTheValueBigEndian()
    {
        byte[] frame = RtuFramer.BuildWriteSingleRegisterRequest(0x11, 0x0001, 0x0003);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]),
            frame);
    }

    [Fact]
    public void WriteMultipleRegistersCarriesQuantityAndByteCount()
    {
        byte[] frame = RtuFramer.BuildWriteMultipleRegistersRequest(
            0x11, 0x0001, [0x000A, 0x0102]);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x10, 0x00, 0x01, 0x00, 0x02, 0x04, 0x00, 0x0A, 0x01, 0x02]),
            frame);
    }

    [Fact]
    public void WriteMultipleRegistersRejectsAnEmptyArray()
    {
        Assert.Throws<ArgumentException>(
            () => RtuFramer.BuildWriteMultipleRegistersRequest(0x11, 0, []));
    }

    [Fact]
    public void ParseWriteResponseAcceptsAValidEcho()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]);

        RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001);
    }

    [Fact]
    public void ParseWriteResponseThrowsOnBadCrc()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]);
        frame[^1] ^= 0xFF;

        Assert.Throws<ModbusCrcException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseSurfacesAnExceptionResponse()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x86, 0x02]);

        var error = Assert.Throws<ModbusExceptionResponseException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheEchoedAddressDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x09, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheSlaveIdDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x12, 0x06, 0x00, 0x01, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheFunctionCodeDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x05, 0x00, 0x01, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }
}
