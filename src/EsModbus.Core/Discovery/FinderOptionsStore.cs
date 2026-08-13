using EsModbus.Core.Storage;

namespace EsModbus.Core.Discovery;

/// <summary>
/// The finder's defaults, in <c>%AppData%\EsModbus\finder.json</c> alongside the
/// rest of the application's settings, through the same write-to-temp-and-move
/// contract. Scan results are session state and are never persisted: a user who
/// wants a record exports the result list, and growing a second historian for scans
/// is not warranted.
/// </summary>
public sealed class FinderOptionsStore(string root)
{
    private string Path => System.IO.Path.Combine(root, "finder.json");

    /// <summary>A corrupt file must never prevent the window from opening.</summary>
    public FinderOptions Load()
    {
        if (!File.Exists(Path))
        {
            return new FinderOptions();
        }

        try
        {
            return JsonStore.Read<FinderOptions>(Path);
        }
        catch (StoreLoadException)
        {
            return new FinderOptions();
        }
    }

    public void Save(FinderOptions options) => JsonStore.Write(Path, options);
}
