using System.Globalization;
using EsModbus.Core.Engine;
using EsModbus.Core.Time;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

public sealed class CsvHistorianOptions
{
    /// <summary>A change no larger than this is not written. Zero writes every change.</summary>
    public double Deadband { get; set; }

    /// <summary>
    /// An unchanged tag is written this often anyway, so a reader can tell
    /// "still running, nothing changed" from "stopped".
    /// </summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Appends to one narrow CSV per day. Narrow form tolerates a tag set that
/// changes between sessions; wide form does not.
/// </summary>
public sealed class CsvHistorian(
    string logsDirectory,
    string workspaceName,
    IClock clock,
    CsvHistorianOptions options) : IHistorian
{
    private const string Header = "timestamp,device,tag,value,quality";

    private readonly record struct LastWrite(double Value, TagQuality Quality, DateTimeOffset When);

    private readonly object gate = new();
    private readonly Dictionary<TagKey, LastWrite> lastWrites = [];

    private StreamWriter? writer;
    private string? openDay;

    public void Record(TagKey key, TagSample sample)
    {
        lock (gate)
        {
            if (!ShouldWrite(key, sample))
            {
                return;
            }

            StreamWriter target = WriterFor(clock.UtcNow);
            target.Write(sample.TimestampUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            target.Write(',');
            target.Write(Escape(key.DeviceInstanceId));
            target.Write(',');
            target.Write(Escape(key.TagName));
            target.Write(',');
            target.Write(sample.Text is null
                ? sample.Value.ToString("R", CultureInfo.InvariantCulture)
                : Escape(sample.Text));
            target.Write(',');
            target.Write(sample.Quality);
            target.Write('\n');

            lastWrites[key] = new LastWrite(sample.Value, sample.Quality, clock.UtcNow);
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            writer?.Flush();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            writer?.Flush();
            writer?.Dispose();
            writer = null;
            openDay = null;
        }
    }

    private bool ShouldWrite(TagKey key, TagSample sample)
    {
        if (!lastWrites.TryGetValue(key, out LastWrite previous))
        {
            return true;
        }

        if (previous.Quality != sample.Quality)
        {
            return true;
        }

        if (clock.UtcNow - previous.When >= options.HeartbeatInterval)
        {
            return true;
        }

        if (sample.Text is not null)
        {
            return true;
        }

        double change = Math.Abs(sample.Value - previous.Value);
        return double.IsNaN(change) || change > options.Deadband;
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

        string directory = Path.Combine(logsDirectory, workspaceName);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, day + ".csv");
        bool isNew = !File.Exists(path);

        writer = new StreamWriter(path, append: true);
        openDay = day;

        if (isNew)
        {
            writer.Write(Header);
            writer.Write('\n');
        }

        return writer;
    }

    internal static string Escape(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n'))
        {
            return value;
        }

        return '"' + value.Replace("\"", "\"\"") + '"';
    }
}
