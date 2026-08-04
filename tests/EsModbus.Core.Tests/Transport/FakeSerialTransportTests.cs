using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

public class FakeSerialTransportTests
{
    [Fact]
    public void ReadReturnsTheEnqueuedResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(new byte[] { 0x01, 0x02, 0x03 });
        transport.Open();

        byte[] buffer = new byte[8];
        int read = transport.Read(buffer, 0, 3, TimeSpan.FromMilliseconds(10));

        Assert.Equal(3, read);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, buffer[..3]);
    }

    [Fact]
    public void ReadDrainsOneResponseAcrossSeveralCalls()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A });
        transport.Open();

        byte[] buffer = new byte[8];
        Assert.Equal(2, transport.Read(buffer, 0, 2, TimeSpan.FromMilliseconds(10)));
        Assert.Equal(3, transport.Read(buffer, 2, 3, TimeSpan.FromMilliseconds(10)));
        Assert.Equal(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A }, buffer[..5]);
    }

    [Fact]
    public void ReadReturnsZeroWhenATimeoutIsEnqueued()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        transport.Open();

        Assert.Equal(0, transport.Read(new byte[8], 0, 5, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void ReadThrowsIoExceptionWhenPortLossIsEnqueued()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueuePortLoss();
        transport.Open();

        Assert.Throws<IOException>(
            () => transport.Read(new byte[8], 0, 5, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void WriteRecordsEveryFrameInOrder()
    {
        var transport = new FakeSerialTransport();
        transport.Open();

        transport.Write(new byte[] { 0xAA });
        transport.Write(new byte[] { 0xBB, 0xCC });

        Assert.Equal(2, transport.Written.Count);
        Assert.Equal(new byte[] { 0xAA }, transport.Written[0]);
        Assert.Equal(new byte[] { 0xBB, 0xCC }, transport.Written[1]);
    }

    [Fact]
    public void OpenAndCloseTrackState()
    {
        var transport = new FakeSerialTransport();
        Assert.False(transport.IsOpen);

        transport.Open();
        Assert.True(transport.IsOpen);
        Assert.Equal(1, transport.OpenCount);

        transport.Close();
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public void ReadThrowsIoExceptionWhenCalledWithoutOpen()
    {
        var transport = new FakeSerialTransport();

        Assert.Throws<IOException>(
            () => transport.Read(new byte[8], 0, 5, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void WriteThrowsIoExceptionWhenCalledWithoutOpen()
    {
        var transport = new FakeSerialTransport();

        Assert.Throws<IOException>(
            () => transport.Write(new byte[] { 0xAA }));
    }
}
