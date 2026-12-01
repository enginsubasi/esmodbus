namespace EsModbus.App.ViewModels;

/// <summary>
/// What the operator is shown before a write leaves the machine. The raw value
/// is on it deliberately: someone entering 23.75 at Scale 0.1 must see that 238
/// is what actually goes out, so rounding is never silent.
/// </summary>
public sealed class ConfirmWriteViewModel(
    string deviceName,
    string tagName,
    string unit,
    string oldValue,
    string newValue,
    string rawValue,
    string note = "")
{
    public string DeviceName { get; } = deviceName;

    public string TagName { get; } = tagName;

    public string Unit { get; } = unit;

    public string OldValue { get; } = oldValue;

    public string NewValue { get; } = newValue;

    public string RawValue { get; } = rawValue;

    public string Summary =>
        $"{DeviceName} · {TagName}";

    public string Change =>
        string.IsNullOrEmpty(Unit)
            ? $"{OldValue}  →  {NewValue}"
            : $"{OldValue} {Unit}  →  {NewValue} {Unit}";

    public string RawLine => $"Register value sent: {RawValue}";

    /// <summary>
    /// What else the write will do, beyond changing one value - for a slave
    /// address, that the device moves and the workspace follows it. Empty for an
    /// ordinary write.
    /// </summary>
    public string Note { get; } = note;
}
