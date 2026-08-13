using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Discovery;
using EsModbus.Core.Engine;
using EsModbus.Core.Transport;

namespace EsModbus.App.ViewModels;

/// <summary>One tickable value on an axis of the search space.</summary>
public sealed partial class CheckedOption<T> : ObservableObject
{
    [ObservableProperty]
    private bool isSelected;

    public CheckedOption(T value, string label, bool selected)
    {
        Value = value;
        Label = label;
        isSelected = selected;
    }

    public T Value { get; }

    public string Label { get; }
}

/// <summary>
/// Drives <see cref="DeviceFinder"/> from the window. Holds no protocol knowledge
/// and no scan policy: it collects the axes, hands them to Core, and shows what
/// comes back. Every failure is a status message; nothing here throws into the UI.
/// </summary>
public sealed partial class DeviceFinderViewModel : ObservableObject
{
    private readonly AppServices services;

    private CancellationTokenSource? cancellation;

    [ObservableProperty]
    private string? selectedPort;

    [ObservableProperty]
    private string? selectedProfileId;

    [ObservableProperty]
    private int firstAddress = FinderOptions.MinAddress;

    [ObservableProperty]
    private int lastAddress = FinderOptions.MaxAddress;

    [ObservableProperty]
    private bool passiveListenFirst = true;

    [ObservableProperty]
    private bool stopOnFirstHit;

    [ObservableProperty]
    private bool isScanning;

    [ObservableProperty]
    private double progressFraction;

    [ObservableProperty]
    private string progressText = string.Empty;

    [ObservableProperty]
    private string statusMessage =
        "The scan only reads. Scanning a port stops any channel using it until the scan ends.";

    public DeviceFinderViewModel(AppServices services)
    {
        this.services = services;

        foreach (string port in SerialPort.GetPortNames()
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            AvailablePorts.Add(port);
        }

        // Only profiles that actually say something about discovery are offered:
        // picking one that carries no hints would narrow nothing and identify
        // nothing, which is a menu entry that cannot do anything.
        foreach (string id in services.CurrentProfiles
            .Where(entry => entry.Value.Discovery is not null)
            .Select(entry => entry.Key)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
        {
            ProfileIds.Add(id);
        }

        FinderOptions saved = services.FinderOptions.Load();

        SelectedPort = AvailablePorts.Contains(saved.PortName)
            ? saved.PortName
            : AvailablePorts.FirstOrDefault();

        // OrdinalIgnoreCase, matching every other profile-id lookup.
        SelectedProfileId = ProfileIds.FirstOrDefault(
            id => string.Equals(id, saved.ProfileId, StringComparison.OrdinalIgnoreCase));

        FirstAddress = saved.FirstAddress;
        LastAddress = saved.LastAddress;
        PassiveListenFirst = saved.PassiveListenFirst;
        StopOnFirstHit = saved.StopOnFirstHit;

        foreach (int rate in SerialFormats.StandardBaudRates)
        {
            BaudRates.Add(new CheckedOption<int>(
                rate,
                rate.ToString(CultureInfo.InvariantCulture),
                saved.BaudRates.Contains(rate)));
        }

        foreach (CharacterFormat format in SerialFormats.All)
        {
            Formats.Add(new CheckedOption<CharacterFormat>(
                format,
                SerialFormats.IsStandard(format)
                    ? SerialFormats.Display(format)
                    : $"{SerialFormats.Display(format)} (non-standard)",
                saved.Formats.Contains(format)));
        }
    }

    public ObservableCollection<string> AvailablePorts { get; } = [];

    public ObservableCollection<string> ProfileIds { get; } = [];

    public ObservableCollection<CheckedOption<int>> BaudRates { get; } = [];

    public ObservableCollection<CheckedOption<CharacterFormat>> Formats { get; } = [];

    public ObservableCollection<FinderResult> Results { get; } = [];

    [RelayCommand]
    private async Task StartScanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        FinderOptions options = BuildOptions();
        IReadOnlyList<string> problems = options.Validate();

        if (problems.Count > 0)
        {
            StatusMessage = string.Join(" ", problems);
            return;
        }

        // A scan and a running channel on the same port are a bus collision. The
        // lease stops the channels that own it; disposing restarts them.
        PortLease? lease = null;

        if (services.Engine is not null)
        {
            lease = services.Engine.TryAcquirePort(options.PortName, out string reason);

            if (lease is null)
            {
                StatusMessage = reason;
                return;
            }
        }

        services.FinderOptions.Save(options);

        Results.Clear();
        IsScanning = true;
        ProgressFraction = 0;
        StatusMessage = $"Scanning {options.PortName}…";

        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;

        // Progress<T> is constructed here, on the UI thread, so its callback is
        // posted back to this thread rather than running on the scan thread.
        var progress = new Progress<FinderProgress>(OnProgress);

        try
        {
            IReadOnlyList<FinderResult> results = await Task.Run(
                () => new DeviceFinder(
                        settings => new SerialPortTransport(settings),
                        services.Clock,
                        sleep: null,
                        profiles: services.CurrentProfiles)
                    .Scan(options, progress, token),
                token).ConfigureAwait(true);

            foreach (FinderResult result in results.OrderBy(result => result.SlaveAddress))
            {
                Results.Add(result);
            }

            StatusMessage = token.IsCancellationRequested
                ? $"Cancelled after finding {Results.Count} device(s)."
                : $"Found {Results.Count} device(s).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Scan cancelled.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException)
        {
            // A port held by another application, a port that vanished, a
            // misconfigured axis. None of them may reach the UI as an exception.
            StatusMessage = exception.Message;
        }
        finally
        {
            // In a finally, always: leaving a channel stopped after a failed or
            // cancelled scan is a defect.
            lease?.Dispose();
            cancellation?.Dispose();
            cancellation = null;
            IsScanning = false;
            ProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelScan()
    {
        cancellation?.Cancel();
        StatusMessage = "Cancelling…";
    }

    private void OnProgress(FinderProgress progress)
    {
        ProgressFraction = progress.Fraction;

        ProgressText = progress.Stage switch
        {
            FinderStage.PassiveListen => $"Listening at {progress.LineSetting}",
            FinderStage.ActiveSweep =>
                $"{progress.LineSetting}, address {progress.Address} " +
                $"({progress.Completed}/{progress.Total}, {progress.HitCount} found)",
            FinderStage.Confirm => $"Confirming address {progress.Address} at {progress.LineSetting}",
            FinderStage.Identify => $"Identifying address {progress.Address}",
            _ => string.Empty,
        };
    }

    private FinderOptions BuildOptions() => new()
    {
        PortName = SelectedPort ?? string.Empty,
        BaudRates = [.. BaudRates.Where(option => option.IsSelected).Select(option => option.Value)],
        Formats = [.. Formats.Where(option => option.IsSelected).Select(option => option.Value)],
        FirstAddress = (byte)Math.Clamp(FirstAddress, 0, 255),
        LastAddress = (byte)Math.Clamp(LastAddress, 0, 255),
        PassiveListenFirst = PassiveListenFirst,
        StopOnFirstHit = StopOnFirstHit,
        ProfileId = SelectedProfileId,
    };
}
