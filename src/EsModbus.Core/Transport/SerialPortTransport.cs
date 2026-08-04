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
        if (port is not { IsOpen: true })
        {
            throw new IOException($"Port {settings.PortName} is not open.");
        }

        port.Write(data, 0, data.Length);
    }

    public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        if (port is not { IsOpen: true })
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

            port.ReadTimeout = Math.Max(1, (int)remaining.TotalMilliseconds);

            try
            {
                int read = port.Read(buffer, offset + total, count - total);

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
