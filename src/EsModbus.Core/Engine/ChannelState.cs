namespace EsModbus.Core.Engine;

public enum ChannelState
{
    Stopped,
    Connecting,
    Connected,
    Disconnected,
}

public sealed class ChannelStateChangedEventArgs(ChannelState state, string? reason) : EventArgs
{
    public ChannelState State { get; } = state;

    public string? Reason { get; } = reason;
}
