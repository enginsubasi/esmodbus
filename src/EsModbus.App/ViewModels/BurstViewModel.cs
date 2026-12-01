using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using ScottPlot.WPF;

namespace EsModbus.App.ViewModels;

/// <summary>One choice in the read-period list. Zero is "as fast as the bus allows".</summary>
public sealed record BurstPeriodOption(int Milliseconds)
{
    public override string ToString() =>
        Milliseconds == 0 ? "Max" : $"{Milliseconds.ToString(CultureInfo.InvariantCulture)} ms";
}

/// <summary>One choice in the visible-window list.</summary>
public sealed record BurstWindowOption(int Seconds)
{
    public override string ToString() => $"{Seconds.ToString(CultureInfo.InvariantCulture)} s";
}

/// <summary>
/// The Burst tab: while it is the selected tab and a tag is chosen, that tag's
/// channel reads only that tag, at the chosen period, and nothing else. Leaving
/// the tab returns the channel to normal polling. The decision of what to read
/// stays in the engine; this class only says when and what.
/// </summary>
public sealed partial class BurstViewModel(Func<EngineHost?> engine) : ObservableObject
{
    private BurstBuffer? buffer;
    private DateTimeOffset startedUtc;

    [ObservableProperty]
    private TagKey? selectedTag;

    [ObservableProperty]
    private BurstPeriodOption selectedPeriod = Periods[0];

    [ObservableProperty]
    private BurstWindowOption selectedWindow = Windows[1];

    [ObservableProperty]
    private string statistics = "Select a tag to start.";

    /// <summary>True while the Burst tab is on screen. Set by the window.</summary>
    [ObservableProperty]
    private bool isActive;

    public static IReadOnlyList<BurstPeriodOption> Periods { get; } =
        [.. new[] { 0, 5, 10, 20, 50, 100, 250, 500, 1000 }.Select(ms => new BurstPeriodOption(ms))];

    public static IReadOnlyList<BurstWindowOption> Windows { get; } =
        [.. new[] { 5, 10, 30, 60 }.Select(s => new BurstWindowOption(s))];

    public ObservableCollection<TagKey> AvailableTags { get; } = [];

    /// <summary>Tag definitions by key, refreshed with <see cref="AvailableTags"/> on every workspace open.</summary>
    public Dictionary<TagKey, TagDefinition> Definitions { get; } = [];

    partial void OnSelectedTagChanged(TagKey? value) => Apply();

    partial void OnSelectedPeriodChanged(BurstPeriodOption value) => Apply();

    partial void OnIsActiveChanged(bool value) => Apply();

    /// <summary>
    /// Starts, restarts or stops the burst to match the current choices. Called
    /// again by the main window after a workspace is reopened, because the old
    /// engine and its burst are gone.
    /// </summary>
    public void Apply()
    {
        EngineHost? host = engine();
        buffer = null;

        if (host is null)
        {
            Statistics = "No workspace is open.";
            return;
        }

        if (!IsActive || SelectedTag is not TagKey key
            || !Definitions.TryGetValue(key, out TagDefinition? tag))
        {
            host.StopBurst();
            Statistics = IsActive ? "Select a tag to start." : string.Empty;
            return;
        }

        buffer = host.StartBurst(
            key.DeviceInstanceId, tag, TimeSpan.FromMilliseconds(SelectedPeriod.Milliseconds));
        startedUtc = DateTimeOffset.UtcNow;
        Statistics = buffer is null ? $"{key.DeviceInstanceId} is not on an enabled channel." : "Starting…";
    }

    /// <summary>Stops any burst without changing the user's choices, e.g. before the engine is torn down.</summary>
    public void Suspend()
    {
        engine()?.StopBurst();
        buffer = null;
    }

    public void RenderInto(WpfPlot plot)
    {
        plot.Plot.Clear();

        if (buffer is not BurstBuffer current || SelectedTag is not TagKey key)
        {
            plot.Refresh();
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        IReadOnlyList<BurstSample> window = current.Since(now - TimeSpan.FromSeconds(SelectedWindow.Seconds));
        IReadOnlyList<BurstSample> lastSecond = current.Since(now - TimeSpan.FromSeconds(1));

        if (window.Count > 0)
        {
            double[] xs = [.. window.Select(s => (s.TimestampUtc - now).TotalSeconds)];
            double[] ys = [.. window.Select(s => s.Value)];

            var line = plot.Plot.Add.ScatterLine(xs, ys);
            line.MarkerSize = window.Count <= 200 ? 3 : 0;
            plot.Plot.Axes.AutoScale();
            plot.Plot.Axes.SetLimitsX(-SelectedWindow.Seconds, 0);
        }

        plot.Plot.Title(key.ToString());
        plot.Plot.XLabel("seconds");
        plot.Refresh();

        string unit = Definitions.TryGetValue(key, out TagDefinition? tag) ? tag.Unit : string.Empty;
        long errors = current.ErrorCount;
        double elapsed = Math.Max(0.001, (now - startedUtc).TotalSeconds);

        Statistics = window.Count == 0
            ? $"No samples yet. Errors {errors}{LastErrorSuffix(current)}"
            : string.Create(CultureInfo.CurrentCulture,
                $"{lastSecond.Count} reads/s   last {window[^1].Value:0.###} {unit}   " +
                $"min {window.Min(s => s.Value):0.###}   max {window.Max(s => s.Value):0.###}   " +
                $"avg {window.Average(s => s.Value):0.###}   " +
                $"total {current.SampleCount} in {elapsed:0} s   errors {errors}{LastErrorSuffix(current)}");
    }

    private static string LastErrorSuffix(BurstBuffer current) =>
        current.ErrorCount == 0 ? string.Empty : $" (last: {current.LastError})";
}
