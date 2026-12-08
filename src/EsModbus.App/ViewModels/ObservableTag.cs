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

    /// <summary>
    /// The value alone, without an enum label: what the editor is seeded with,
    /// so starting an edit never hands the parser a label in brackets.
    /// </summary>
    [ObservableProperty]
    private string rawValue = "—";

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

    /// <summary>The profile's description, shown as the tag name's tooltip; null hides an empty one.</summary>
    public string? Description { get; } =
        string.IsNullOrWhiteSpace(definition.Description) ? null : definition.Description;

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
        RawValue = sample.Text
            ?? (double.IsNaN(sample.Value)
                ? "—"
                : sample.Value.ToString("0.###", CultureInfo.CurrentCulture));

        DisplayValue = sample.Text is null && !double.IsNaN(sample.Value)
            ? Format(Definition, sample.Value)
            : RawValue;

        Quality = sample.Quality;
        TimestampUtc = sample.TimestampUtc;
    }

    /// <summary>
    /// A value as the operator reads it: with its enum label when the profile
    /// names it, "19200 (1)", and as the bare number otherwise. Bool tags are left
    /// bare, because their buttons and dots read the number.
    /// </summary>
    public static string Format(TagDefinition definition, double value)
    {
        string number = value.ToString("0.###", CultureInfo.CurrentCulture);

        return definition.DataType != ModbusDataType.Bool
            && value == Math.Floor(value)
            && value is >= int.MinValue and <= int.MaxValue
            && definition.EnumMap is { Count: > 0 } map
            && map.TryGetValue((int)value, out string? label)
                ? $"{label} ({number})"
                : number;
    }

    /// <summary>
    /// The value an operator's typed enum label stands for, so "even" or "reset"
    /// can be typed as well as the number. Null when the text is no label.
    /// </summary>
    public static double? ParseLabel(TagDefinition definition, string typed)
    {
        if (definition.EnumMap is not { Count: > 0 } map)
        {
            return null;
        }

        foreach ((int key, string label) in map)
        {
            if (string.Equals(label, typed, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }
}
