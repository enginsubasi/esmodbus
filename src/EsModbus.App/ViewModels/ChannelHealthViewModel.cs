using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;

namespace EsModbus.App.ViewModels;

public sealed partial class ChannelHealthRow(string channel, string scope) : ObservableObject
{
    [ObservableProperty]
    private long transactions;

    [ObservableProperty]
    private long successes;

    [ObservableProperty]
    private long timeouts;

    [ObservableProperty]
    private long crcErrors;

    [ObservableProperty]
    private long exceptionResponses;

    [ObservableProperty]
    private long framingErrors;

    [ObservableProperty]
    private double successRate;

    public string Channel { get; } = channel;

    public string Scope { get; } = scope;

    public void Apply(StatsSnapshot snapshot)
    {
        Transactions = snapshot.Transactions;
        Successes = snapshot.Successes;
        Timeouts = snapshot.Timeouts;
        CrcErrors = snapshot.CrcErrors;
        ExceptionResponses = snapshot.ExceptionResponses;
        FramingErrors = snapshot.FramingErrors;
        SuccessRate = snapshot.SuccessRate;
    }
}

public sealed partial class ChannelHealthViewModel : ObservableObject
{
    private readonly Dictionary<string, ChannelHealthRow> byKey = [];

    private IReadOnlyList<ChannelHandle> channels = [];

    public ObservableCollection<ChannelHealthRow> Rows { get; } = [];

    public void Refresh(IReadOnlyList<ChannelHandle> handles)
    {
        channels = handles;

        foreach (ChannelHandle handle in handles)
        {
            RowFor(handle.Id, "channel").Apply(handle.Stats.Channel);

            foreach ((byte slaveId, StatsSnapshot snapshot) in handle.Stats.PerSlave())
            {
                RowFor(handle.Id, $"slave {slaveId}").Apply(snapshot);
            }
        }
    }

    [RelayCommand]
    public void Reset()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Stats.Reset();
        }

        Rows.Clear();
        byKey.Clear();
    }

    private ChannelHealthRow RowFor(string channel, string scope)
    {
        string key = $"{channel}|{scope}";

        if (!byKey.TryGetValue(key, out ChannelHealthRow? row))
        {
            row = new ChannelHealthRow(channel, scope);
            byKey[key] = row;
            Rows.Add(row);
        }

        return row;
    }
}
