using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum FinderStage
{
    PassiveListen,
    ActiveSweep,
    Confirm,
    Identify,
    Done,
}

/// <summary>
/// Where the scan is. A scan that may run for minutes must show its position, and
/// the line setting and address are what a technician watches to decide whether to
/// let it finish.
/// </summary>
public sealed record FinderProgress(
    FinderStage Stage,
    LineSetting LineSetting,
    byte Address,
    int Completed,
    int Total,
    int HitCount)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Completed / Total, 0, 1);
}
