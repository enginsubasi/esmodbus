using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using EsModbus.Core.Values;

namespace EsModbus.App.Converters;

/// <summary>
/// A stale value shown in confident black is worse than a blank one, so quality
/// drives the row colour directly.
/// </summary>
public sealed class QualityBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            TagQuality.Good => Brushes.Black,
            TagQuality.Stale => Brushes.Gray,
            TagQuality.Uncertain => Brushes.DarkGoldenrod,
            _ => Brushes.Firebrick,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
