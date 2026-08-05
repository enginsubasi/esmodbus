namespace EsModbus.Core.Time;

/// <summary>Injected so scheduling is testable without any test waiting in real time.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
