using System.Globalization;
using System.Text;
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// One row: the current value of every requested tag, one column each. For Excel,
/// on demand only — the archive stays narrow.
/// </summary>
public static class WideCsvExporter
{
    public static void Export(
        string path,
        TagCache cache,
        IEnumerable<TagKey> keys,
        DateTimeOffset utcNow)
    {
        TagKey[] ordered = [.. keys];
        StringBuilder builder = new();

        builder.Append("timestamp");

        foreach (TagKey key in ordered)
        {
            builder.Append(',').Append(CsvHistorian.Escape(key.ToString()));
        }

        builder.Append('\n');
        builder.Append(utcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        foreach (TagKey key in ordered)
        {
            builder.Append(',');

            if (!cache.TryGet(key, out TagSample sample))
            {
                continue;
            }

            builder.Append(sample.Text is null
                ? sample.Value.ToString("R", CultureInfo.InvariantCulture)
                : CsvHistorian.Escape(sample.Text));
        }

        builder.Append('\n');

        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, builder.ToString());
    }
}
