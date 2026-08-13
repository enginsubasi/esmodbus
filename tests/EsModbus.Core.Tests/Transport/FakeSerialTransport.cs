using EsModbus.Core.Tests.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

/// <summary>
/// Replays scripted byte sequences so protocol and engine behaviour, including
/// every failure mode, is verifiable with no hardware attached.
/// </summary>
public sealed class FakeSerialTransport : ISerialTransport
{
    private enum ScriptKind
    {
        Response,
        Timeout,
        PortLoss,
    }

    private readonly record struct ScriptStep(ScriptKind Kind, byte[] Data);

    private readonly Queue<ScriptStep> script = new();
    private byte[] current = [];
    private int currentOffset;
    private FakeClock? trickleClock;
    private TimeSpan trickleInterval;

    public List<byte[]> Written { get; } = [];

    public int OpenCount { get; private set; }

    public bool IsOpen { get; private set; }

    public void EnqueueResponse(byte[] response) =>
        script.Enqueue(new ScriptStep(ScriptKind.Response, response));

    public void EnqueueTimeout() =>
        script.Enqueue(new ScriptStep(ScriptKind.Timeout, []));

    public void EnqueuePortLoss() =>
        script.Enqueue(new ScriptStep(ScriptKind.PortLoss, []));

    /// <summary>
    /// Delivers one byte per <see cref="Read"/> call, <paramref name="interval"/>
    /// apart, and charges <paramref name="clock"/> for the wait. The
    /// <see cref="ISerialTransport"/> contract lets every call consume its whole
    /// timeout, so a caller that hands each read the full timeout costs one timeout
    /// per byte rather than one per transaction. A line trickling bytes at just
    /// under that interval is the case where that difference is seconds, and the
    /// default mode — every byte in a single read — cannot show it.
    /// </summary>
    public void Trickle(FakeClock clock, TimeSpan interval)
    {
        trickleClock = clock;
        trickleInterval = interval;
    }

    public void Open()
    {
        IsOpen = true;
        OpenCount++;
    }

    public void Close() => IsOpen = false;

    public void DiscardBuffers()
    {
        current = [];
        currentOffset = 0;
    }

    public void Write(byte[] data)
    {
        if (!IsOpen)
        {
            throw new IOException("Port is not open.");
        }

        Written.Add(data);
    }

    public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        if (!IsOpen)
        {
            throw new IOException("Port is not open.");
        }

        if (trickleClock is not null)
        {
            if (trickleInterval > timeout)
            {
                // The next byte had not arrived when the caller's timeout elapsed,
                // and the wait is charged either way.
                trickleClock.Advance(timeout);
                return 0;
            }

            trickleClock.Advance(trickleInterval);
            count = Math.Min(count, 1);
        }

        if (currentOffset >= current.Length)
        {
            if (script.Count == 0)
            {
                return 0;
            }

            ScriptStep step = script.Dequeue();

            if (step.Kind == ScriptKind.Timeout)
            {
                return 0;
            }

            if (step.Kind == ScriptKind.PortLoss)
            {
                IsOpen = false;
                throw new IOException("Simulated port loss.");
            }

            current = step.Data;
            currentOffset = 0;
        }

        int available = Math.Min(count, current.Length - currentOffset);
        Array.Copy(current, currentOffset, buffer, offset, available);
        currentOffset += available;
        return available;
    }

    public void Dispose() => Close();
}
