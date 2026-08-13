using EsModbus.Core.Audit;
using EsModbus.Core.Discovery;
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
        FinderOptions = new FinderOptionsStore(Root);
        Clock = new SystemClock();
    }

    public string Root { get; }

    public IClock Clock { get; }

    public AppSettingsStore Settings { get; }

    public ProfileStore Profiles { get; }

    public WorkspaceStore Workspaces { get; }

    /// <summary>The Device Finder's saved axes and timings.</summary>
    public FinderOptionsStore FinderOptions { get; }

    public Workspace? CurrentWorkspace { get; private set; }

    public EngineHost? Engine { get; private set; }

    /// <summary>
    /// The exact profile set <see cref="Engine"/> was built from, keyed
    /// case-insensitively by id (see <see cref="IndexProfilesById"/>). Exposed so
    /// callers such as the Live Values grid build rows from the same lookup the
    /// engine polls against, rather than loading profiles from disk a second time
    /// - which would otherwise pointlessly re-run file I/O on every workspace open
    /// and, if that second load's errors were ever reported too, could double-log
    /// the same corrupt file.
    /// </summary>
    public IReadOnlyDictionary<string, DeviceProfile> CurrentProfiles { get; private set; } =
        new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Problems noticed while opening the workspace that did not prevent it from
    /// opening (a corrupt profile file, a duplicate profile id) - or, if opening
    /// failed outright, the single reason why. Never thrown; the caller decides how
    /// loudly to surface these (Log tab, status bar, ...). Spec &#167;6 requires a bad
    /// file to fail loudly with its path while the application keeps running, not
    /// silently drop a device or take down the whole process.
    /// </summary>
    public IReadOnlyList<string> LastOpenWarnings { get; private set; } = [];

    public event EventHandler? WorkspaceChanged;

    /// <summary>
    /// Opens a workspace. Returns false, with the workspace left closed
    /// (<see cref="CurrentWorkspace"/>/<see cref="Engine"/> null) and the reason in
    /// <see cref="LastOpenWarnings"/>, rather than throwing: a corrupt workspace or
    /// profile file, a profile referenced with a slightly different case, or a
    /// misconfigured channel (a zero baud rate, a zero register limit) must not
    /// prevent the application window from ever appearing on an unattended
    /// auto-login panel PC.
    /// </summary>
    public bool OpenWorkspace(string name)
    {
        CloseWorkspace();

        List<string> warnings = [];

        try
        {
            AppSettings settings = Settings.Load();
            Workspace workspace = Workspaces.Load(name);
            Dictionary<string, DeviceProfile> profiles = IndexProfilesById(Profiles.LoadAll(), warnings);

            foreach (StoreLoadException error in Profiles.LastErrors)
            {
                warnings.Add($"Could not load profile '{error.Path}': {error.Message}");
            }

            var historian = new CsvHistorian(
                StorageLocations.LogsDirectory(Root),
                workspace.Name,
                Clock,
                new CsvHistorianOptions
                {
                    Deadband = settings.HistorianDeadband,
                    HeartbeatInterval = TimeSpan.FromMinutes(settings.HeartbeatMinutes),
                });

            // Its own directory, never mixed with readings, and never pruned.
            var auditLog = new CsvAuditLog(StorageLocations.AuditDirectory(Root), Clock);

            var engine = new EngineHost(
                workspace,
                profiles,
                historian,
                Clock,
                new EngineHostOptions
                {
                    TrendWindow = TimeSpan.FromMinutes(settings.TrendWindowMinutes),
                    StaleAfter = TimeSpan.FromSeconds(settings.StaleAfterSeconds),
                },
                transportFactory: null,
                auditLog: auditLog);

            CurrentWorkspace = workspace;
            CurrentProfiles = profiles;
            Engine = engine;

            settings.LastWorkspaceName = name;
            Settings.Save(settings);

            LastOpenWarnings = warnings;
            WorkspaceChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception exception)
        {
            // Every known throwing path funnels here: StoreLoadException from a
            // corrupt workspace or profile JSON, InvalidOperationException from a
            // poll group whose tags exceed MaxRegistersPerRequest, or
            // InvalidOperationException from a zero/negative BaudRate. None of them
            // may reach the caller - see the class remarks above.
            CurrentWorkspace = null;
            CurrentProfiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
            Engine = null;

            warnings.Add($"Could not open workspace '{name}': {exception.Message}");
            LastOpenWarnings = warnings;
            WorkspaceChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    /// <summary>
    /// Indexes profiles by id, OrdinalIgnoreCase (matching the domain-wide
    /// name-equality rule - see CLAUDE.md), guarding against a duplicate id rather
    /// than letting <c>ToDictionary</c> throw. Two profile files sharing an id is a
    /// real, expected failure mode: the README documents profiles as shareable
    /// files, and copying one (e.g. "demo.json" to "demo-backup.json") produces
    /// exactly this without editing a single field.
    /// </summary>
    private static Dictionary<string, DeviceProfile> IndexProfilesById(
        IReadOnlyList<DeviceProfile> profiles, List<string> warnings)
    {
        var byId = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceProfile profile in profiles)
        {
            if (!byId.TryAdd(profile.Id, profile))
            {
                warnings.Add($"Duplicate profile id '{profile.Id}': one file was ignored.");
            }
        }

        return byId;
    }

    public void CloseWorkspace()
    {
        Engine?.Dispose();
        Engine = null;
        CurrentWorkspace = null;
        CurrentProfiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => CloseWorkspace();
}
