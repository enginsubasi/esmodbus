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
                    DataBits = 7,
                    StopBits = StopBits.Two,
                },
                ResponseTimeoutMs = 800,
                RetryCount = 2,
                InterFrameDelayMsOverride = 15,
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = "meter-1",
                        DisplayName = "Meter 1",
                        ProfileId = "acme-meter",
                        SlaveId = 7,
                        Enabled = true,
                        PollIntervalOverridesMs = { ["fast"] = 250 },
                    },
                    new DeviceInstance
                    {
                        Id = "meter-2",
                        DisplayName = "Meter 2",
                        ProfileId = "acme-meter",
                        SlaveId = 8,
                        Enabled = false,
                        PollIntervalOverridesMs = { ["slow"] = 5000 },
                    },
                ],
            },
            new ChannelConfig
            {
                Id = "bus-2",
                Serial = new SerialSettings
                {
                    PortName = "COM4",
                    BaudRate = 9600,
                    Parity = Parity.None,
                    DataBits = 8,
                    StopBits = StopBits.One,
                },
                Enabled = false,
                Devices = [],
            },
        ],
    };

    [Fact]
    public void SaveThenLoadRoundTripsEveryField()
    {
        var store = new WorkspaceStore(directory);
        store.Save(SampleWorkspace());

        Workspace loaded = store.Load("site-a");

        // Assert Workspace properties
        Assert.Equal("site-a", loaded.Name);

        // Assert SchemaVersion is in the JSON file (not just defaulted)
        string jsonContent = File.ReadAllText(Path.Combine(directory, "site-a.json"));
        Assert.Contains("\"SchemaVersion\"", jsonContent);
        Assert.Equal(1, loaded.SchemaVersion);

        Assert.Equal(2, loaded.Channels.Count);

        // Assert first channel and its devices
        ChannelConfig channel1 = loaded.Channels[0];
        Assert.Equal("bus-1", channel1.Id);
        Assert.Equal("COM3", channel1.Serial.PortName);
        Assert.Equal(19200, channel1.Serial.BaudRate);
        Assert.Equal(Parity.Even, channel1.Serial.Parity);
        Assert.Equal(7, channel1.Serial.DataBits);
        Assert.Equal(StopBits.Two, channel1.Serial.StopBits);
        Assert.Equal(800, channel1.ResponseTimeoutMs);
        Assert.Equal(2, channel1.RetryCount);
        Assert.Equal(15, channel1.InterFrameDelayMsOverride);
        Assert.True(channel1.Enabled);

        // Assert both devices are persisted with correct values
        Assert.Equal(2, channel1.Devices.Count);

        DeviceInstance device1 = channel1.Devices[0];
        Assert.Equal("meter-1", device1.Id);
        Assert.Equal("Meter 1", device1.DisplayName);
        Assert.Equal("acme-meter", device1.ProfileId);
        Assert.Equal((byte)7, device1.SlaveId);
        Assert.True(device1.Enabled);
        Assert.Equal(250, device1.PollIntervalOverridesMs["fast"]);

        DeviceInstance device2 = channel1.Devices[1];
        Assert.Equal("meter-2", device2.Id);
        Assert.Equal("Meter 2", device2.DisplayName);
        Assert.Equal("acme-meter", device2.ProfileId);
        Assert.Equal((byte)8, device2.SlaveId);
        Assert.False(device2.Enabled);
        Assert.Equal(5000, device2.PollIntervalOverridesMs["slow"]);

        // Assert second channel with Enabled=false and no InterFrameDelayMsOverride
        ChannelConfig channel2 = loaded.Channels[1];
        Assert.Equal("bus-2", channel2.Id);
        Assert.Equal("COM4", channel2.Serial.PortName);
        Assert.Equal(9600, channel2.Serial.BaudRate);
        Assert.Equal(Parity.None, channel2.Serial.Parity);
        Assert.Equal(8, channel2.Serial.DataBits);
        Assert.Equal(StopBits.One, channel2.Serial.StopBits);
        Assert.False(channel2.Enabled);
        Assert.Null(channel2.InterFrameDelayMsOverride);
        Assert.Empty(channel2.Devices);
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
    public void ExistsReturnsFalseBeforeSaveAndTrueAfter()
    {
        var store = new WorkspaceStore(directory);
        Assert.False(store.Exists("site-a"));

        store.Save(SampleWorkspace());

        Assert.True(store.Exists("site-a"));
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
    public void IntervalForMatchesAnOverrideCaseInsensitively()
    {
        // Poll-group names are one of the three kinds of name the domain-wide
        // OrdinalIgnoreCase rule covers (see CLAUDE.md): an override keyed "Fast"
        // must still apply to a group actually named "fast".
        var device = new DeviceInstance
        {
            Id = "d",
            DisplayName = "D",
            ProfileId = "p",
            SlaveId = 1,
            PollIntervalOverridesMs = { ["Fast"] = 250 },
        };

        Assert.Equal(250, device.IntervalMsFor(new PollGroupDefinition { Name = "fast", IntervalMs = 1000 }));
    }

    [Fact]
    public void PollIntervalOverrideCaseInsensitivitySurvivesARoundTripThroughJson()
    {
        // System.Text.Json's default behaviour for a settable collection property
        // is to construct a brand-new instance (using the declared type's default,
        // ordinal constructor) during deserialization and discard whatever the
        // property initializer assigned - silently reverting PollIntervalOverridesMs
        // to ordinal comparison on every workspace loaded from disk, the primary
        // path, unless JsonObjectCreationHandling.Populate forces the deserializer
        // to populate the initializer's own instance in place instead. This proves
        // the comparer itself, not just the values, survives the round trip.
        var store = new WorkspaceStore(directory);
        Workspace workspace = SampleWorkspace();
        workspace.Channels[0].Devices[0].PollIntervalOverridesMs = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Fast"] = 250,
        };
        store.Save(workspace);

        Workspace loaded = store.Load("site-a");
        DeviceInstance device = loaded.Channels[0].Devices[0];

        Assert.Equal(250, device.IntervalMsFor(new PollGroupDefinition { Name = "FAST", IntervalMs = 1000 }));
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
