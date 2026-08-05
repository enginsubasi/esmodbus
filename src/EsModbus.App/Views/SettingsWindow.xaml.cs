using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        DataContext = new SettingsViewModel(App.Services.Settings);
    }
}
