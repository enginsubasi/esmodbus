using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Values;

namespace EsModbus.Core.Validation;

/// <summary>The outcome of a write check. <see cref="Reason"/> is non-null only when denied.</summary>
public readonly record struct WriteCheck(bool Allowed, string? Reason)
{
    public static WriteCheck Ok() => new(true, null);

    public static WriteCheck Deny(string reason) => new(false, reason);
}

/// <summary>
/// The guardrail between an operator and a live device. Called twice per write —
/// by the view model to reject early, and by the channel worker immediately
/// before the frame is built — so the two cannot drift apart.
/// </summary>
public static class WritePolicy
{
    public static WriteCheck Check(TagDefinition tag, double value)
    {
        // Order matters: report the most fundamental objection first, so a
        // read-only tag says so rather than complaining about a range.
        if (tag.Access == TagAccess.ReadOnly)
        {
            return WriteCheck.Deny($"Tag '{tag.Name}' is read-only.");
        }

        if (tag.DataType == ModbusDataType.String)
        {
            return WriteCheck.Deny("String tags cannot be written.");
        }

        // Before the range and enum checks, not after: NaN compares false against
        // both `<` and `>`, so it would slip past Min and Max untouched, and
        // (int)double.NaN is an unspecified conversion that would then be looked
        // up in EnumMap as if it meant something.
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return WriteCheck.Deny("Value is not a number.");
        }

        if (tag.Min is double min && value < min)
        {
            return WriteCheck.Deny(
                $"Value {Format(value)} is below the minimum {Format(min)} for '{tag.Name}'.");
        }

        if (tag.Max is double max && value > max)
        {
            return WriteCheck.Deny(
                $"Value {Format(value)} is above the maximum {Format(max)} for '{tag.Name}'.");
        }

        if (tag.EnumMap is { Count: > 0 } map && !map.ContainsKey((int)value))
        {
            string permitted = string.Join(", ", map.Keys.OrderBy(key => key));
            return WriteCheck.Deny(
                $"Value {Format(value)} is not one of the permitted values for '{tag.Name}': {permitted}.");
        }

        return WriteCheck.Ok();
    }

    private static string Format(double value) =>
        value.ToString("0.###", CultureInfo.CurrentCulture);
}
