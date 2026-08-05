using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.App.Startup;
using EsModbus.Core.Storage;

namespace EsModbus.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsStore store;

    [ObservableProperty]
    private bool startWithWindows;

    [ObservableProperty]
    private bool connectOnStartup;

    [ObservableProperty]
    private int trendWindowMinutes;

    [ObservableProperty]
    private int staleAfterSeconds;

    [ObservableProperty]
    private double historianDeadband;

    [ObservableProperty]
    private int heartbeatMinutes;

    [ObservableProperty]
    private string? statusMessage;

    public SettingsViewModel(AppSettingsStore store)
    {
        this.store = store;

        AppSettings settings = store.Load();
        StartWithWindows = settings.StartWithWindows;
        ConnectOnStartup = settings.ConnectOnStartup;
        TrendWindowMinutes = settings.TrendWindowMinutes;
        StaleAfterSeconds = settings.StaleAfterSeconds;
        HistorianDeadband = settings.HistorianDeadband;
        HeartbeatMinutes = settings.HeartbeatMinutes;
    }

    [RelayCommand]
    public void Save()
    {
        AppSettings settings = store.Load();
        settings.StartWithWindows = StartWithWindows;
        settings.ConnectOnStartup = ConnectOnStartup;
        settings.TrendWindowMinutes = TrendWindowMinutes;
        settings.StaleAfterSeconds = StaleAfterSeconds;
        settings.HistorianDeadband = HistorianDeadband;
        settings.HeartbeatMinutes = HeartbeatMinutes;
        store.Save(settings);

        if (StartWithWindows)
        {
            AutostartRegistration.Enable(settings.LastWorkspaceName);
        }
        else
        {
            AutostartRegistration.Disable();
        }

        StatusMessage = "Saved. Trend window and stale timeout apply next time a workspace is opened.";
    }
}
