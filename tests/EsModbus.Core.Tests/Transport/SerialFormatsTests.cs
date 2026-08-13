using System.IO.Ports;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

public class SerialFormatsTests
{
    [Theory]
    [InlineData(CharacterFormat.EightEvenOne, "8E1")]
    [InlineData(CharacterFormat.EightOddOne, "8O1")]
    [InlineData(CharacterFormat.EightNoneTwo, "8N2")]
    [InlineData(CharacterFormat.EightNoneOne, "8N1")]
    public void DisplayUsesTheFieldNotationTechniciansRead(CharacterFormat format, string expected) =>
        Assert.Equal(expected, SerialFormats.Display(format));

    [Fact]
    public void OnlyEightNoneOneIsNonStandard()
    {
        Assert.False(SerialFormats.IsStandard(CharacterFormat.EightNoneOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightEvenOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightOddOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightNoneTwo));
    }

    [Fact]
    public void AllListsFourFormatsAndEightStandardBaudRates()
    {
        Assert.Equal(4, SerialFormats.All.Count);
        Assert.Equal(
            [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200],
            SerialFormats.StandardBaudRates);
    }

    [Theory]
    [InlineData(CharacterFormat.EightEvenOne, Parity.Even, StopBits.One)]
    [InlineData(CharacterFormat.EightOddOne, Parity.Odd, StopBits.One)]
    [InlineData(CharacterFormat.EightNoneTwo, Parity.None, StopBits.Two)]
    [InlineData(CharacterFormat.EightNoneOne, Parity.None, StopBits.One)]
    public void WithMapsEveryFormatOntoSerialSettings(
        CharacterFormat format, Parity parity, StopBits stopBits)
    {
        var template = new SerialSettings { PortName = "COM7", BaudRate = 9600 };

        SerialSettings settings = SerialFormats.With(template, 19200, format);

        Assert.Equal("COM7", settings.PortName);
        Assert.Equal(19200, settings.BaudRate);
        Assert.Equal(8, settings.DataBits);
        Assert.Equal(parity, settings.Parity);
        Assert.Equal(stopBits, settings.StopBits);
    }

    [Fact]
    public void WithNeverMutatesTheTemplate()
    {
        var template = new SerialSettings { PortName = "COM7", BaudRate = 9600 };

        SerialFormats.With(template, 115200, CharacterFormat.EightOddOne);

        Assert.Equal(9600, template.BaudRate);
        Assert.Equal(Parity.None, template.Parity);
    }

    [Fact]
    public void TryFromRecognisesTheFourSweptFormats()
    {
        var settings = new SerialSettings
        {
            BaudRate = 9600, DataBits = 8, Parity = Parity.Even, StopBits = StopBits.One,
        };

        Assert.True(SerialFormats.TryFrom(settings, out CharacterFormat format));
        Assert.Equal(CharacterFormat.EightEvenOne, format);
    }

    [Fact]
    public void TryFromRejectsAFormatOutsideTheSweptSet()
    {
        // Seven data bits exist in ASCII mode only, which is out of scope.
        var settings = new SerialSettings
        {
            BaudRate = 9600, DataBits = 7, Parity = Parity.Even, StopBits = StopBits.One,
        };

        Assert.False(SerialFormats.TryFrom(settings, out _));
    }

    [Fact]
    public void WithProducesSettingsWhoseInterFrameDelayFollowsTheElevenBitRule()
    {
        var template = new SerialSettings { PortName = "COM7" };

        SerialSettings settings = SerialFormats.With(template, 9600, CharacterFormat.EightNoneTwo);

        // 1 start + 8 data + 0 parity + 2 stop = 11 bits, 3.5 characters at 9600 baud.
        // Four decimal places, not more: a TimeSpan tick is 100 ns, so 4.0104166 ms
        // is stored as 4.0104 ms and no assertion can see the digits past that.
        Assert.Equal(
            3.5 * 11 * 1000.0 / 9600,
            settings.InterFrameDelay().TotalMilliseconds,
            precision: 4);
    }

    [Fact]
    public void LineSettingPrintsBaudSlashFormat() =>
        Assert.Equal("19200/8E1", new LineSetting(19200, CharacterFormat.EightEvenOne).ToString());
}
