using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Storage;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string directory =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private static DeviceProfile SampleProfile() => new()
    {
        Id = "acme-meter",
        Name = "Acme Meter",
        Vendor = "Acme",
        Version = "1.0",
        MaxRegistersPerRequest = 32,
        PollGroups = [new PollGroupDefinition { Name = "fast", IntervalMs = 500 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Unit = "V",
                FunctionCode = FunctionCode.ReadInputRegisters,
                Address = 10,
                DataType = ModbusDataType.Float32,
                WordOrder = WordOrder.LowWordFirst,
                Scale = 0.1,
                PollGroup = "fast",
            },
        ],
    };

    [Fact]
    public void SaveThenLoadRoundTripsEveryField()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        DeviceProfile loaded = store.Load("acme-meter");

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal("Acme Meter", loaded.Name);
        Assert.Equal(32, loaded.MaxRegistersPerRequest);
        Assert.Equal(500, Assert.Single(loaded.PollGroups).IntervalMs);

        TagDefinition tag = Assert.Single(loaded.Tags);
        Assert.Equal("voltage", tag.Name);
        Assert.Equal(FunctionCode.ReadInputRegisters, tag.FunctionCode);
        Assert.Equal(ModbusDataType.Float32, tag.DataType);
        Assert.Equal(WordOrder.LowWordFirst, tag.WordOrder);
        Assert.Equal(0.1, tag.Scale);
    }

    [Fact]
    public void EnumsArePersistedAsReadableStrings()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        string json = File.ReadAllText(Path.Combine(directory, "acme-meter.json"));

        Assert.Contains("\"ReadInputRegisters\"", json);
        Assert.Contains("\"Float32\"", json);
    }

    [Fact]
    public void LoadAllReturnsEveryProfile()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());
        store.Save(new DeviceProfile { Id = "second", Name = "Second" });

        Assert.Equal(2, store.LoadAll().Count);
    }

    [Fact]
    public void LoadAllSkipsACorruptFileAndRecordsItsPath()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ this is not json");

        IReadOnlyList<DeviceProfile> profiles = store.LoadAll();

        Assert.Single(profiles);
        StoreLoadException error = Assert.Single(store.LastErrors);
        Assert.Contains("broken.json", error.Path);
    }

    [Fact]
    public void LoadOfANamedProfileThrowsWhenTheFileIsCorrupt()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ this is not json");
        var store = new ProfileStore(directory);

        var error = Assert.Throws<StoreLoadException>(() => store.Load("broken"));

        Assert.Contains("broken.json", error.Path);
    }

    [Fact]
    public void LoadAllReturnsEmptyWhenTheDirectoryDoesNotExist()
    {
        var store = new ProfileStore(Path.Combine(directory, "missing"));

        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void DeleteRemovesTheFile()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        store.Delete("acme-meter");

        Assert.Empty(store.LoadAll());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
