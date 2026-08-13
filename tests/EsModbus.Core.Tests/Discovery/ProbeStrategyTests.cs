using EsModbus.Core.Discovery;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class ProbeStrategyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static FakeSerialTransport Opened()
    {
        var transport = new FakeSerialTransport();
        transport.Open();
        return transport;
    }

    private static FakeClock Clock() => new(new DateTimeOffset(2026, 8, 13, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ProbeIsAReadOfOneHoldingRegisterAtAddressZero()
    {
        Assert.Equal(
            RtuFramer.BuildReadRequest(12, FunctionCode.ReadHoldingRegisters, 0, 1),
            ProbeStrategy.BuildProbe(12));
    }

    [Fact]
    public void ProbeSendsThatFrameAndNothingElse()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Single(transport.Written);
        Assert.Equal(ProbeStrategy.BuildProbe(1), transport.Written[0]);
    }

    [Fact]
    public void DataReturnedIsAHit()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Answered, result.Kind);
        Assert.True(result.IsHit);
        Assert.Equal(1, result.RespondingAddress);
    }

    [Fact]
    public void AnExceptionResponseIsAHit()
    {
        // The one place in the application where an exception response is success:
        // the slave proved its presence, its address and its line settings.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x0C, 0x83, 0x02]));

        ProbeResult result = ProbeStrategy.Probe(transport, 12, Timeout, Clock());

        Assert.Equal(ProbeResultKind.ExceptionResponse, result.Kind);
        Assert.True(result.IsHit);
        Assert.Equal(12, result.RespondingAddress);
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, result.ExceptionCode);
    }

    [Fact]
    public void AFrameFromAnotherAddressIsNotAHitButIsRecorded()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x05, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.ForeignAddress, result.Kind);
        Assert.False(result.IsHit);
        Assert.Equal(5, result.RespondingAddress);
    }

    [Fact]
    public void SilenceIsSilentNotGarbage()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueTimeout();

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Silent, result.Kind);
        Assert.False(result.IsHit);
    }

    [Fact]
    public void AWellShapedFrameWithABadCrcIsNotAHit()
    {
        // Exactly what a wrong baud rate produces often enough to matter.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0x01, 0x03, 0x02, 0x00, 0x2A, 0x00, 0x00]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
        Assert.False(result.IsHit);
    }

    [Fact]
    public void ATruncatedResponseIsGarbage()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0x01, 0x03, 0x02, 0x00]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
    }

    [Fact]
    public void TwoStrayBytesAreGarbageNotSilence()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0xFF, 0xFF]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
    }

    [Fact]
    public void ProbeDiscardsBuffersBeforeSending()
    {
        // A partial character left over from a wrong-baud attempt corrupts the next
        // frame and produces a false negative on a setting that would have worked.
        // Leaving a byte unread mid-buffer is how FakeSerialTransport models that:
        // reading one of two bytes strands the second exactly where a driver would.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0xAA, 0xBB]);
        transport.Read(new byte[1], 0, 1, Timeout);
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Answered, result.Kind);
    }

    [Fact]
    public void OneProbeCostsOneTimeoutEvenWhenEveryReadConsumesOne()
    {
        // A line trickling bytes at just under the timeout interval. Giving every
        // read the full timeout makes one probe cost (number of reads × timeout),
        // which turns a 251-byte body into seconds and a scan into an apparent hang
        // — the one failure a technician cannot diagnose from the outside.
        FakeClock clock = Clock();
        FakeSerialTransport transport = Opened();
        transport.Trickle(clock, TimeSpan.FromMilliseconds(45));
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, clock);

        Assert.True(
            result.Elapsed <= Timeout,
            $"One probe took {result.Elapsed.TotalMilliseconds} ms "
                + $"against a {Timeout.TotalMilliseconds} ms timeout.");
    }

    [Fact]
    public void TimeoutIsFlooredAtTheConfiguredMinimum()
    {
        // At 115200 baud a seven-byte response takes well under a millisecond.
        Assert.Equal(
            TimeSpan.FromMilliseconds(50),
            ProbeStrategy.TimeoutFor(115200, minMs: 50, marginMs: 25));
    }

    [Fact]
    public void TimeoutGrowsWithTheCharacterTimeAtLowBaudRates()
    {
        // Seven bytes of eleven bits each at 1200 baud is about 64 ms, plus margin.
        TimeSpan timeout = ProbeStrategy.TimeoutFor(1200, minMs: 50, marginMs: 25);

        // Three decimal places: a TimeSpan tick is 100 ns, so the stored value is
        // truncated well before the arithmetic result's digits run out.
        Assert.Equal((7 * 11 * 1000.0 / 1200) + 25, timeout.TotalMilliseconds, precision: 3);
    }

    [Fact]
    public void ANonPositiveBaudRateIsRejectedRatherThanDividedBy() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ProbeStrategy.TimeoutFor(0, minMs: 50, marginMs: 25));
}
