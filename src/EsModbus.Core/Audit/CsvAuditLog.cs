using System.Globalization;
using EsModbus.Core.Historian;
using EsModbus.Core.Time;

namespace EsModbus.Core.Audit;

/// <summary>
/// Appends every write attempt to one narrow CSV per day, kept separate from
/// readings so the record stays small enough to hand over as proof. Files are
/// never deleted: an audit trail that removes its own evidence is worth less
/// than one that does not.
/// </summary>
public sealed class CsvAuditLog(string auditDirectory, IClock clock) : IAuditLog
{
    private const string Header =
        "timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason";

    private readonly object gate = new();

    private StreamWriter? writer;
    private string? openDay;
    private bool disposed;

    public void Record(AuditEntry entry)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            // Unlike the historian there is no deadband and no heartbeat:
            // every attempt is written, including rejections.
            StreamWriter target = WriterFor(clock.UtcNow);

            target.Write(entry.TimestampUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.User));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Device));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Tag));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.OldValue));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.SentValue));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.ReadBackValue));
            target.Write(',');
            target.Write(entry.Result);
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Reason));
            target.Write('\n');

            // Flushed per row, unlike the historian's buffered stream. Writes are
            // rare, so the cost is nothing, and a record whose purpose is proof
            // must not be sitting in a buffer when the process is killed.
            target.Flush();
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            writer?.Flush();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            writer?.Flush();
            writer?.Dispose();
            writer = null;
            openDay = null;
            disposed = true;
        }
    }

    private StreamWriter WriterFor(DateTimeOffset utcNow)
    {
        string day = utcNow.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        if (writer is not null && openDay == day)
        {
            return writer;
        }

        writer?.Flush();
        writer?.Dispose();

        Directory.CreateDirectory(auditDirectory);
        string path = Path.Combine(auditDirectory, day + ".csv");

        // Computed from disk, so reopening an existing day appends rather
        // than writing a second header.
        bool isNew = !File.Exists(path);

        // FileShare.ReadWrite, not StreamWriter's default: the technician this file
        // exists for must be able to open it while the application is still
        // running, and a proof file nobody can read until shutdown is no proof.
        writer = new StreamWriter(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));

        openDay = day;

        if (isNew)
        {
            writer.Write(Header);
            writer.Write('\n');
        }

        return writer;
    }
}
