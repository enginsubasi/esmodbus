using EsModbus.Core.Profiles;

namespace EsModbus.Core.Engine;

public enum WriteOutcome
{
    Written,
    Rejected,
    Failed,
}

/// <summary>One operator-initiated write, queued for a channel worker.</summary>
public sealed class WriteRequest
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string DeviceInstanceId { get; init; }

    public required TagDefinition Tag { get; init; }

    public required double Value { get; init; }

    public required DateTimeOffset EnqueuedUtc { get; init; }
}
