using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class WorkspaceEditorWindow : Window
{
    public WorkspaceEditorWindow()
    {
        InitializeComponent();
        ViewModel = new WorkspaceEditorViewModel(App.Services.Workspaces, App.Services.Profiles);
        DataContext = ViewModel;
    }

    public WorkspaceEditorViewModel ViewModel { get; }
}
