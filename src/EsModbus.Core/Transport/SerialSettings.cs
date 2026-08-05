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
        // A non-positive BaudRate (an empty free-text grid cell defaults an int to
        // 0) would otherwise divide by zero below, producing
        // TimeSpan.FromMilliseconds(double.PositiveInfinity), which throws
        // OverflowException with no mention of what was actually wrong. Failing
        // here instead gives a message that names the field and the bad value.
        if (BaudRate <= 0)
        {
            throw new InvalidOperationException(
                $"BaudRate must be positive to compute the inter-frame delay; was {BaudRate}.");
        }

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
