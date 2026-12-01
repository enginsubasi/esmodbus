using System.IO;
using System.Windows;
using System.Windows.Threading;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Storage;

namespace EsModbus.App;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Last line of defense, not the primary fix: every known throwing path
        // through workspace/profile loading and channel construction is already
        // guarded inside AppServices.OpenWorkspace and never reaches here. This
        // exists only for whatever a future change misses - on an unattended
        // auto-login panel PC, an exception escaping OnStartup before window.Show()
        // means the process dies with no window and no visible sign anything was
        // ever wrong, so nothing may be allowed to propagate past this point.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;

        // Windows sleeps in 15.6 ms steps by default unless some other process has
        // asked for better, so the 2 ms inter-frame gap and a Burst period would
        // depend on what else happens to be running. One millisecond resolution
        // makes them what was asked for (a 100 ms burst measured 9 reads a second
        // without it, 10 with it). Per process on Windows 10 2004 and later, and
        // released in OnExit.
        timerResolutionRaised = TimeBeginPeriod(1) == 0;

        Services = new AppServices();

        var window = new MainWindow();
        var viewModel = (ViewModels.MainViewModel)window.DataContext;

        string? requested = WorkspaceFromArguments(e.Args)
            ?? Services.Settings.Load().LastWorkspaceName;

        if (requested is not null && Services.Workspaces.Exists(requested))
        {
            viewModel.SelectedWorkspaceName = requested;

            try
            {
                viewModel.OpenWorkspaceCommand.Execute(null);
            }
            catch (Exception exception)
            {
                viewModel.Log.Write(
                    LogLevel.Error, "Startup", $"Unexpected failure opening '{requested}': {exception.Message}");
            }

            try
            {
                if (Services.Settings.Load().ConnectOnStartup)
                {
                    viewModel.StartCommand.Execute(null);
                }
            }
            catch (Exception exception)
            {
                viewModel.Log.Write(
                    LogLevel.Error, "Startup", $"Unexpected failure starting polling: {exception.Message}");
            }
        }

        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TryLogCrash(e.Exception);

        // Handled = true keeps the process (and the already-visible window) alive.
        // A message box is shown regardless of whether the crash log write above
        // succeeded, so the technician sees something even if the AppData
        // directory itself is the thing that is unwritable.
        MessageBox.Show(
            $"An unexpected error occurred and was recovered from:\n\n{e.Exception.Message}",
            "esmodbus - unexpected error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // AppDomain.UnhandledException fires only once the runtime has already
        // decided to terminate the process (e.IsTerminating is effectively always
        // true for a background-thread fault) - there is no equivalent of
        // e.Handled here, so this cannot save the process the way the Dispatcher
        // handler above can. It exists only so a fault on a non-UI thread (which
        // should be impossible - every ChannelWorker background thread already
        // catches everything internally, see CLAUDE.md) leaves a trace instead of
        // vanishing with the process.
        if (e.ExceptionObject is Exception exception)
        {
            TryLogCrash(exception);
        }
    }

    private static void TryLogCrash(Exception exception)
    {
        try
        {
            string root = Services?.Root ?? StorageLocations.DefaultRoot;
            Directory.CreateDirectory(root);
            File.AppendAllText(
                Path.Combine(root, "crash.log"),
                $"{DateTime.Now:O} {exception}{Environment.NewLine}");
        }
        catch
        {
            // Reporting the crash must never itself become a reason to crash.
        }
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

        if (timerResolutionRaised)
        {
            _ = TimeEndPeriod(1);
        }

        base.OnExit(e);
    }

    private bool timerResolutionRaised;

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);
}

