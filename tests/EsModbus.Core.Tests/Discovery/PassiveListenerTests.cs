using EsModbus.Core.Discovery;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class PassiveListenerTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(2);

    private static SteppingClock Clock() => new(Start, TimeSpan.FromMilliseconds(10));

    private static FakeSerialTransport Opened()
    {
        var transport = new FakeSerialTransport();
        transport.Open();
        return transport;
    }

    [Fact]
    public void ExtractFramesFindsOneWellFormedFrame()
    {
        byte[] frame = ModbusCrc.Append([0x0C, 0x03, 0x02, 0x00, 0x2A]);

        IReadOnlyList<ObservedFrame> frames = PassiveListener.ExtractFrames(frame, Start);

        Assert.Single(frames);
        Assert.Equal(12, frames[0].Address);
        Assert.Equal(0x03, frames[0].FunctionCode);
    }

    [Fact]
    public void ExtractFramesFindsARequestFollowedByItsResponseInOneChunk()
    {
        // A running master's traffic: the request and the reply can land in the same
        // chunk when the turnaround is faster than the silence threshold.
        byte[] request = RtuFramer.BuildReadRequest(7, FunctionCode.ReadHoldingRegisters, 0, 1);
        byte[] response = ModbusCrc.Append([0x07, 0x03, 0x02, 0x01, 0x00]);

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.ExtractFrames([.. request, .. response], Start);

        Assert.Equal(2, frames.Count);
        Assert.All(frames, frame => Assert.Equal(7, frame.Address));
    }

    [Fact]
    public void ExtractFramesReturnsNothingForGarbage()
    {
        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.ExtractFrames([0xFF, 0x00, 0xAB, 0x13, 0x77], Start);

        Assert.Empty(frames);
    }

    [Fact]
    public void ListenRecordsTrafficItObservesWithoutTransmitting()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x0C, 0x03, 0x02, 0x00, 0x2A]));

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Single(frames);
        Assert.Equal(12, frames[0].Address);

        // Nothing is put on the bus. This is the whole point of stage 1.
        Assert.Empty(transport.Written);
    }

    [Fact]
    public void ListenSplitsTwoFramesSeparatedBySilence()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x01]));
        transport.EnqueueTimeout();
        transport.EnqueueResponse(ModbusCrc.Append([0x02, 0x03, 0x02, 0x00, 0x02]));

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Equal([(byte)1, (byte)2], frames.Select(frame => frame.Address));
    }

    [Fact]
    public void ListenReturnsNothingOnAnIdleBus()
    {
        FakeSerialTransport transport = Opened();

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Empty(frames);
    }

    [Fact]
    public void ListenStopsWhenCancelled()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x01]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        IReadOnlyList<ObservedFrame> frames = PassiveListener.Listen(
            transport, Window, Silence, Clock(), cancellation.Token);

        Assert.Empty(frames);
    }
}
