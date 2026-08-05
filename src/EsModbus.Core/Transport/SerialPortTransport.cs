using System.Diagnostics;
using System.IO.Ports;

namespace EsModbus.Core.Transport;

public sealed class SerialPortTransport(SerialSettings settings) : ISerialTransport
{
    private SerialPort? port;

    public bool IsOpen => port is { IsOpen: true };

    public void Open()
    {
        Close();

        port = new SerialPort(
            settings.PortName,
            settings.BaudRate,
            settings.Parity,
            settings.DataBits,
            settings.StopBits);

        port.Open();
    }

    public void Close()
    {
        port?.Dispose();
        port = null;
    }

    public void DiscardBuffers()
    {
        if (port is { IsOpen: true })
        {
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
        }
    }

    public void Write(byte[] data)
    {
        // Snapshot into a local so a concurrent Close() (which nulls the field)
        // cannot leave a null reference between this check and the call below.
        // The worst a race against the snapshot can now do is hand us an
        // already-disposed SerialPort, which throws ObjectDisposedException
        // rather than NullReferenceException.
        SerialPort? current = port;

        if (current is not { IsOpen: true })
        {
            throw new IOException($"Port {settings.PortName} is not open.");
        }

        current.Write(data, 0, data.Length);
    }

    public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        SerialPort? current = port;

        if (current is not { IsOpen: true })
        {
            throw new IOException($"Port {settings.PortName} is not open.");
        }

        int total = 0;
        Stopwatch elapsed = Stopwatch.StartNew();

        while (total < count)
        {
            TimeSpan remaining = timeout - elapsed.Elapsed;

            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            current.ReadTimeout = Math.Max(1, (int)remaining.TotalMilliseconds);

            try
            {
                int read = current.Read(buffer, offset + total, count - total);

                if (read <= 0)
                {
                    break;
                }

                total += read;
            }
            catch (TimeoutException)
            {
                break;
            }
        }

        return total;
    }

    public void Dispose() => Close();
}
