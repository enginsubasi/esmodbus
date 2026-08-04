using System.Globalization;
using System.Text;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>Which spreadsheet column supplies which tag field. Null means "use the default".</summary>
public sealed class CsvColumnMap
{
    public required string Name { get; init; }

    public required string Address { get; init; }

    public string? Description { get; init; }

    public string? Unit { get; init; }

    public string? FunctionCode { get; init; }

    public string? DataType { get; init; }

    public string? WordOrder { get; init; }

    public string? BitIndex { get; init; }

    public string? Scale { get; init; }

    public string? Offset { get; init; }

    public string? Access { get; init; }

    public string? PollGroup { get; init; }

    public string? StringLength { get; init; }
}

public sealed record CsvImportRowError(int LineNumber, string Message);

public sealed record CsvImportResult(
    IReadOnlyList<TagDefinition> Tags,
    IReadOnlyList<CsvImportRowError> Errors);

public static class CsvProfileImporter
{
    public static IReadOnlyList<string> ReadHeaders(TextReader reader)
    {
        (string? header, _) = ReadNonBlankLine(reader);

        return header is null ? [] : SplitLine(header, DetectDelimiter(header));
    }

    public static CsvImportResult Import(TextReader reader, CsvColumnMap map)
    {
        (string? headerLine, int headerLineNumber) = ReadNonBlankLine(reader);

        if (headerLine is null)
        {
            return new CsvImportResult([], []);
        }

        char delimiter = DetectDelimiter(headerLine);
        IReadOnlyList<string> headers = SplitLine(headerLine, delimiter);
        Dictionary<string, int> index = BuildIndex(headers, map);

        List<TagDefinition> tags = [];
        List<CsvImportRowError> errors = [];

        // The header may not be physical line 1 if the sheet starts with blank
        // lines, and a technician diagnosing a bad row needs the number Excel
        // would show, not a count of non-blank lines.
        int lineNumber = headerLineNumber;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            IReadOnlyList<string> fields = SplitLine(line, delimiter);

            if (fields.Count > headers.Count)
            {
                // A row cannot legitimately carry more columns than the header
                // declares. The usual cause is an unescaped delimiter inside a
                // value, which silently shifts every later column, so reject
                // rather than import misaligned data.
                errors.Add(new CsvImportRowError(
                    lineNumber,
                    $"Row has {fields.Count} fields, header has {headers.Count}."));
                continue;
            }

            if (index.Values.Any(position => position >= fields.Count))
            {
                // A row with fewer fields than the header is fine when the
                // missing trailing columns are ones nothing maps to -- ragged
                // trailing columns are a routine Excel export artifact. But if
                // a *mapped* column's value fell off the end (e.g. an
                // unterminated quote swallowed the rest of the row), that is
                // real corruption and must be reported, not silently defaulted.
                errors.Add(new CsvImportRowError(
                    lineNumber,
                    $"Row has {fields.Count} fields, header has {headers.Count}."));
                continue;
            }

            try
            {
                tags.Add(BuildTag(map, index, fields));
            }
            catch (Exception exception)
            {
                // One malformed row must not lose the other 299.
                errors.Add(new CsvImportRowError(lineNumber, exception.Message));
            }
        }

        return new CsvImportResult(tags, errors);
    }

    private static Dictionary<string, int> BuildIndex(
        IReadOnlyList<string> headers,
        CsvColumnMap map)
    {
        Dictionary<string, int> byHeader = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < headers.Count; i++)
        {
            byHeader[headers[i]] = i;
        }

        Dictionary<string, int> index = new(StringComparer.OrdinalIgnoreCase);

        foreach (string? column in new[]
        {
            map.Name, map.Address, map.Description, map.Unit, map.FunctionCode,
            map.DataType, map.WordOrder, map.BitIndex, map.Scale, map.Offset,
            map.Access, map.PollGroup, map.StringLength,
        })
        {
            if (column is null)
            {
                continue;
            }

            if (!byHeader.TryGetValue(column, out int position))
            {
                throw new InvalidOperationException(
                    $"Mapped column '{column}' is not present in the file.");
            }

            index[column] = position;
        }

        return index;
    }

    private static TagDefinition BuildTag(
        CsvColumnMap map,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        string name = Required(map.Name, index, fields);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new FormatException($"Column '{map.Name}' is empty.");
        }

        var tag = new TagDefinition
        {
            Name = name.Trim(),
            Address = ParseUInt16(map.Address, index, fields),
        };

        if (Optional(map.Description, index, fields) is { } description)
        {
            tag.Description = description;
        }

        if (Optional(map.Unit, index, fields) is { } unit)
        {
            tag.Unit = unit;
        }

        if (Optional(map.FunctionCode, index, fields) is { Length: > 0 } functionCode)
        {
            tag.FunctionCode = ParseEnum<FunctionCode>(map.FunctionCode!, functionCode);
        }

        if (Optional(map.DataType, index, fields) is { Length: > 0 } dataType)
        {
            tag.DataType = ParseEnum<ModbusDataType>(map.DataType!, dataType);
        }

        if (Optional(map.WordOrder, index, fields) is { Length: > 0 } wordOrder)
        {
            tag.WordOrder = ParseEnum<WordOrder>(map.WordOrder!, wordOrder);
        }

        if (Optional(map.Access, index, fields) is { Length: > 0 } access)
        {
            tag.Access = ParseEnum<TagAccess>(map.Access!, access);
        }

        if (Optional(map.BitIndex, index, fields) is { Length: > 0 } bitIndex)
        {
            tag.BitIndex = ParseInt32(map.BitIndex!, bitIndex);
        }

        if (Optional(map.StringLength, index, fields) is { Length: > 0 } stringLength)
        {
            tag.StringLength = ParseInt32(map.StringLength!, stringLength);
        }

        if (Optional(map.Scale, index, fields) is { Length: > 0 } scale)
        {
            tag.Scale = ParseDouble(map.Scale!, scale);
        }

        if (Optional(map.Offset, index, fields) is { Length: > 0 } offset)
        {
            tag.Offset = ParseDouble(map.Offset!, offset);
        }

        if (Optional(map.PollGroup, index, fields) is { Length: > 0 } pollGroup)
        {
            tag.PollGroup = pollGroup;
        }

        return tag;
    }

    private static string Required(
        string column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        int position = index[column];

        if (position >= fields.Count)
        {
            throw new FormatException($"Row has no value for column '{column}'.");
        }

        return fields[position];
    }

    private static string? Optional(
        string? column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        if (column is null || !index.TryGetValue(column, out int position) || position >= fields.Count)
        {
            return null;
        }

        return fields[position].Trim();
    }

    private static ushort ParseUInt16(
        string column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        string raw = Required(column, index, fields).Trim();

        return ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a register address.");
    }

    private static int ParseInt32(string column, string raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not an integer.");

    private static double ParseDouble(string column, string raw) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a number.");

    private static TEnum ParseEnum<TEnum>(string column, string raw)
        where TEnum : struct, Enum =>
        Enum.TryParse(raw, ignoreCase: true, out TEnum value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a valid {typeof(TEnum).Name}.");

    /// <summary>
    /// Reads past any leading blank lines and returns the first non-blank one,
    /// along with the 1-based physical line number it occupies. Callers use
    /// that number to seed line counting so reported line numbers always match
    /// what the technician sees in Excel, even when the sheet opens with
    /// blank rows.
    /// </summary>
    private static (string? Line, int LineNumber) ReadNonBlankLine(TextReader reader)
    {
        int lineNumber = 0;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;

            if (!string.IsNullOrWhiteSpace(line))
            {
                return (line, lineNumber);
            }
        }

        return (null, lineNumber);
    }

    /// <summary>
    /// Turkish-locale Excel exports are semicolon delimited. Delimiter
    /// candidates inside quoted fields don't count, or a quoted header cell
    /// with commas in its text could outvote a real semicolon delimiter.
    /// </summary>
    private static char DetectDelimiter(string headerLine)
    {
        int commas = 0;
        int semicolons = 0;
        bool inQuotes = false;

        for (int i = 0; i < headerLine.Length; i++)
        {
            char c = headerLine[i];

            if (c == '"')
            {
                if (inQuotes && i + 1 < headerLine.Length && headerLine[i + 1] == '"')
                {
                    // A doubled quote inside a quoted region is one escaped
                    // literal quote character, not a close-then-reopen —
                    // mirrors SplitLine's own doubled-quote handling.
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (!inQuotes && c == ',')
            {
                commas++;
            }
            else if (!inQuotes && c == ';')
            {
                semicolons++;
            }
        }

        return semicolons > commas ? ';' : ',';
    }

    private static List<string> SplitLine(string line, char delimiter)
    {
        List<string> fields = [];
        StringBuilder current = new();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"' && current.Length == 0)
            {
                // A quote only opens a quoted field at the field's start (matching
                // Excel). A quote appearing after other characters have already
                // accumulated — e.g. an inch mark in free text — is a literal
                // character, not a delimiter escape.
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
