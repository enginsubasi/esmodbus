using System.IO.Ports;
using EsModbus.Core.Profiles;
using EsModbus.Core.Storage;
using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Workspaces;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly string directory =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private static Workspace SampleWorkspace() => new()
    {
        Name = "site-a",
        Channels =
        [
            new ChannelConfig
            {
                Id = "bus-1",
                Serial = new SerialSettings
                {
                    PortName = "COM3",
                    BaudRate = 19200,
                    Parity = Parity.Even,
                },
                ResponseTimeoutMs = 800,
                RetryCount = 2,
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = "meter-1",
                        DisplayName = "Meter 1",
                        ProfileId = "acme-meter",
                        SlaveId = 7,
                        PollIntervalOverridesMs = { ["fast"] = 250 },
                    },
                ],
            },
        ],
    };

    [Fact]
    public void SaveThenLoadRoundTripsEveryField()
    {
        var store = new WorkspaceStore(directory);
        store.Save(SampleWorkspace());

        Workspace loaded = store.Load("site-a");

        Assert.Equal(1, loaded.SchemaVersion);
        ChannelConfig channel = Assert.Single(loaded.Channels);
        Assert.Equal("COM3", channel.Serial.PortName);
        Assert.Equal(19200, channel.Serial.BaudRate);
        Assert.Equal(Parity.Even, channel.Serial.Parity);
        Assert.Equal(800, channel.ResponseTimeoutMs);
        Assert.Equal(2, channel.RetryCount);

        DeviceInstance device = Assert.Single(channel.Devices);
        Assert.Equal((byte)7, device.SlaveId);
        Assert.True(device.Enabled);
        Assert.Equal(250, device.PollIntervalOverridesMs["fast"]);
    }

    [Fact]
    public void ListNamesReturnsEverySavedWorkspace()
    {
        var store = new WorkspaceStore(directory);
        store.Save(SampleWorkspace());
        store.Save(new Workspace { Name = "site-b" });

        Assert.Equal(["site-a", "site-b"], store.ListNames().OrderBy(n => n));
    }

    [Fact]
    public void ListNamesReturnsEmptyWhenTheDirectoryDoesNotExist()
    {
        Assert.Empty(new WorkspaceStore(Path.Combine(directory, "missing")).ListNames());
    }

    [Fact]
    public void LoadThrowsStoreLoadExceptionOnACorruptFile()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ not json");

        Assert.Throws<StoreLoadException>(() => new WorkspaceStore(directory).Load("broken"));
    }

    [Fact]
    public void IntervalForUsesTheOverrideWhenPresentAndTheGroupDefaultOtherwise()
    {
        var device = new DeviceInstance
        {
            Id = "d",
            DisplayName = "D",
            ProfileId = "p",
            SlaveId = 1,
            PollIntervalOverridesMs = { ["fast"] = 250 },
        };

        Assert.Equal(250, device.IntervalMsFor(new PollGroupDefinition { Name = "fast", IntervalMs = 1000 }));
        Assert.Equal(1000, device.IntervalMsFor(new PollGroupDefinition { Name = "slow", IntervalMs = 1000 }));
    }

    [Fact]
    public void InterFrameDelayFallsBackToTheBaudRateDerivedValue()
    {
        var channel = new ChannelConfig
        {
            Id = "c",
            Serial = new SerialSettings { BaudRate = 9600, DataBits = 8, StopBits = StopBits.One },
        };

        Assert.Equal(channel.Serial.InterFrameDelay(), channel.InterFrameDelay());
    }

    [Fact]
    public void InterFrameDelayHonoursAnExplicitOverride()
    {
        var channel = new ChannelConfig
        {
            Id = "c",
            Serial = new SerialSettings { BaudRate = 9600 },
            InterFrameDelayMsOverride = 20,
        };

        Assert.Equal(TimeSpan.FromMilliseconds(20), channel.InterFrameDelay());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
