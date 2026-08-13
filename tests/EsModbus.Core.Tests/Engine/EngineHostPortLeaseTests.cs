using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class EngineHostPortLeaseTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private sealed class NullHistorian : IHistorian
    {
        public void Record(TagKey key, TagSample sample)
        {
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static Workspace WorkspaceOn(params string[] ports) => new()
    {
        Name = "lease",
        Channels =
        [
            .. ports.Select((port, index) => new ChannelConfig
            {
                Id = $"ch{index}",
                Serial = new SerialSettings { PortName = port, BaudRate = 9600 },
                Devices = [],
            }),
        ],
    };

    private static EngineHost Host(Workspace workspace) =>
        new(workspace,
            new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase),
            new NullHistorian(),
            new FakeClock(Start),
            // One millisecond, not the worker's real one-second idle wait: these
            // tests start genuine worker threads, and Stop() would otherwise block
            // joining a thread mid-sleep. A no-op would spin the loop hot instead.
            new EngineHostOptions { WorkerSleep = _ => Thread.Sleep(1) },
            transportFactory: _ => new FakeSerialTransport());

    [Fact]
    public void AcquiringAFreePortSucceeds()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));

        PortLease? lease = host.TryAcquirePort("COM4", out string reason);

        Assert.NotNull(lease);
        Assert.Empty(reason);
        lease.Dispose();
    }

    [Fact]
    public void AcquiringStopsTheChannelUsingThatPort()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("COM3", out _);

        Assert.NotNull(lease);
        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void PortNamesCompareCaseInsensitively()
    {
        // Windows treats com3 and COM3 as one port; a lease that missed a channel
        // because of case would let a scan collide with a live bus.
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("com3", out _);

        Assert.NotNull(lease);
        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void DisposingTheLeaseRestartsWhatItStopped()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();

        Assert.False(host.Channels[0].Worker.IsPortReleased);
    }

    [Fact]
    public void AChannelThatWasNotRunningIsNotStarted()
    {
        // Leaving a stopped channel stopped is the correct restore; starting it
        // would put traffic on a bus the user had deliberately quiesced.
        using EngineHost host = Host(WorkspaceOn("COM3"));

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();

        Assert.True(host.Channels[0].Worker.IsPortReleased);
        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void ChannelsOnOtherPortsKeepRunning()
    {
        using EngineHost host = Host(WorkspaceOn("COM3", "COM4"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("COM3", out _);

        Assert.NotNull(lease);
        Assert.False(host.Channels[1].Worker.IsPortReleased);
    }

    [Fact]
    public void EveryChannelSharingOnePortIsStoppedAndRestarted()
    {
        using EngineHost host = Host(WorkspaceOn("COM3", "COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        Assert.All(host.Channels, handle => Assert.True(handle.Worker.IsPortReleased));

        lease.Dispose();

        Assert.All(host.Channels, handle => Assert.False(handle.Worker.IsPortReleased));
    }

    [Fact]
    public void DisposingTwiceIsHarmless()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();
        lease.Dispose();

        Assert.False(host.Channels[0].Worker.IsPortReleased);
    }

    [Fact]
    public void AStoppedWorkerReportsItsPortReleased()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));

        Assert.True(host.Channels[0].Worker.IsPortReleased);
        Assert.Equal("COM3", host.Channels[0].Worker.PortName);
    }
}
