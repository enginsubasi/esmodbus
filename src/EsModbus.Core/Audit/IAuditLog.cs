using EsModbus.Core.Engine;

namespace EsModbus.Core.Audit;

/// <summary>One recorded write attempt, successful or not.</summary>
public readonly record struct AuditEntry(
    DateTimeOffset TimestampUtc,
    string User,
    string Device,
    string Tag,
    string OldValue,
    string SentValue,
    string ReadBackValue,
    WriteOutcome Result,
    string Reason);

/// <summary>
/// The audit seam. Phase 2 ships a CSV implementation; substituting a database
/// later requires no change above this interface, exactly as IHistorian works.
/// </summary>
public interface IAuditLog : IDisposable
{
    void Record(AuditEntry entry);

    void Flush();
}
