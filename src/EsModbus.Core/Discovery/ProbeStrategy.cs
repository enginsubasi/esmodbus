using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum ProbeResultKind
{
    /// <summary>Nothing arrived. Wrong address or wrong line settings, indistinguishably.</summary>
    Silent,

    /// <summary>Bytes arrived that are not a valid frame. Almost always the wrong baud rate.</summary>
    Garbage,

    /// <summary>A valid frame from the probed address carrying data.</summary>
    Answered,

    /// <summary>A valid frame from the probed address rejecting the request. Still a detection.</summary>
    ExceptionResponse,

    /// <summary>A valid frame from an address that was not probed. Free information.</summary>
    ForeignAddress,
}

public readonly record struct ProbeResult(
    ProbeResultKind Kind,
    byte RespondingAddress,
    ModbusExceptionCode ExceptionCode,
    byte[] Frame,
    TimeSpan Elapsed)
{
    /// <summary>
    /// An exception response counts. §2.4.2 requires a slave to answer even when it
    /// rejects the request, so a device that says "illegal data address" has proved
    /// its presence, its address and its line settings exactly as firmly as one
    /// that returns data. This inverts the engine's normal policy, where an
    /// exception response is a failure that is never retried; the finder is the one
    /// component that wants it.
    /// </summary>
    public bool IsHit => Kind is ProbeResultKind.Answered or ProbeResultKind.ExceptionResponse;
}

/// <summary>
/// Builds one probe frame, reads one response and decides what it means.
/// Deliberately not <see cref="ModbusRtuClient"/>: that class throws a typed
/// exception per fault, which collapses "a valid frame from another address" — the
/// finder's free passive discovery — into the same <see cref="ModbusFramingException"/>
/// as genuine junk.
/// </summary>
public static class ProbeStrategy
{
    /// <summary>
    /// Shortest possible read. Whether register 0 exists on the target is
    /// irrelevant: if it does not, the device answers exception 0x02, which is a hit.
    /// </summary>
    public const ushort ProbeStartAddress = 0;

    public const ushort ProbeQuantity = 1;

    private const int HeaderLength = 3;
    private const int CrcLength = 2;
    private const int ExceptionFrameLength = 5;

    /// <summary>An RTU frame is 256 bytes at most; anything claiming more is junk.</summary>
    private const int MaxFrameLength = 256;

    /// <summary>Longest response to the probe: address, function, byte count, two data bytes, CRC.</summary>
    private const int LongestProbeResponse = 7;

    /// <summary>The RTU character is 11 bits (§2.5.1); 8N1's 10 bits only makes this conservative.</summary>
    private const int BitsPerCharacter = 11;

    /// <summary>
    /// FC 0x03, start address 0, quantity 1. Chosen for robustness rather than
    /// elegance: 0x03 is the most widely implemented function in Modbus, so a silent
    /// port is far more likely to mean nothing is there than something is there but
    /// does not handle this code. Devices that violate the specification by ignoring
    /// unsupported function codes are common, and that is the failure mode this
    /// choice defends against.
    /// </summary>
    public static byte[] BuildProbe(byte slaveId) =>
        RtuFramer.BuildReadRequest(
            slaveId, FunctionCode.ReadHoldingRegisters, ProbeStartAddress, ProbeQuantity);

    /// <summary>
    /// Response timeout for one probe, which is the dominant cost of the whole scan.
    /// The specification's one-second guidance targets production polling; a scanner
    /// can be far more aggressive because stage 3 re-verifies every candidate with a
    /// longer timeout.
    /// </summary>
    public static TimeSpan TimeoutFor(int baudRate, int minMs, int marginMs)
    {
        if (baudRate <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(baudRate), baudRate, "Baud rate must be positive.");
        }

        double receiveMs = LongestProbeResponse * BitsPerCharacter * 1000.0 / baudRate;
        return TimeSpan.FromMilliseconds(Math.Max(minMs, receiveMs + marginMs));
    }

    public static ProbeResult Probe(
        ISerialTransport transport, byte slaveId, TimeSpan timeout, IClock clock)
    {
        DateTimeOffset started = clock.UtcNow;

        // One deadline for the whole probe, not one timeout per read. The
        // ISerialTransport contract lets every call consume its full timeout, so
        // giving each read the whole of it costs (number of reads × timeout) on a
        // line trickling bytes just under that interval — seconds for one probe,
        // and a scan that appears to hang.
        DateTimeOffset deadline = started + timeout;

        // A partial character left over from a wrong-baud attempt would otherwise
        // corrupt this frame and produce a false negative on a setting that would
        // have worked.
        transport.DiscardBuffers();
        transport.Write(BuildProbe(slaveId));

        byte[] buffer = new byte[MaxFrameLength];
        int header = ReadUpTo(transport, buffer, 0, HeaderLength, deadline, clock);

        if (header == 0)
        {
            return new ProbeResult(
                ProbeResultKind.Silent, 0, ModbusExceptionCode.None, [], clock.UtcNow - started);
        }

        if (header < HeaderLength)
        {
            return Junk(buffer, header, clock.UtcNow - started);
        }

        // The header decides how much more to read, exactly as ModbusRtuClient does:
        // an exception response is five bytes, a data response is byte-count driven.
        int total = RtuFramer.IsExceptionFunctionCode(buffer[1])
            ? ExceptionFrameLength
            : buffer[2] + HeaderLength + CrcLength;

        if (total > MaxFrameLength)
        {
            return Junk(buffer, header, clock.UtcNow - started);
        }

        int rest = ReadUpTo(transport, buffer, HeaderLength, total - HeaderLength, deadline, clock);

        if (rest < total - HeaderLength)
        {
            return Junk(buffer, HeaderLength + rest, clock.UtcNow - started);
        }

        return Classify(slaveId, buffer.AsSpan(0, total), clock.UtcNow - started);
    }

    /// <summary>
    /// §6.3: a response counts as a hit only when the CRC validates AND the frame
    /// carries the address that was probed. Bytes arriving is not a hit — at the
    /// wrong baud rate the receiver produces garbage, and garbage passing a CRC-16
    /// check is not a practical concern.
    /// </summary>
    public static ProbeResult Classify(byte slaveId, ReadOnlySpan<byte> frame, TimeSpan elapsed)
    {
        if (!ModbusCrc.IsValid(frame))
        {
            return new ProbeResult(
                ProbeResultKind.Garbage, 0, ModbusExceptionCode.None, frame.ToArray(), elapsed);
        }

        byte responding = frame[0];

        if (responding != slaveId)
        {
            // Another master is talking, or another device is answering. Recorded
            // without being probed, which folds passive discovery into the sweep.
            return new ProbeResult(
                ProbeResultKind.ForeignAddress,
                responding,
                ModbusExceptionCode.None,
                frame.ToArray(),
                elapsed);
        }

        if (RtuFramer.IsExceptionFunctionCode(frame[1]))
        {
            return new ProbeResult(
                ProbeResultKind.ExceptionResponse,
                responding,
                (ModbusExceptionCode)frame[2],
                frame.ToArray(),
                elapsed);
        }

        // The function code is deliberately not checked against 0x03. A valid CRC
        // and the probed address are the whole hit criterion; a device answering
        // with a different function code has still proved everything the finder is
        // looking for.
        return new ProbeResult(
            ProbeResultKind.Answered, responding, ModbusExceptionCode.None, frame.ToArray(), elapsed);
    }

    private static ProbeResult Junk(byte[] buffer, int length, TimeSpan elapsed) =>
        new(ProbeResultKind.Garbage, 0, ModbusExceptionCode.None, buffer[..length], elapsed);

    /// <summary>
    /// Reads until the count is met, the line goes quiet, or the probe's deadline
    /// passes — whichever comes first. Each read gets what is left of the deadline,
    /// never the whole timeout again, so the probe as a whole costs one timeout.
    /// A partial read is not an error here: the caller treats a short frame as junk.
    /// </summary>
    private static int ReadUpTo(
        ISerialTransport transport,
        byte[] buffer,
        int offset,
        int count,
        DateTimeOffset deadline,
        IClock clock)
    {
        int total = 0;

        while (total < count)
        {
            TimeSpan remaining = deadline - clock.UtcNow;

            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            int read = transport.Read(buffer, offset + total, count - total, remaining);

            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
