using EsModbus.Core.Audit;
using EsModbus.Core.Engine;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Audit;

public sealed class CsvAuditLogTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 8, 6, 9, 30, 0, TimeSpan.Zero);

    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private readonly FakeClock clock = new(At);

    private CsvAuditLog Create() => new(root, clock);

    /// <summary>
    /// Opens with FileShare.ReadWrite so the file can be read while the log still
    /// holds it open — which is the whole point of the durability test below, and
    /// the same access a technician needs while the application is running.
    /// </summary>
    private string[] ReadLines(string day = "20260806")
    {
        using var stream = new FileStream(
            Path.Combine(root, $"{day}.csv"),
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);

        using var reader = new StreamReader(stream);

        List<string> lines = [];

        while (reader.ReadLine() is string line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    private static AuditEntry Entry(
        WriteOutcome result = WriteOutcome.Written,
        string readBack = "238",
        string reason = "") =>
        new(At, "engin", "meter-1", "setpoint", "230", "238", readBack, result, reason);

    [Fact]
    public void TheFirstRecordWritesAHeaderAndOneRow()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(
            "timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason",
            lines[0]);
        Assert.Contains("engin,meter-1,setpoint,230,238,238,Written", lines[1]);
    }

    [Fact]
    public void EveryAttemptIsWrittenWithNoDeduplication()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Record(Entry());
            log.Record(Entry());
            log.Flush();
        }

        Assert.Equal(4, ReadLines().Length);
    }

    [Fact]
    public void ARejectedWriteIsRecorded()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(WriteOutcome.Rejected, readBack: "", reason: "above the maximum"));
            log.Flush();
        }

        string row = ReadLines()[1];
        Assert.Contains("Rejected", row);
        Assert.Contains("above the maximum", row);
    }

    [Fact]
    public void AnEmptyReadBackIsWrittenAsAnEmptyCell()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(readBack: "", reason: "WriteOnly tag, not verifiable"));
            log.Flush();
        }

        Assert.Contains("230,238,,Written", ReadLines()[1]);
    }

    [Fact]
    public void TimestampsAreRoundTrippableUtc()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Flush();
        }

        Assert.StartsWith("2026-08-06T09:30:00", ReadLines()[1]);
    }

    [Fact]
    public void CrossingMidnightStartsANewDailyFile()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            clock.Advance(TimeSpan.FromHours(15));
            log.Record(Entry());
            log.Flush();
        }

        Assert.Equal(2, ReadLines("20260806").Length);
        Assert.Equal(2, ReadLines("20260807").Length);
    }

    [Fact]
    public void ReopeningAnExistingDayAppendsWithoutADuplicateHeader()
    {
        using (CsvAuditLog first = Create())
        {
            first.Record(Entry());
            first.Flush();
        }

        using (CsvAuditLog second = Create())
        {
            second.Record(Entry());
            second.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.DoesNotContain("timestamp,user", lines[2]);
    }

    [Fact]
    public void AReasonContainingACommaIsQuoted()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(WriteOutcome.Rejected, readBack: "", reason: "below min, see limits"));
            log.Flush();
        }

        Assert.Contains("\"below min, see limits\"", ReadLines()[1]);
    }

    [Fact]
    public void ARowIsOnDiskWithoutWaitingForFlushOrDispose()
    {
        // Every other test here calls Flush before reading, so none of them could
        // fail for a row still sitting in the writer's buffer - which is exactly
        // what happened: the audit file existed and was empty while the app ran.
        // A record whose purpose is proof must survive the process being killed.
        using CsvAuditLog log = Create();

        log.Record(Entry());

        Assert.Equal(2, ReadLines().Length);
    }

    [Fact]
    public void RecordAfterDisposeThrows()
    {
        CsvAuditLog log = Create();
        log.Record(Entry());
        log.Dispose();

        Assert.Throws<ObjectDisposedException>(() => log.Record(Entry()));
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
