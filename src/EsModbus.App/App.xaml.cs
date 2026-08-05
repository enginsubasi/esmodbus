using System.Windows;

namespace EsModbus.App;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Services = new AppServices();

        var window = new MainWindow();
        var viewModel = (ViewModels.MainViewModel)window.DataContext;

        string? requested = WorkspaceFromArguments(e.Args)
            ?? Services.Settings.Load().LastWorkspaceName;

        if (requested is not null && Services.Workspaces.Exists(requested))
        {
            viewModel.SelectedWorkspaceName = requested;
            viewModel.OpenWorkspaceCommand.Execute(null);

            if (Services.Settings.Load().ConnectOnStartup)
            {
                viewModel.StartCommand.Execute(null);
            }
        }

        window.Show();
    }

    private static string? WorkspaceFromArguments(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--workspace")
            {
                return args[i + 1];
            }
        }

        return null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Services.Dispose();
        base.OnExit(e);
    }
}

