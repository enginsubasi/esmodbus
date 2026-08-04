using System.IO.Ports;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

public class SerialSettingsTests
{
    [Fact]
    public void InterFrameDelayAbove19200BaudReturns1Point75Ms()
    {
        var settings = new SerialSettings { BaudRate = 38400 };
        TimeSpan delay = settings.InterFrameDelay();

        Assert.Equal(TimeSpan.FromMilliseconds(1.75), delay);
    }

    [Fact]
    public void InterFrameDelay9600_8N1ReturnsCorrectDerivedValue()
    {
        var settings = new SerialSettings
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One
        };

        TimeSpan delay = settings.InterFrameDelay();

        // Computed: 3.5 * (1 + 8 + 0 + 1) * 1000 / 9600 = 3.5 * 10 * 1000 / 9600 ≈ 3.645833 ms
        TimeSpan expected = TimeSpan.FromMilliseconds(35000.0 / 9600.0);
        Assert.Equal(expected, delay);
    }

    [Fact]
    public void InterFrameDelayWithParityIsLongerThanWithout()
    {
        var settingsWithoutParity = new SerialSettings
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One
        };

        var settingsWithParity = new SerialSettings
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.Even,
            StopBits = StopBits.One
        };

        TimeSpan delayWithout = settingsWithoutParity.InterFrameDelay();
        TimeSpan delayWith = settingsWithParity.InterFrameDelay();

        Assert.True(delayWith > delayWithout,
            $"Delay with parity ({delayWith}) should be longer than without ({delayWithout})");
    }

    [Fact]
    public void InterFrameDelayWithTwoStopBitsIsLongerThanOne()
    {
        var settingsOneStopBit = new SerialSettings
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One
        };

        var settingsTwoStopBits = new SerialSettings
        {
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.Two
        };

        TimeSpan delayOne = settingsOneStopBit.InterFrameDelay();
        TimeSpan delayTwo = settingsTwoStopBits.InterFrameDelay();

        Assert.True(delayTwo > delayOne,
            $"Delay with two stop bits ({delayTwo}) should be longer than one ({delayOne})");
    }
}
