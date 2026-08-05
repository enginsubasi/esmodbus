using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.App.ViewModels;

public sealed partial class ObservableTag(
    TagKey key,
    string deviceName,
    string tagName,
    string unit) : ObservableObject
{
    [ObservableProperty]
    private string displayValue = "—";

    [ObservableProperty]
    private TagQuality quality = TagQuality.Bad;

    [ObservableProperty]
    private DateTimeOffset timestampUtc;

    public TagKey Key { get; } = key;

    public string DeviceName { get; } = deviceName;

    public string TagName { get; } = tagName;

    public string Unit { get; } = unit;

    public void Refresh(TagSample sample)
    {
        DisplayValue = sample.Text
            ?? (double.IsNaN(sample.Value)
                ? "—"
                : sample.Value.ToString("0.###", CultureInfo.CurrentCulture));

        Quality = sample.Quality;
        TimestampUtc = sample.TimestampUtc;
    }
}
