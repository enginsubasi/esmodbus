using System.IO.Ports;

namespace EsModbus.Core.Transport;

/// <summary>
/// The character formats the Device Finder sweeps. 8E1, 8O1 and 8N2 are the
/// 11-bit characters Modbus_over_serial_line_V1_02 §2.5.1 allows. 8N1 is a
/// 10-bit character and therefore not conformant; it is swept anyway because
/// shipped devices use it, and omitting it would make the finder fail on real
/// hardware. <see cref="SerialFormats.IsStandard"/> is what lets a result say so.
/// </summary>
public enum CharacterFormat
{
    EightEvenOne,
    EightOddOne,
    EightNoneTwo,
    EightNoneOne,
}

/// <summary>One point on the line-settings axis: a baud rate and a character format.</summary>
public readonly record struct LineSetting(int BaudRate, CharacterFormat Format)
{
    public override string ToString() => $"{BaudRate}/{SerialFormats.Display(Format)}";
}

public static class SerialFormats
{
    public static IReadOnlyList<CharacterFormat> All { get; } =
    [
        CharacterFormat.EightEvenOne,
        CharacterFormat.EightOddOne,
        CharacterFormat.EightNoneTwo,
        CharacterFormat.EightNoneOne,
    ];

    public static IReadOnlyList<int> StandardBaudRates { get; } =
        [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    /// <summary>The notation printed on a device's label and read by a technician.</summary>
    public static string Display(CharacterFormat format) => format switch
    {
        CharacterFormat.EightEvenOne => "8E1",
        CharacterFormat.EightOddOne => "8O1",
        CharacterFormat.EightNoneTwo => "8N2",
        _ => "8N1",
    };

    /// <summary>False only for 8N1, the 10-bit character the specification does not allow.</summary>
    public static bool IsStandard(CharacterFormat format) => format != CharacterFormat.EightNoneOne;

    /// <summary>
    /// A fresh <see cref="SerialSettings"/> for one point in the search space.
    /// Always a new instance, never a mutation of <paramref name="template"/>: a
    /// <c>FinderResult</c> carries the settings it was found on, and sharing one
    /// mutable instance across the sweep would rewrite every result each time the
    /// sweep moved to the next line setting.
    /// </summary>
    public static SerialSettings With(SerialSettings template, int baudRate, CharacterFormat format) =>
        new()
        {
            PortName = template.PortName,
            BaudRate = baudRate,
            DataBits = 8,
            Parity = format switch
            {
                CharacterFormat.EightEvenOne => Parity.Even,
                CharacterFormat.EightOddOne => Parity.Odd,
                _ => Parity.None,
            },
            StopBits = format == CharacterFormat.EightNoneTwo ? StopBits.Two : StopBits.One,
        };

    /// <summary>
    /// The inverse of <see cref="With"/>. False for anything outside the swept set
    /// (7-bit characters, two stop bits with parity), rather than guessing.
    /// </summary>
    public static bool TryFrom(SerialSettings settings, out CharacterFormat format)
    {
        format = CharacterFormat.EightNoneOne;

        if (settings.DataBits != 8)
        {
            return false;
        }

        switch (settings.Parity, settings.StopBits)
        {
            case (Parity.Even, StopBits.One):
                format = CharacterFormat.EightEvenOne;
                return true;
            case (Parity.Odd, StopBits.One):
                format = CharacterFormat.EightOddOne;
                return true;
            case (Parity.None, StopBits.Two):
                format = CharacterFormat.EightNoneTwo;
                return true;
            case (Parity.None, StopBits.One):
                format = CharacterFormat.EightNoneOne;
                return true;
            default:
                return false;
        }
    }
}
