using System.Collections.ObjectModel;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Workspaces;

namespace EsModbus.App.ViewModels;

public sealed partial class WorkspaceEditorViewModel : ObservableObject
{
    private readonly WorkspaceStore store;
    private readonly ProfileStore profiles;

    /// <summary>
    /// The name the open workspace was loaded under, so Save can tell an ordinary
    /// re-save from a rename onto a name someone else already owns. Null for a
    /// workspace that has never been saved.
    /// </summary>
    private string? loadedName;

    [ObservableProperty]
    private Workspace? current;

    [ObservableProperty]
    private ChannelConfig? selectedChannel;

    [ObservableProperty]
    private DeviceInstance? selectedDevice;

    [ObservableProperty]
    private string? selectedWorkspaceName;

    [ObservableProperty]
    private string? statusMessage;

    public WorkspaceEditorViewModel(WorkspaceStore store, ProfileStore profiles)
    {
        this.store = store;
        this.profiles = profiles;

        foreach (string name in store.ListNames())
        {
            WorkspaceNames.Add(name);
        }

        foreach (DeviceProfile profile in profiles.LoadAll())
        {
            ProfileIds.Add(profile.Id);
        }

        // Every failed file must be reported, not just silently dropped from the
        // Profile dropdown: matches ProfileEditorViewModel.Reload, which already
        // does this for the same LoadAll() call on the same store - this
        // constructor was the one call site that read the profiles but never
        // checked LastErrors.
        if (profiles.LastErrors.Count > 0)
        {
            StatusMessage = string.Join(
                "; ", profiles.LastErrors.Select(error => $"Could not load {error.Path}."));
        }

        RefreshPorts();
    }

    public ObservableCollection<string> WorkspaceNames { get; } = [];

    public ObservableCollection<ChannelConfig> Channels { get; } = [];

    public ObservableCollection<DeviceInstance> Devices { get; } = [];

    private readonly HashSet<string> savedNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every workspace this editor saved while it was open. The main window reads it
    /// after the editor closes, to reload the running workspace when it was one of
    /// them - a save is otherwise invisible to the engine until a manual reopen.
    /// </summary>
    public IReadOnlyCollection<string> SavedNames => savedNames;

    public ObservableCollection<string> ProfileIds { get; } = [];

    public ObservableCollection<string> AvailablePorts { get; } = [];

    /// <summary>
    /// Writes the flat <see cref="Devices"/> collection back into the channel being
    /// navigated away from, before <see cref="OnSelectedChannelChanged"/> clears and
    /// repopulates it for the incoming channel. Without this, any Add or Remove on a
    /// channel's devices is silently discarded the moment the user selects a
    /// different channel (property edits to existing devices survive by shared
    /// reference, but the Add/Remove itself was never written into the old channel's
    /// own <see cref="ChannelConfig.Devices"/> list) - data loss in the ordinary
    /// multi-channel workflow this editor exists to support.
    /// </summary>
    partial void OnSelectedChannelChanging(ChannelConfig? oldValue, ChannelConfig? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Devices = [.. Devices];
        }
    }

    partial void OnSelectedChannelChanged(ChannelConfig? value)
    {
        Devices.Clear();

        if (value is null)
        {
            return;
        }

        foreach (DeviceInstance device in value.Devices)
        {
            Devices.Add(device);
        }
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        AvailablePorts.Clear();

        foreach (string port in SerialPort.GetPortNames().OrderBy(name => name))
        {
            AvailablePorts.Add(port);
        }
    }

    [RelayCommand]
    public void NewWorkspace()
    {
        Current = new Workspace { Name = $"workspace-{DateTime.Now:yyyyMMdd-HHmm}" };
        loadedName = null;
        Channels.Clear();
        Devices.Clear();
        StatusMessage = "New workspace created. Add a channel, then Save.";
    }

    [RelayCommand]
    public void Open()
    {
        if (SelectedWorkspaceName is null)
        {
            return;
        }

        Current = store.Load(SelectedWorkspaceName);
        loadedName = Current.Name;
        Channels.Clear();
        Devices.Clear();

        foreach (ChannelConfig channel in Current.Channels)
        {
            Channels.Add(channel);
        }

        StatusMessage = $"Opened '{Current.Name}'.";
    }

    [RelayCommand]
    public void AddChannel()
    {
        if (Current is null)
        {
            return;
        }

        var channel = new ChannelConfig
        {
            Id = $"bus-{Channels.Count + 1}",
            Serial = new SerialSettings
            {
                PortName = AvailablePorts.FirstOrDefault() ?? "COM1",
            },
        };

        Channels.Add(channel);
        SelectedChannel = channel;
    }

    [RelayCommand]
    public void RemoveChannel()
    {
        if (SelectedChannel is not null)
        {
            Channels.Remove(SelectedChannel);
            SelectedChannel = null;
        }
    }

    [RelayCommand]
    public void AddDevice()
    {
        if (SelectedChannel is null)
        {
            StatusMessage = "Select a channel first.";
            return;
        }

        Devices.Add(new DeviceInstance
        {
            Id = $"device-{Guid.NewGuid().ToString("N")[..6]}",
            DisplayName = $"Device {Devices.Count + 1}",
            ProfileId = ProfileIds.FirstOrDefault() ?? string.Empty,
            SlaveId = (byte)Math.Min(247, Devices.Count + 1),
        });
    }

    [RelayCommand]
    public void RemoveDevice()
    {
        if (SelectedDevice is not null)
        {
            Devices.Remove(SelectedDevice);
        }
    }

    [RelayCommand]
    public void Save()
    {
        if (Current is null)
        {
            return;
        }

        if (SelectedChannel is not null)
        {
            SelectedChannel.Devices = [.. Devices];
        }

        Current.Channels = [.. Channels];

        if (WorkspaceValidator.Validate(Current, ProfileIds) is string problem)
        {
            StatusMessage = problem;
            return;
        }

        // 'Demo' and 'demo' are the SAME file on NTFS, so saving one silently
        // destroyed the other - a whole site configuration gone with no warning
        // and no way back. Refused unless this is the workspace that was loaded,
        // which is an ordinary re-save of itself.
        bool isRename = !string.Equals(loadedName, Current.Name, StringComparison.Ordinal);

        if (isRename && WorkspaceNames.Any(name =>
                string.Equals(name, Current.Name, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage =
                $"A workspace named '{Current.Name}' already exists (names are not " +
                "case-sensitive on disk). Choose a different name.";
            return;
        }

        store.Save(Current);
        loadedName = Current.Name;
        savedNames.Add(Current.Name);

        // OrdinalIgnoreCase, not Contains' default ordinal comparer: a workspace
        // named 'Demo' and one already listed as 'demo' are the SAME file on
        // NTFS (WorkspaceStore.PathFor is case-insensitive at the filesystem
        // level even though string equality in this app is not by default), so
        // adding 'Demo' as a second entry here would show two names for one
        // file on disk.
        if (!WorkspaceNames.Any(name => string.Equals(name, Current.Name, StringComparison.OrdinalIgnoreCase)))
        {
            WorkspaceNames.Add(Current.Name);
        }

        StatusMessage = $"Saved '{Current.Name}'.";
    }
}
