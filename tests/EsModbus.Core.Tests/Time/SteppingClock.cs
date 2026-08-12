using EsModbus.Core.Time;

namespace EsModbus.Core.Tests.Time;

/// <summary>
/// Advances by a fixed step on every read. <see cref="FakeClock"/> is the right
/// tool where the test drives time explicitly, but a loop that runs until a
/// wall-clock window elapses never terminates against a clock that never moves.
/// </summary>
public sealed class SteppingClock(DateTimeOffset start, TimeSpan step) : IClock
{
    private DateTimeOffset now = start;

    public DateTimeOffset UtcNow
    {
        get
        {
            DateTimeOffset current = now;
            now += step;
            return current;
        }
    }
}
