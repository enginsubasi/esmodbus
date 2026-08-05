using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class WorkspaceEditorWindow : Window
{
    public WorkspaceEditorWindow()
    {
        InitializeComponent();
        DataContext = new WorkspaceEditorViewModel(App.Services.Workspaces, App.Services.Profiles);
    }
}
