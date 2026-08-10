using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusRtuClientWriteTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient CreateClient(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void WriteSingleRegisterSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteSingleRegister(0x11, 0x0001, 0x0003);

        Assert.Equal(
            RtuFramer.BuildWriteSingleRegisterRequest(0x11, 0x0001, 0x0003),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void WriteSingleCoilSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0xFF, 0x00]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteSingleCoil(0x11, 0x00AC, on: true);

        Assert.Equal(
            RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: true),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void WriteMultipleRegistersSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x10, 0x00, 0x01, 0x00, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteMultipleRegisters(0x11, 0x0001, [0x000A, 0x0102]);

        Assert.Equal(
            RtuFramer.BuildWriteMultipleRegistersRequest(0x11, 0x0001, [0x000A, 0x0102]),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void AWriteSurfacesAnExceptionResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x86, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void AWriteThrowsTimeoutWhenNothingArrives()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }

    [Fact]
    public void AWriteThrowsTimeoutOnATruncatedEcho()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse([0x11, 0x06, 0x00, 0x01]);
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }

    [Fact]
    public void AWriteRejectsAnEchoForADifferentAddress()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x06, 0x00, 0x09, 0x00, 0x03]));
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusFramingException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }
}
