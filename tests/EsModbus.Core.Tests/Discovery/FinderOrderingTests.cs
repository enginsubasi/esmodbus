using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOrderingTests
{
    [Fact]
    public void TheSpecificationsDefaultLineSettingIsTriedFirst()
    {
        IReadOnlyList<LineSetting> order = LineSettings(new FinderOptions());

        Assert.Equal(
            [
                new LineSetting(19200, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightNoneOne),
                new LineSetting(19200, CharacterFormat.EightNoneOne),
            ],
            order.Take(4));
    }

    [Fact]
    public void EveryConfiguredCombinationAppearsExactlyOnce()
    {
        IReadOnlyList<LineSetting> order = LineSettings(new FinderOptions());

        Assert.Equal(32, order.Count);
        Assert.Equal(32, order.Distinct().Count());
    }

    [Fact]
    public void TheRemainderRunsByBaudAscendingWithEvenParityBeforeTheRest()
    {
        var options = new FinderOptions { BaudRates = [1200, 2400], Formats = [.. SerialFormats.All] };

        IReadOnlyList<LineSetting> order = LineSettings(options);

        Assert.Equal(
            [
                new LineSetting(1200, CharacterFormat.EightEvenOne),
                new LineSetting(1200, CharacterFormat.EightNoneOne),
                new LineSetting(1200, CharacterFormat.EightOddOne),
                new LineSetting(1200, CharacterFormat.EightNoneTwo),
                new LineSetting(2400, CharacterFormat.EightEvenOne),
                new LineSetting(2400, CharacterFormat.EightNoneOne),
                new LineSetting(2400, CharacterFormat.EightOddOne),
                new LineSetting(2400, CharacterFormat.EightNoneTwo),
            ],
            order);
    }

    [Fact]
    public void NarrowingTheAxesNarrowsTheOrder()
    {
        var options = new FinderOptions
        {
            BaudRates = [9600, 19200],
            Formats = [CharacterFormat.EightEvenOne],
        };

        Assert.Equal(
            [
                new LineSetting(19200, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightEvenOne),
            ],
            LineSettings(options));
    }

    [Fact]
    public void AddressOneThenTwoToTenThenTwoHundredFortySeven()
    {
        IReadOnlyList<byte> order = FinderOrdering.Addresses(new FinderOptions(), factoryDefault: null);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 247, 11, 12], order.Take(13));
        Assert.Equal(247, order.Count);
        Assert.Equal(247, order.Distinct().Count());
    }

    [Fact]
    public void AProfilesFactoryDefaultAddressGoesFirst()
    {
        IReadOnlyList<byte> order = FinderOrdering.Addresses(new FinderOptions(), factoryDefault: 100);

        Assert.Equal(100, order[0]);
        Assert.Equal(1, order[1]);
        Assert.Equal(247, order.Distinct().Count());
    }

    [Fact]
    public void AFactoryDefaultOutsideTheConfiguredRangeIsIgnored()
    {
        var options = new FinderOptions { FirstAddress = 1, LastAddress = 10 };

        IReadOnlyList<byte> order = FinderOrdering.Addresses(options, factoryDefault: 100);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], order);
    }

    [Fact]
    public void ANarrowedAddressRangeKeepsTheSamePriorityOrder()
    {
        var options = new FinderOptions { FirstAddress = 5, LastAddress = 12 };

        Assert.Equal([5, 6, 7, 8, 9, 10, 11, 12], FinderOrdering.Addresses(options, null));
    }

    [Fact]
    public void AddressZeroIsNeverOrdered()
    {
        // Broadcast. There is no "ping everything" shortcut, and no frame is ever
        // addressed to 0 by this application.
        Assert.DoesNotContain((byte)0, FinderOrdering.Addresses(new FinderOptions(), null));
    }

    [Fact]
    public void AnEmptyRangeOrdersNothingRatherThanThrowing()
    {
        var options = new FinderOptions { FirstAddress = 40, LastAddress = 10 };

        Assert.Empty(FinderOrdering.Addresses(options, null));
    }

    /// <summary>
    /// The production caller narrows the two axes and passes those; these tests read
    /// the same two off a <see cref="FinderOptions"/> so they stay written in terms
    /// of a configuration rather than two loose lists.
    /// </summary>
    private static IReadOnlyList<LineSetting> LineSettings(FinderOptions options) =>
        FinderOrdering.LineSettings(options.BaudRates, options.Formats);
}
