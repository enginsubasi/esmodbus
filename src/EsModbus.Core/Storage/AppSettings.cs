namespace EsModbus.Core.Storage;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    public string? LastWorkspaceName { get; set; }

    public bool StartWithWindows { get; set; }

    public bool ConnectOnStartup { get; set; } = true;

    public int TrendWindowMinutes { get; set; } = 60;

    public int StaleAfterSeconds { get; set; } = 30;

    public double HistorianDeadband { get; set; }

    public int HeartbeatMinutes { get; set; } = 5;
}

public sealed class AppSettingsStore(string root)
{
    private string Path => System.IO.Path.Combine(root, "settings.json");

    /// <summary>A corrupt settings file must never prevent the application from starting.</summary>
    public AppSettings Load()
    {
        if (!File.Exists(Path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonStore.Read<AppSettings>(Path);
        }
        catch (StoreLoadException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings) => JsonStore.Write(Path, settings);
}
