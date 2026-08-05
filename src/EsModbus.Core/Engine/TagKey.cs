namespace EsModbus.Core.Engine;

/// <summary>Identifies one tag on one device instance.</summary>
public readonly record struct TagKey(string DeviceInstanceId, string TagName)
{
    public override string ToString() => $"{DeviceInstanceId}/{TagName}";
}

public sealed class TagChangedEventArgs(IReadOnlyList<TagKey> keys) : EventArgs
{
    public IReadOnlyList<TagKey> Keys { get; } = keys;
}
