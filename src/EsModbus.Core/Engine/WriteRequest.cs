using EsModbus.Core.Profiles;

namespace EsModbus.Core.Engine;

public enum WriteOutcome
{
    Written,
    Rejected,
    Failed,
}

/// <summary>
/// The outcome of one write, raised so the operator learns what happened without
/// having to open the audit file. Queuing a write and never reporting back leaves
/// them believing a setpoint landed when it did not.
/// </summary>
public sealed class WriteCompletedEventArgs(
    string deviceInstanceId,
    string tagName,
    WriteOutcome outcome,
    string sentValue,
    string readBackValue,
    string reason) : EventArgs
{
    public string DeviceInstanceId { get; } = deviceInstanceId;

    public string TagName { get; } = tagName;

    public WriteOutcome Outcome { get; } = outcome;

    public string SentValue { get; } = sentValue;

    public string ReadBackValue { get; } = readBackValue;

    public string Reason { get; } = reason;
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
