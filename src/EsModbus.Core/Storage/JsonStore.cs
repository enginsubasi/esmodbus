using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsModbus.Core.Storage;

/// <summary>Raised when a persisted file exists but cannot be read or parsed.</summary>
public sealed class StoreLoadException(string path, Exception inner)
    : Exception($"Could not load '{path}': {inner.Message}", inner)
{
    public string Path { get; } = path;
}

public static class JsonStore
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Write<T>(string path, T value)
    {
        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write to a sibling first so a crash mid-write cannot destroy a good file.
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
        File.Move(temporary, path, overwrite: true);
    }

    public static T Read<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException("File parsed to null.");
        }
        catch (Exception exception) when (exception is not StoreLoadException)
        {
            throw new StoreLoadException(path, exception);
        }
    }
}
