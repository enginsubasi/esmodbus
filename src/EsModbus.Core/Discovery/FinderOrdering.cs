using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Ordering matters more than raw throughput: the median case should finish in
/// seconds rather than approaching the fourteen-minute worst case, and the only way
/// to get that is to try the likely combinations first.
/// </summary>
public static class FinderOrdering
{
    /// <summary>
    /// The specification's default first, then the settings most shipped devices
    /// actually leave the factory on.
    /// </summary>
    private static readonly LineSetting[] Preferred =
    [
        new(19200, CharacterFormat.EightEvenOne),
        new(9600, CharacterFormat.EightEvenOne),
        new(9600, CharacterFormat.EightNoneOne),
        new(19200, CharacterFormat.EightNoneOne),
    ];

    /// <summary>8E1 before 8N1 before 8O1 before 8N2, by how often each is met in the field.</summary>
    private static int Rank(CharacterFormat format) => format switch
    {
        CharacterFormat.EightEvenOne => 0,
        CharacterFormat.EightNoneOne => 1,
        CharacterFormat.EightOddOne => 2,
        _ => 3,
    };

    /// <summary>
    /// Takes the two axes rather than the whole <see cref="FinderOptions"/>: those
    /// are the only fields it reads, and a caller that has narrowed them cannot then
    /// hand over an options object whose other fields silently reverted to defaults.
    /// </summary>
    public static IReadOnlyList<LineSetting> LineSettings(
        IReadOnlyList<int> baudRates, IReadOnlyList<CharacterFormat> formats)
    {
        HashSet<LineSetting> configured =
        [
            .. baudRates
                .Distinct()
                .SelectMany(
                    _ => formats.Distinct(),
                    (baud, format) => new LineSetting(baud, format)),
        ];

        List<LineSetting> order = [.. Preferred.Where(configured.Contains)];

        order.AddRange(
            configured
                .Except(order)
                .OrderBy(setting => setting.BaudRate)
                .ThenBy(setting => Rank(setting.Format)));

        return order;
    }

    /// <summary>
    /// Address 1 first, then 2–10, then 247, then the remainder ascending. A product
    /// profile's factory default overrides the head of that list.
    /// </summary>
    public static IReadOnlyList<byte> Addresses(FinderOptions options, byte? factoryDefault)
    {
        byte first = Math.Max(options.FirstAddress, FinderOptions.MinAddress);
        byte last = Math.Min(options.LastAddress, FinderOptions.MaxAddress);

        if (first > last)
        {
            return [];
        }

        List<byte> order = [];

        void Add(byte address)
        {
            if (address >= first && address <= last && !order.Contains(address))
            {
                order.Add(address);
            }
        }

        if (factoryDefault is byte preferred)
        {
            Add(preferred);
        }

        for (byte address = 1; address <= 10; address++)
        {
            Add(address);
        }

        Add(FinderOptions.MaxAddress);

        for (int address = first; address <= last; address++)
        {
            Add((byte)address);
        }

        return order;
    }
}
