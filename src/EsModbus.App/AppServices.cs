using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Storage;
using EsModbus.Core.Time;
using EsModbus.Core.Workspaces;

namespace EsModbus.App;

/// <summary>Single composition root. Everything the views need hangs off this.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(string? root = null)
    {
        Root = root ?? StorageLocations.DefaultRoot;
        Settings = new AppSettingsStore(Root);
        Profiles = new ProfileStore(StorageLocations.ProfilesDirectory(Root));
        Workspaces = new WorkspaceStore(StorageLocations.WorkspacesDirectory(Root));
        Clock = new SystemClock();
    }

    public string Root { get; }

    public IClock Clock { get; }

    public AppSettingsStore Settings { get; }

    public ProfileStore Profiles { get; }

    public WorkspaceStore Workspaces { get; }

    public Workspace? CurrentWorkspace { get; private set; }

    public EngineHost? Engine { get; private set; }

    public event EventHandler? WorkspaceChanged;

    public void OpenWorkspace(string name)
    {
        CloseWorkspace();

        AppSettings settings = Settings.Load();
        Workspace workspace = Workspaces.Load(name);

        Dictionary<string, DeviceProfile> profiles =
            Profiles.LoadAll().ToDictionary(profile => profile.Id);

        var historian = new CsvHistorian(
            StorageLocations.LogsDirectory(Root),
            workspace.Name,
            Clock,
            new CsvHistorianOptions
            {
                Deadband = settings.HistorianDeadband,
                HeartbeatInterval = TimeSpan.FromMinutes(settings.HeartbeatMinutes),
            });

        CurrentWorkspace = workspace;
        Engine = new EngineHost(
            workspace,
            profiles,
            historian,
            Clock,
            new EngineHostOptions
            {
                TrendWindow = TimeSpan.FromMinutes(settings.TrendWindowMinutes),
                StaleAfter = TimeSpan.FromSeconds(settings.StaleAfterSeconds),
            });

        settings.LastWorkspaceName = name;
        Settings.Save(settings);

        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CloseWorkspace()
    {
        Engine?.Dispose();
        Engine = null;
        CurrentWorkspace = null;
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => CloseWorkspace();
}
