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
}
