using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var viewModel = new MainViewModel(App.Services);
        DataContext = viewModel;

        // Throttled to ~1 Hz by MainViewModel; only redrawn here when the
        // Trend tab is actually the one on screen - a redraw the user cannot
        // see is a wasted one.
        viewModel.TrendRefreshRequested += (_, _) =>
        {
            if (TrendTab.IsSelected)
            {
                viewModel.Trend?.RenderInto(TrendPlot);
            }
        };
    }

    private void OnTrendTagChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        (DataContext as ViewModels.MainViewModel)?.Trend?.RenderInto(TrendPlot);
    }
}
