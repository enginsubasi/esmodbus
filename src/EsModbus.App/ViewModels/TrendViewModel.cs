using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Values;
using ScottPlot.WPF;

namespace EsModbus.App.ViewModels;

public sealed partial class TrendViewModel(TrendBuffer trend) : ObservableObject
{
    [ObservableProperty]
    private TagKey? selectedTag;

    public ObservableCollection<TagKey> AvailableTags { get; } = [];

    /// <summary>
    /// Reads the in-memory buffer, not the CSV archive: CSV supports no fast
    /// time-range query, which is the accepted cost of the archive format.
    /// </summary>
    public void RenderInto(WpfPlot plot)
    {
        plot.Plot.Clear();

        if (SelectedTag is not TagKey key)
        {
            plot.Refresh();
            return;
        }

        IReadOnlyList<TagSample> series = trend.GetSeries(key);

        if (series.Count == 0)
        {
            plot.Refresh();
            return;
        }

        double[] xs = [.. series.Select(s => s.TimestampUtc.UtcDateTime.ToOADate())];
        double[] ys = [.. series.Select(s => s.Value)];

        plot.Plot.Add.ScatterLine(xs, ys);
        plot.Plot.Axes.DateTimeTicksBottom();
        plot.Plot.Title(key.ToString());
        plot.Plot.Axes.AutoScale();
        plot.Refresh();
    }
}
