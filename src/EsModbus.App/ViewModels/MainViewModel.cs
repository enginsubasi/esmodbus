using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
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

            if (Trend?.SelectedTag is not null && nowUtc - lastTrendRender >= TrendRenderInterval)
            {
                lastTrendRender = nowUtc;
                TrendRefreshRequested?.Invoke(this, EventArgs.Empty);
            }
        };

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

    public LogSink Log { get; } = new(2000, new SystemClock());

    public ObservableCollection<LogEntry> LogEntries { get; } = [];

    public TrendViewModel? Trend { get; private set; }

    public ChannelHealthViewModel Health { get; } = new();

    [RelayCommand]
    public void OpenWorkspace()
    {
        if (SelectedWorkspaceName is null)
        {
            return;
        }

        Stop();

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

    [RelayCommand]
    public void OpenWorkspaceEditor()
    {
        new Views.WorkspaceEditorWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();

        WorkspaceNames.Clear();

        foreach (string name in services.Workspaces.ListNames())
        {
            WorkspaceNames.Add(name);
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

        // CurrentCulture: the operator typed this, on their own keyboard, and a
        // Turkish decimal comma must parse.
        if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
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

        var confirm = new ConfirmWriteViewModel(
            row.DeviceName,
            row.TagName,
            row.Unit,
            row.DisplayValue,
            value.ToString("0.###", CultureInfo.CurrentCulture),
            raw);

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

        uiDispatcher.BeginInvoke(() => StatusMessage = detail);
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
            }
        }
    }
}
