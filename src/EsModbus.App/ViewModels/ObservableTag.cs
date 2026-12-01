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
    [NotifyPropertyChangedFor(nameof(IsOn))]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    [NotifyPropertyChangedFor(nameof(IndicatorText))]
    private string displayValue = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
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

    public bool IsBool => Definition.DataType == ModbusDataType.Bool;

    /// <summary>
    /// A writable Bool tag gets a one-click button instead of a text cell. It
    /// writes without the confirmation dialog: decided 2026-12-01 for bench use,
    /// because switching an output is harmless and undone by the next click.
    /// </summary>
    public bool IsToggle => IsBool && IsWritable;

    /// <summary>A read-only Bool tag - a discrete input or status bit - shown as a dot.</summary>
    public bool IsIndicator => IsBool && !IsWritable;

    public bool IsPlain => !IsBool;

    /// <summary>
    /// The device's last reported state, never the state of the button: a device
    /// that refuses or clamps the write leaves the button where the device is.
    /// </summary>
    public bool IsOn => DisplayValue == "1";

    /// <summary>"The opposite of unknown" has no meaning, so an unread tag cannot be toggled.</summary>
    public bool CanToggle => IsToggle && Quality != TagQuality.Bad && DisplayValue != "—";

    public string ToggleText => DisplayValue == "—" ? "—" : IsOn ? "ON" : "OFF";

    public string IndicatorText => DisplayValue == "—" ? "—" : IsOn ? "●  1" : "○  0";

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
