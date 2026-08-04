using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusRtuClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient CreateClient(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void ReadRegistersSendsTheCorrectRequest()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x03, 0x02, 0x00, 0x2A]));
        ModbusRtuClient client = CreateClient(transport);

        client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 1);

        Assert.Single(transport.Written);
        Assert.Equal(
            RtuFramer.BuildReadRequest(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 1),
            transport.Written[0]);
    }

    [Fact]
    public void ReadRegistersDecodesBigEndianWords()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x03, 0x04, 0x00, 0x2A, 0x01, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        ushort[] registers = client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 2);

        Assert.Equal([(ushort)0x002A, (ushort)0x0102], registers);
    }

    [Fact]
    public void ReadBitsUnpacksLeastSignificantBitFirst()
    {
        // One byte 0b0000_1101 for five coils: on, off, on, on, off.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x01, 0x01, 0x0D]));
        ModbusRtuClient client = CreateClient(transport);

        bool[] bits = client.ReadBits(0x11, FunctionCode.ReadCoils, 0, 5);

        Assert.Equal([true, false, true, true, false], bits);
    }

    [Fact]
    public void ReadRegistersThrowsTimeoutWhenNothingArrives()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 1));
    }

    [Fact]
    public void ReadRegistersThrowsTimeoutOnATruncatedResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse([0x11, 0x03, 0x04, 0x00]);
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 2));
    }

    [Fact]
    public void ReadRegistersSurfacesAnExceptionResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x83, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 1));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ReadRegistersRejectsABitFunction()
    {
        var transport = new FakeSerialTransport();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadCoils, 0, 1));
    }
}
