using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel(App.Services);
    }

    private void OnTrendTagChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        (DataContext as ViewModels.MainViewModel)?.Trend?.RenderInto(TrendPlot);
    }
}
