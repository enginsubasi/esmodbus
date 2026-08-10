using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Values;

namespace EsModbus.App.ViewModels;

public sealed partial class ObservableTag(
    TagKey key,
    string deviceName,
    TagDefinition definition) : ObservableObject
{
    [ObservableProperty]
    private string displayValue = "—";

    [ObservableProperty]
    private TagQuality quality = TagQuality.Bad;

    [ObservableProperty]
    private DateTimeOffset timestampUtc;

    /// <summary>
    /// What the operator has typed into the Value cell. Separate from
    /// <see cref="DisplayValue"/> so an in-progress edit is never overwritten by
    /// an incoming poll, and so a cancelled edit leaves no trace.
    /// </summary>
    [ObservableProperty]
    private string editValue = string.Empty;

    public TagKey Key { get; } = key;

    public string DeviceName { get; } = deviceName;

    public TagDefinition Definition { get; } = definition;

    public string TagName { get; } = definition.Name;

    public string Unit { get; } = definition.Unit;

    /// <summary>
    /// Drives the grid's IsReadOnly binding, so a tag that cannot be written
    /// cannot even be typed into. String tags are excluded because Phase 2
    /// writes numbers only.
    /// </summary>
    public bool IsWritable =>
        Definition.Access != TagAccess.ReadOnly
        && Definition.DataType != ModbusDataType.String;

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
