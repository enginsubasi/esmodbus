using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class DeviceFinderWindow : Window
{
    public DeviceFinderWindow()
    {
        InitializeComponent();
        DataContext = new DeviceFinderViewModel(App.Services);
    }
}
