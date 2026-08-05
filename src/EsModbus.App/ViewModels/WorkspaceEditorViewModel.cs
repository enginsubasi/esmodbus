using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.App.ViewModels;

public sealed partial class WorkspaceEditorViewModel : ObservableObject
{
    private readonly WorkspaceStore store;
    private readonly ProfileStore profiles;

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

        if (Validate(Current) is string problem)
        {
            StatusMessage = problem;
            return;
        }

        store.Save(Current);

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

    private string? Validate(Workspace workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace.Name))
        {
            return "Workspace name is required.";
        }

        // WorkspaceStore.PathFor combines this Name straight into a file path
        // with no sanitizing of its own. A '/' or '\' makes JsonStore.Write
        // create and write into a subdirectory that ListNames/LoadAll (which
        // enumerate only the top level) never sees again - Save reports success
        // and the file is effectively gone. A ':' throws a raw IOException out
        // of Save. Both are entirely plausible in a hand-typed site name (e.g.
        // "Line 3 / Bay 2"); reject them here, at the one point the author can
        // still fix it.
        int invalidNameChar = workspace.Name.IndexOfAny(Path.GetInvalidFileNameChars());

        if (invalidNameChar >= 0)
        {
            return $"Workspace name cannot contain '{workspace.Name[invalidNameChar]}'.";
        }

        // OrdinalIgnoreCase, not the default comparer: one profile, one notion of
        // name equality (Tasks 22 and 23 both hit defects where two code paths
        // compared names with different comparers, so one operation reported
        // success while guaranteeing the next would fail). A workspace referencing
        // 'Acme-Meter' against a profile with id 'acme-meter' must not be rejected
        // as missing.
        HashSet<string> knownProfiles = new(ProfileIds, StringComparer.OrdinalIgnoreCase);

        // TagKey is (DeviceInstanceId, TagName) - two devices sharing an id,
        // even across different channels, collide in TagCache, in
        // ChannelWorker.groups (silently overwriting a whole poll group) and in
        // MainViewModel's rows dictionary (one grid row never updates). Ids are
        // auto-generated GUIDs, so this needs a hand-edited or copied workspace
        // to trigger - but the README describes these files as shareable, so
        // copies are an expected workflow. Checked across ALL channels, not
        // just within one, and OrdinalIgnoreCase like every other name-equality
        // check in this method (device ids are the one exception noted in
        // ChannelWorker.cs's schedule-key comment, but that carve-out is about
        // not merging two DIFFERENT devices together at poll time - it says
        // nothing about allowing two devices to share the same id in the first
        // place, which is the defect this guards against).
        List<string> duplicateDeviceIds =
        [
            .. workspace.Channels
                .SelectMany(channel => channel.Devices)
                .GroupBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key),
        ];

        if (duplicateDeviceIds.Count > 0)
        {
            return $"Device id '{duplicateDeviceIds[0]}' is used by more than one device.";
        }

        foreach (ChannelConfig channel in workspace.Channels)
        {
            // Test whether a duplicate exists rather than inferring it from the
            // value: FirstOrDefault() on an empty sequence also yields 0 (byte's
            // default), so "no duplicates" and "duplicates at slave id 0" were
            // indistinguishable, and a `> 0` filter discarded the real case - two
            // devices both at slave id 0 saved without complaint.
            List<byte> duplicates =
            [
                .. channel.Devices
                    .GroupBy(device => device.SlaveId)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key),
            ];

            if (duplicates.Count > 0)
            {
                return $"Channel '{channel.Id}' has two devices at slave id {duplicates[0]}.";
            }

            foreach (DeviceInstance device in channel.Devices)
            {
                if (!knownProfiles.Contains(device.ProfileId))
                {
                    return $"Device '{device.DisplayName}' names profile " +
                        $"'{device.ProfileId}', which does not exist.";
                }
            }
        }

        return null;
    }
}
