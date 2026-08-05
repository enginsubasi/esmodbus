using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class ProfileEditorWindow : Window
{
    public ProfileEditorWindow()
    {
        InitializeComponent();
        DataContext = new ProfileEditorViewModel(App.Services.Profiles);
    }
}
