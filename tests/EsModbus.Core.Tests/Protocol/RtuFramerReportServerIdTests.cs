using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerReportServerIdTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient CreateClient(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void BuildReportServerIdRequestMatchesTheSpecificationsFourByteFrame()
    {
        // The design document's worked example: address 1, FC 0x11, CRC C0 2C.
        Assert.Equal(
            [(byte)0x01, 0x11, 0xC0, 0x2C],
            RtuFramer.BuildReportServerIdRequest(0x01));
    }

    [Fact]
    public void ReportServerIdReturnsThePayload()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x11, 0x03, 0x45, 0x53, 0x4D]));
        ModbusRtuClient client = CreateClient(transport);

        byte[] payload = client.ReportServerId(0x01);

        Assert.Equal([(byte)0x45, 0x53, 0x4D], payload);
        Assert.Equal(RtuFramer.BuildReportServerIdRequest(0x01), transport.Written[0]);
    }

    [Fact]
    public void ReportServerIdSurfacesAnExceptionResponse()
    {
        // 0x11 is optional and frequently absent; the identification chain must be
        // able to move on rather than treat this as a fault.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x91, 0x01]));
        ModbusRtuClient client = CreateClient(transport);

        ModbusExceptionResponseException exception =
            Assert.Throws<ModbusExceptionResponseException>(() => client.ReportServerId(0x01));

        Assert.Equal(ModbusExceptionCode.IllegalFunction, exception.Code);
    }

    [Fact]
    public void ReportServerIdRejectsAResponseFromAnotherSlave()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x02, 0x11, 0x01, 0x45]));
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusFramingException>(() => client.ReportServerId(0x01));
    }
}
