using System.Runtime.InteropServices;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>One CRC-valid frame seen on the bus without transmitting anything.</summary>
public sealed record ObservedFrame(
    byte Address, byte FunctionCode, byte[] Frame, DateTimeOffset SeenUtc);

/// <summary>
/// Stage 1. If a master is already polling the bus, its traffic reveals the baud
/// rate, the format and every address in use, with nothing sent and nothing at
/// risk. Needs raw framing rather than <see cref="ModbusRtuClient"/>, because
/// nothing here knows what request a given frame is a reply to.
/// </summary>
public static class PassiveListener
{
    /// <summary>An RTU frame is 256 bytes at most.</summary>
    private const int MaxFrameLength = 256;

    /// <summary>Slave id, function code and CRC: the shortest thing that can validate.</summary>
    private const int MinFrameLength = 4;

    /// <summary>Two frames back to back cannot exceed this; beyond it the chunk is junk.</summary>
    private const int MaxChunkLength = 4096;

    public static IReadOnlyList<ObservedFrame> Listen(
        ISerialTransport transport,
        TimeSpan window,
        TimeSpan interFrameSilence,
        IClock clock,
        CancellationToken token)
    {
        List<ObservedFrame> observed = [];
        List<byte> chunk = [];
        byte[] one = new byte[1];
        DateTimeOffset deadline = clock.UtcNow + window;

        while (!token.IsCancellationRequested && clock.UtcNow < deadline)
        {
            // One byte at a time with the inter-frame silence as the timeout: a read
            // that comes back empty IS the t3.5 gap, which is the only frame boundary
            // RTU has. Reading in larger blocks would merge two frames the gap had
            // already separated.
            int read = transport.Read(one, 0, 1, interFrameSilence);

            if (read <= 0)
            {
                Flush(chunk, observed, clock.UtcNow);
                continue;
            }

            chunk.Add(one[0]);

            if (chunk.Count >= MaxChunkLength)
            {
                // Continuous noise at the wrong baud rate never produces a gap, so
                // without this the chunk would grow for the whole window and every
                // ExtractFrames pass over it would cost more than the last.
                Flush(chunk, observed, clock.UtcNow);
            }
        }

        Flush(chunk, observed, clock.UtcNow);
        return observed;
    }

    /// <summary>
    /// Pulls every CRC-valid frame out of one chunk, left to right. A chunk usually
    /// holds a request and its reply; a wrong-baud chunk holds nothing valid at all.
    /// </summary>
    public static IReadOnlyList<ObservedFrame> ExtractFrames(
        ReadOnlySpan<byte> chunk, DateTimeOffset seenUtc)
    {
        List<ObservedFrame> frames = [];
        int start = 0;

        while (start + MinFrameLength <= chunk.Length)
        {
            int matched = 0;

            for (int length = MinFrameLength;
                 length <= Math.Min(MaxFrameLength, chunk.Length - start);
                 length++)
            {
                if (ModbusCrc.IsValid(chunk.Slice(start, length)))
                {
                    byte[] frame = chunk.Slice(start, length).ToArray();
                    frames.Add(new ObservedFrame(frame[0], frame[1], frame, seenUtc));
                    matched = length;
                    break;
                }
            }

            // Shortest match wins and the scan resumes after it. A longer span that
            // also validated would have to contain this one, and a coincidental
            // CRC-16 match on a longer span is not a practical concern.
            start += matched > 0 ? matched : 1;
        }

        return frames;
    }

    private static void Flush(List<byte> chunk, List<ObservedFrame> observed, DateTimeOffset seenUtc)
    {
        if (chunk.Count == 0)
        {
            return;
        }

        observed.AddRange(ExtractFrames(CollectionsMarshal.AsSpan(chunk), seenUtc));
        chunk.Clear();
    }
}
