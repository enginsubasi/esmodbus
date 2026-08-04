using System.IO.Ports;

namespace EsModbus.Core.Transport;

public sealed class SerialSettings
{
    public string PortName { get; set; } = "COM1";

    public int BaudRate { get; set; } = 9600;

    public Parity Parity { get; set; } = Parity.None;

    public int DataBits { get; set; } = 8;

    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>
    /// Silence required between frames. RTU specifies 3.5 character times; below
    /// 19200 baud that is derived from the baud rate, above it the standard fixes
    /// it at 1.75 ms.
    /// </summary>
    public TimeSpan InterFrameDelay()
    {
        if (BaudRate > 19200)
        {
            return TimeSpan.FromMilliseconds(1.75);
        }

        int bitsPerCharacter = 1 + DataBits + (Parity == Parity.None ? 0 : 1)
            + (StopBits == StopBits.Two ? 2 : 1);
        double milliseconds = 3.5 * bitsPerCharacter * 1000.0 / BaudRate;
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
