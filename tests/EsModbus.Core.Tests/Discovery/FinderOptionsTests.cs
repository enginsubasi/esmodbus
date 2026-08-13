using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOptionsTests
{
    [Fact]
    public void DefaultsSweepTheWholeGenericSearchSpace()
    {
        var options = new FinderOptions();

        Assert.Equal(1, options.SchemaVersion);
        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
        Assert.Equal(SerialFormats.All, options.Formats);
        Assert.Equal(1, options.FirstAddress);
        Assert.Equal(247, options.LastAddress);
        Assert.True(options.PassiveListenFirst);
        Assert.Equal(500, options.PassiveListenMs);
        Assert.Equal(50, options.MinProbeTimeoutMs);
        Assert.Equal(25, options.ProbeTimeoutMarginMs);
        Assert.Equal(2, options.ConfirmRepetitions);
        Assert.Equal(1000, options.ConfirmTimeoutMs);

        // Off by default: a bus with two devices at the same address is a fault the
        // user needs to see.
        Assert.False(options.StopOnFirstHit);
    }

    [Fact]
    public void DefaultsAreValid() => Assert.Empty(new FinderOptions { PortName = "COM3" }.Validate());

    [Fact]
    public void APortNameIsRequired()
    {
        var options = new FinderOptions { PortName = "   " };

        Assert.Contains(options.Validate(), problem => problem.Contains("port"));
    }

    [Fact]
    public void AddressZeroIsRejectedBecauseItIsBroadcast()
    {
        // §2.1: broadcasts are necessarily write commands and are never answered.
        var options = new FinderOptions { PortName = "COM3", FirstAddress = 0 };

        Assert.Contains(options.Validate(), problem => problem.Contains("broadcast"));
    }

    [Fact]
    public void AddressesAboveTwoHundredFortySevenAreReserved()
    {
        var options = new FinderOptions { PortName = "COM3", LastAddress = 255 };

        Assert.Contains(options.Validate(), problem => problem.Contains("247"));
    }

    [Fact]
    public void AnInvertedAddressRangeIsRejected()
    {
        var options = new FinderOptions { PortName = "COM3", FirstAddress = 20, LastAddress = 10 };

        Assert.Contains(options.Validate(), problem => problem.Contains("range"));
    }

    [Fact]
    public void AtLeastOneBaudRateAndOneFormatAreRequired()
    {
        var options = new FinderOptions { PortName = "COM3", BaudRates = [], Formats = [] };

        Assert.Equal(2, options.Validate().Count);
    }

    [Fact]
    public void ANonPositiveBaudRateIsRejected()
    {
        var options = new FinderOptions { PortName = "COM3", BaudRates = [9600, 0] };

        Assert.Contains(options.Validate(), problem => problem.Contains("Baud"));
    }

    [Fact]
    public void ConfirmRepetitionsMustBeAtLeastOne()
    {
        var options = new FinderOptions { PortName = "COM3", ConfirmRepetitions = 0 };

        Assert.Contains(options.Validate(), problem => problem.Contains("repetition"));
    }

    [Fact]
    public void EveryProblemIsReportedAtOnceNotJustTheFirst()
    {
        // This drives a form; one error per attempt makes a misconfigured scan a
        // guessing game.
        var options = new FinderOptions
        {
            PortName = string.Empty,
            BaudRates = [],
            ConfirmRepetitions = 0,
        };

        Assert.Equal(3, options.Validate().Count);
    }
}
