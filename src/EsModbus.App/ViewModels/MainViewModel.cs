using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.App.Views;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Time;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.App.ViewModels;

public sealed class DeviceNode(string id, string displayName, byte slaveId)
{
    public string Id { get; } = id;

    public string DisplayName { get; } = displayName;

    public byte SlaveId { get; } = slaveId;
}

public sealed partial class ChannelNode(string id) : ObservableObject
{
    [ObservableProperty]
    private ChannelState state = ChannelState.Stopped;

    public string Id { get; } = id;

    public ObservableCollection<DeviceNode> Devices { get; } = [];
}

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>
    /// Redraw cadence for the Trend tab. A ScottPlot redraw at the timer's own
    /// 10 Hz tick would fight the render thread for nothing a person can
    /// actually perceive; once a second is plenty for a live trend.
    /// </summary>
    private static readonly TimeSpan TrendRenderInterval = TimeSpan.FromSeconds(1);

    private readonly AppServices services;
    private readonly Func<ConfirmWriteViewModel, bool?> confirmWrite;
    private readonly Dictionary<TagKey, ObservableTag> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private DateTimeOffset lastTrendRender = DateTimeOffset.MinValue;

    /// <summary>
    /// Captured on the UI thread at construction. Resolving Dispatcher.CurrentDispatcher
    /// inside a worker-thread callback would return that worker's dispatcher, so the
    /// marshal would silently do nothing and the UI update would throw.
    /// </summary>
    private readonly Dispatcher uiDispatcher = Dispatcher.CurrentDispatcher;

    [ObservableProperty]
    private string? selectedWorkspaceName;

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private string? statusMessage;

    /// <summary>
    /// <paramref name="confirmWrite"/> is injected so the write path stays
    /// testable and this class keeps no direct dependency on a Window.
    /// </summary>
    public MainViewModel(
        AppServices services,
        Func<ConfirmWriteViewModel, bool?>? confirmWrite = null)
    {
        this.services = services;
        this.confirmWrite = confirmWrite ?? ShowConfirmWriteWindow;
        Burst = new BurstViewModel(() => services.Engine);

        foreach (string name in services.Workspaces.ListNames())
        {
            WorkspaceNames.Add(name);
        }

        SelectedWorkspaceName = services.Settings.Load().LastWorkspaceName;

        timer.Tick += (_, _) =>
        {
            services.Engine?.PumpNotifications();

            if (services.Engine is not null)
            {
                Health.Refresh(services.Engine.Channels);
            }

            // Spec S7 calls this "live" trending: MainWindow used to redraw the
            // chart only from the tag combo box's SelectionChanged, so it
            // rendered once at selection and then froze until the user picked a
            // tag again. Firing here too, throttled to roughly once a second,
            // keeps it live without asking ScottPlot to redraw at this timer's
            // full 10 Hz. Skipped entirely with nothing selected, so an idle
            // Trend tab costs nothing.
            DateTimeOffset nowUtc = services.Clock.UtcNow;

            // A burst is the point of looking at live data, so it redraws on every
            // tick (10 Hz), not throttled like the trend.
            if (Burst.IsActive)
            {
                BurstRefreshRequested?.Invoke(this, EventArgs.Empty);
            }

            if (Trend?.SelectedTag is not null && nowUtc - lastTrendRender >= TrendRenderInterval)
            {
                lastTrendRender = nowUtc;
                TrendRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        };

        TagsView = CollectionViewSource.GetDefaultView(Tags);
        TagsView.Filter = item => item is ObservableTag row && MatchesFilter(row);

        Log.Written += (_, entry) =>
            uiDispatcher.BeginInvoke(() =>
            {
                LogEntries.Add(entry);

                while (LogEntries.Count > 2000)
                {
                    LogEntries.RemoveAt(0);
                }
            });
    }

    /// <summary>
    /// Raised on the UI thread by the polling timer, throttled to about once a
    /// second, whenever the Trend tab has something selected worth redrawing.
    /// MainWindow owns the actual <c>WpfPlot</c> control (WPF stays out of this
    /// ViewModel by design, matching how <see cref="MainWindow.OnTrendTagChanged"/>
    /// already calls <see cref="TrendViewModel.RenderInto"/> from the view side).
    /// </summary>
    public event EventHandler? TrendRefreshRequested;

    public ObservableCollection<string> WorkspaceNames { get; } = [];

    public ObservableCollection<ChannelNode> Channels { get; } = [];

    public ObservableCollection<ObservableTag> Tags { get; } = [];

    /// <summary>
    /// What the Live Values grid binds to: <see cref="Tags"/> narrowed by the tree
    /// selection and the search box. A view, so rows are never rebuilt to filter
    /// and polling updates keep flowing into hidden rows.
    /// </summary>
    public ICollectionView TagsView { get; }

    /// <summary>A <see cref="ChannelNode"/>, a <see cref="DeviceNode"/>, or null for everything.</summary>
    [ObservableProperty]
    private object? selectedNode;

    [ObservableProperty]
    private string tagSearch = string.Empty;

    partial void OnSelectedNodeChanged(object? value) => TagsView.Refresh();

    partial void OnTagSearchChanged(string value) => TagsView.Refresh();

    private bool MatchesFilter(ObservableTag row)
    {
        bool deviceMatches = SelectedNode switch
        {
            DeviceNode device => string.Equals(
                device.Id, row.Key.DeviceInstanceId, StringComparison.OrdinalIgnoreCase),
            ChannelNode channel => channel.Devices.Any(device => string.Equals(
                device.Id, row.Key.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)),
            _ => true,
        };

        string search = TagSearch?.Trim() ?? string.Empty;

        // The device name too, so "Board 2" narrows the grid as the tree does.
        return deviceMatches
            && (search.Length == 0
                || row.TagName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.DeviceName.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    public LogSink Log { get; } = new(2000, new SystemClock());

    public ObservableCollection<LogEntry> LogEntries { get; } = [];

    public TrendViewModel? Trend { get; private set; }

    public ChannelHealthViewModel Health { get; } = new();

    public BurstViewModel Burst { get; }

    /// <summary>Raised by the polling timer while the Burst tab is on screen; MainWindow redraws its plot.</summary>
    public event EventHandler? BurstRefreshRequested;

    [RelayCommand]
    public void OpenWorkspace()
    {
        if (SelectedWorkspaceName is null)
        {
            return;
        }

        Stop();
        Burst.Suspend();

        bool opened = services.OpenWorkspace(SelectedWorkspaceName);

        // Every warning - a corrupt profile file, a duplicate profile id, or (when
        // opening failed outright) the single reason why - must be visible
        // somewhere the technician will actually see it, not just recorded and
        // dropped. The Log tab is that place; StatusMessage below points at it.
        foreach (string warning in services.LastOpenWarnings)
        {
            Log.Write(LogLevel.Warning, "Startup", warning);
        }

        if (!opened)
        {
            // Leave nothing from a previous, successfully-opened workspace on
            // screen behind a failed re-open attempt.
            Channels.Clear();
            Tags.Clear();
            rows.Clear();
            Health.Reset();
            Trend = null;
            OnPropertyChanged(nameof(Trend));

            StatusMessage = services.LastOpenWarnings.Count > 0
                ? services.LastOpenWarnings[^1]
                : $"Could not open workspace '{SelectedWorkspaceName}'.";
            return;
        }

        BuildTree();
        BuildRows();

        // Trend is replaced wholesale below, so its tag list resets naturally.
        // Health is a single long-lived instance with no equivalent replacement,
        // so a stale channel from the previous workspace would otherwise linger
        // in the grid forever alongside the new one.
        Health.Reset();

        Trend = new TrendViewModel(services.Engine!.Trend);

        foreach (TagKey key in rows.Keys)
        {
            Trend.AvailableTags.Add(key);
        }

        OnPropertyChanged(nameof(Trend));

        TagKey? burstTag = Burst.SelectedTag;
        Burst.AvailableTags.Clear();
        Burst.Definitions.Clear();

        foreach ((TagKey key, ObservableTag row) in rows)
        {
            Burst.AvailableTags.Add(key);
            Burst.Definitions[key] = row.Definition;
        }

        // Same tag again if it still exists; Apply restarts the burst on the new engine.
        Burst.SelectedTag = burstTag is TagKey previous && rows.ContainsKey(previous) ? previous : null;
        Burst.Apply();

        services.Engine!.TagsChanged += OnTagsChanged;
        services.Engine.WriteCompleted += OnWriteCompleted;

        foreach (ChannelHandle handle in services.Engine.Channels)
        {
            ChannelNode node = Channels.First(c => c.Id == handle.Id);

            // BeginInvoke, not Invoke: Invoke would block the polling thread until
            // the UI thread drains its queue.
            handle.Worker.StateChanged += (_, e) =>
            {
                // Log from the worker thread: LogSink is thread-safe, and its Written
                // handler does the marshalling once, in one place.
                Log.Write(
                    e.State == ChannelState.Disconnected ? LogLevel.Error : LogLevel.Info,
                    handle.Id,
                    e.Reason ?? e.State.ToString());

                uiDispatcher.BeginInvoke(() => node.State = e.State);
            };
        }

        StatusMessage = services.LastOpenWarnings.Count > 0
            ? $"Opened '{SelectedWorkspaceName}' with {services.LastOpenWarnings.Count} warning(s) - see Log."
            : $"Opened '{SelectedWorkspaceName}'.";
    }

    [RelayCommand]
    public void Start()
    {
        if (services.Engine is null)
        {
            return;
        }

        services.Engine.Start();
        timer.Start();
        IsRunning = true;

        // The status bar is the line a technician actually glances at. Leaving it
        // on "Opened 'demo'." after Start says nothing about whether the engine is
        // running, which is the one thing they pressed the button to find out.
        StatusMessage = $"Polling {services.Engine.Channels.Count} channel(s).";
    }

    [RelayCommand]
    public void Stop()
    {
        timer.Stop();

        if (services.Engine is not null)
        {
            services.Engine.Stop();
            StatusMessage = "Stopped.";
        }

        IsRunning = false;
    }

    [RelayCommand]
    public void OpenProfileEditor() =>
        new Views.ProfileEditorWindow { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();

    /// <summary>
    /// Stop, reopen from disk, and start again if it was running. Shared by the
    /// workspace editor and the slave address move, so a saved change always takes
    /// effect the same way.
    /// </summary>
    public void ReloadCurrentWorkspace()
    {
        string? name = services.CurrentWorkspace?.Name;

        if (name is null)
        {
            return;
        }

        bool wasRunning = IsRunning;
        SelectedNode = null;
        SelectedWorkspaceName = name;
        OpenWorkspace();

        if (services.CurrentWorkspace is null)
        {
            // OpenWorkspace has already put its reason in the status bar.
            return;
        }

        if (wasRunning)
        {
            Start();
        }

        StatusMessage = $"Reloaded '{name}'.";
    }

    [RelayCommand]
    public void OpenWorkspaceEditor()
    {
        var window = new Views.WorkspaceEditorWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };

        window.ShowDialog();

        WorkspaceNames.Clear();

        foreach (string name in services.Workspaces.ListNames())
        {
            WorkspaceNames.Add(name);
        }

        if (services.CurrentWorkspace is Workspace running
            && window.ViewModel.SavedNames.Contains(running.Name))
        {
            ReloadCurrentWorkspace();
        }
    }

    [RelayCommand]
    public void OpenDeviceFinder() =>
        new Views.DeviceFinderWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();

    [RelayCommand]
    public void OpenSettings() =>
        new Views.SettingsWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();

    [RelayCommand]
    public void ExportWideCsv()
    {
        if (services.Engine is null || services.CurrentWorkspace is null)
        {
            return;
        }

        string path = Path.Combine(
            services.Root,
            "exports",
            $"{services.CurrentWorkspace.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

        WideCsvExporter.Export(
            path, services.Engine.Cache, rows.Keys, services.Clock.UtcNow);
    }

    private void BuildTree()
    {
        Channels.Clear();

        foreach (ChannelConfig config in services.CurrentWorkspace!.Channels)
        {
            var node = new ChannelNode(config.Id);

            foreach (DeviceInstance device in config.Devices)
            {
                node.Devices.Add(new DeviceNode(device.Id, device.DisplayName, device.SlaveId));
            }

            Channels.Add(node);
        }
    }

    private void BuildRows()
    {
        Tags.Clear();
        rows.Clear();

        // Reuses services.CurrentProfiles (already indexed case-insensitively by id
        // when the workspace was opened) instead of loading profiles from disk a
        // second time: the second load used to run its own separate
        // ToDictionary(p => p.Id) with no duplicate guard and no case-insensitivity,
        // so a device naming profile id 'Acme-Meter' against a profile actually
        // saved as 'acme-meter' passed the engine's lookup but still silently
        // vanished from this grid, and a copied profile file threw here even after
        // OpenWorkspace had already been made to tolerate it.
        foreach (ChannelConfig config in services.CurrentWorkspace!.Channels)
        {
            foreach (DeviceInstance device in config.Devices.Where(d => d.Enabled))
            {
                if (!services.CurrentProfiles.TryGetValue(device.ProfileId, out DeviceProfile? profile))
                {
                    continue;
                }

                foreach (TagDefinition tag in profile.Tags)
                {
                    var key = new TagKey(device.Id, tag.Name);
                    var row = new ObservableTag(key, device.DisplayName, tag);
                    rows[key] = row;
                    Tags.Add(row);
                }
            }
        }
    }

    /// <summary>
    /// Parse, gate, confirm, send. Every failure is a status-bar message; nothing
    /// here throws into the UI.
    /// </summary>
    [RelayCommand]
    private void CommitWrite(ObservableTag? row)
    {
        if (row is null || services.Engine is null)
        {
            return;
        }

        string typed = row.EditValue?.Trim() ?? string.Empty;

        if (typed.Length == 0)
        {
            return;
        }

        // An enum label first, so "even" or "reset" can be typed. Otherwise
        // CurrentCulture: the operator typed this, on their own keyboard, and a
        // Turkish decimal comma must parse.
        double value;

        if (ObservableTag.ParseLabel(row.Definition, typed) is double labelled)
        {
            value = labelled;
        }
        else if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        {
            StatusMessage = $"'{typed}' is not a number.";
            return;
        }

        // Routed through the engine rather than calling WritePolicy directly, so a
        // value refused here still lands in the audit trail. ChannelWorker runs the
        // same check again before building the frame; this one exists to explain
        // the problem before a dialog appears.
        WriteCheck check = services.Engine.CheckWrite(row.Key.DeviceInstanceId, row.Definition, value);

        if (!check.Allowed)
        {
            StatusMessage = check.Reason ?? "Write refused.";
            Log.Write(LogLevel.Warning, row.DeviceName, $"Write refused: {check.Reason}");
            return;
        }

        string raw;

        try
        {
            raw = TagValueEncoder.Encode(row.Definition, value).RawDisplay;
        }
        catch (ArgumentOutOfRangeException exception)
        {
            StatusMessage = exception.Message;
            return;
        }

        string note = string.Empty;

        if (row.Definition.Role == TagRole.SlaveAddress
            && FindDevice(row.Key.DeviceInstanceId) is DeviceInstance moving
            && moving.SlaveId != value)
        {
            note = $"{row.DeviceName} will move from address {moving.SlaveId} to " +
                $"{value.ToString("0", CultureInfo.InvariantCulture)}. " +
                "The workspace will be updated to follow it.";
        }
        else if (row.Definition.Role == TagRole.FactoryReset
            && FindDevice(row.Key.DeviceInstanceId) is DeviceInstance resetting
            && FactoryAddress(resetting) is byte factoryAddress)
        {
            note = $"{row.DeviceName} returns to its factory settings" +
                (resetting.SlaveId == factoryAddress
                    ? $" and stays at address {factoryAddress}."
                    : $" and moves from address {resetting.SlaveId} to {factoryAddress}; " +
                      "the workspace will be updated to follow it.") +
                " Its line settings return to the factory defaults too: if this channel " +
                "runs other settings, it will stop answering here.";
        }

        var confirm = new ConfirmWriteViewModel(
            row.DeviceName,
            row.TagName,
            row.Unit,
            row.DisplayValue,
            ObservableTag.Format(row.Definition, value),
            raw,
            note);

        // Shown on EVERY write. There is no "do not ask again": a write to a live
        // device always costs one deliberate second action.
        if (confirmWrite(confirm) != true)
        {
            StatusMessage = "Write cancelled.";
            return;
        }

        WriteCheck queued = services.Engine.Write(row.Key.DeviceInstanceId, row.Definition, value);

        StatusMessage = queued.Allowed
            ? $"Write queued: {row.TagName} = {raw}."
            : queued.Reason ?? "Write refused.";

        if (!queued.Allowed)
        {
            Log.Write(LogLevel.Warning, row.DeviceName, $"Write refused: {queued.Reason}");
        }
    }

    /// <summary>
    /// Closes the loop the operator is waiting on. Without this the status bar
    /// still reads "Write queued" long after the write failed, and a write that
    /// never landed looks exactly like one that did.
    /// </summary>
    private void OnWriteCompleted(object? sender, WriteCompletedEventArgs e)
    {
        // Logged from the worker thread: LogSink is thread-safe and marshals once,
        // in one place. Only the status bar needs the UI thread.
        string detail = e.Outcome switch
        {
            WriteOutcome.Written when e.ReadBackValue.Length == 0 =>
                $"{e.TagName} = {e.SentValue} sent but not confirmed ({e.Reason}).",
            WriteOutcome.Written when e.ReadBackValue != e.SentValue =>
                $"{e.TagName} = {e.SentValue} sent, device now reads {e.ReadBackValue}.",
            WriteOutcome.Written => $"{e.TagName} = {e.ReadBackValue} confirmed.",
            WriteOutcome.Rejected => $"{e.TagName} refused: {e.Reason}",
            _ => $"{e.TagName} write failed: {e.Reason}",
        };

        Log.Write(
            e.Outcome == WriteOutcome.Written ? LogLevel.Info : LogLevel.Warning,
            e.DeviceInstanceId,
            detail);

        uiDispatcher.BeginInvoke(() =>
        {
            StatusMessage = detail;
            FollowAddressWrite(e);
        });
    }

    /// <summary>The device a slave address write moved, until it answers or the wait runs out.</summary>
    private (string DeviceId, string DisplayName, byte Address)? pendingMove;

    private DispatcherTimer? moveTimer;

    /// <summary>How long a moved device has to answer at its new address before the operator is told it did not.</summary>
    private static readonly TimeSpan MoveAnswerWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// UI thread. An acknowledged slave address write moves the device in the
    /// workspace, saves it and reloads, then waits for the device to answer at the
    /// new address. A failed one changes nothing, because a lost acknowledgement
    /// looks the same as a write that never arrived.
    /// </summary>
    private void FollowAddressWrite(WriteCompletedEventArgs e)
    {
        bool movesDevice =
            rows.TryGetValue(new TagKey(e.DeviceInstanceId, e.TagName), out ObservableTag? row)
            && row.Definition.Role is TagRole.SlaveAddress or TagRole.FactoryReset;

        if (!movesDevice || services.CurrentWorkspace is not Workspace workspace)
        {
            return;
        }

        if (e.Outcome == WriteOutcome.Failed)
        {
            StatusMessage =
                $"{e.TagName} write failed; the device may or may not have moved - use Find Devices.";
            return;
        }

        // Where the device went: the value sent for an address write, the
        // profile's factory address for a reset.
        byte? target = e.Outcome != WriteOutcome.Written
            ? null
            : e.Reason == SlaveAddressPolicy.MovedReason
                && byte.TryParse(e.SentValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte sent)
                ? sent
                : e.Reason == SlaveAddressPolicy.FactoryResetReason
                    && FindDevice(e.DeviceInstanceId) is DeviceInstance reset
                    ? FactoryAddress(reset)
                    : null;

        if (target is not byte address
            || !WorkspaceMoves.MoveDevice(workspace, e.DeviceInstanceId, address))
        {
            return;
        }

        services.Workspaces.Save(workspace);
        ReloadCurrentWorkspace();

        pendingMove = (e.DeviceInstanceId, row!.DeviceName, address);
        StatusMessage = $"{row.DeviceName} moved to address {address}; waiting for it to answer…";

        moveTimer?.Stop();
        moveTimer = new DispatcherTimer { Interval = MoveAnswerWait };
        moveTimer.Tick += (_, _) =>
        {
            moveTimer?.Stop();

            if (pendingMove is { } move)
            {
                pendingMove = null;
                StatusMessage =
                    $"{move.DisplayName} does not answer at address {move.Address} - use Find Devices.";
            }
        };
        moveTimer.Start();
    }

    /// <summary>Where a factory reset sends the device: its profile's factory default address.</summary>
    private byte? FactoryAddress(DeviceInstance device) =>
        services.CurrentProfiles.TryGetValue(device.ProfileId, out DeviceProfile? profile)
            ? profile.Discovery?.FactoryDefaultAddress
            : null;

    private DeviceInstance? FindDevice(string deviceInstanceId) =>
        services.CurrentWorkspace?.Channels
            .SelectMany(channel => channel.Devices)
            .FirstOrDefault(device => string.Equals(
                device.Id, deviceInstanceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// One click on a Bool tag's button. Writes the opposite of what the device
    /// last reported, with no confirmation dialog (decided 2026-12-01: switching an
    /// output is harmless and undone by the next click). Every other write still
    /// goes through <see cref="CommitWrite"/> and its dialog.
    /// </summary>
    [RelayCommand]
    private void Toggle(ObservableTag? row)
    {
        if (row is null || !row.CanToggle || services.Engine is null)
        {
            return;
        }

        ChannelNode? channel = Channels.FirstOrDefault(node => node.Devices.Any(device =>
            string.Equals(device.Id, row.Key.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)));

        if (channel is null || channel.State != ChannelState.Connected)
        {
            // Never queued: a write held for a channel that is not running would
            // land whenever it next connects, long after the click.
            StatusMessage = $"{row.TagName} not written: the channel is not connected.";
            return;
        }

        double target = row.IsOn ? 0 : 1;

        WriteCheck queued = services.Engine.Write(row.Key.DeviceInstanceId, row.Definition, target);

        StatusMessage = queued.Allowed
            ? $"Write queued: {row.TagName} = {target.ToString("0", CultureInfo.InvariantCulture)}."
            : queued.Reason ?? "Write refused.";

        if (!queued.Allowed)
        {
            Log.Write(LogLevel.Warning, row.DeviceName, $"Write refused: {queued.Reason}");
        }
    }

    private static bool? ShowConfirmWriteWindow(ConfirmWriteViewModel viewModel) =>
        new ConfirmWriteWindow(viewModel)
        {
            Owner = Application.Current?.MainWindow,
        }.ShowDialog();

    private void OnTagsChanged(object? sender, TagChangedEventArgs e)
    {
        // Only the rows in this batch are touched; the grid is never rebuilt.
        foreach (TagKey key in e.Keys)
        {
            if (rows.TryGetValue(key, out ObservableTag? row)
                && services.Engine!.Cache.TryGet(key, out TagSample sample))
            {
                row.Refresh(sample);

                if (pendingMove is { } move
                    && sample.Quality == TagQuality.Good
                    && string.Equals(key.DeviceInstanceId, move.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    pendingMove = null;
                    moveTimer?.Stop();
                    StatusMessage = $"{move.DisplayName} now answers at address {move.Address}.";
                }
            }
        }
    }
}
