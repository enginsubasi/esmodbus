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

    [Fact]
    public void SaveThenLoadRoundTripsAllFields()
    {
        var store = new ProfileStore(directory);
        var profile = new DeviceProfile
        {
            Id = "comprehensive",
            Name = "Comprehensive Test Profile",
            Vendor = "ACME Corp",
            Version = "2.5",
            MaxRegistersPerRequest = 64,
            PollGroups =
            [
                new PollGroupDefinition { Name = "slow", IntervalMs = 5000 },
                new PollGroupDefinition { Name = "fast", IntervalMs = 100 },
            ],
            Tags =
            [
                new TagDefinition
                {
                    Name = "temperature",
                    Description = "Room temperature in Celsius",
                    Unit = "°C",
                    FunctionCode = FunctionCode.ReadCoils,
                    Address = 25,
                    DataType = ModbusDataType.Int32,
                    WordOrder = WordOrder.LowWordFirst,
                    BitIndex = 3,
                    StringLength = 0,
                    Scale = 0.5,
                    Offset = -10.0,
                    Access = TagAccess.ReadWrite,
                    Min = -50.0,
                    Max = 150.0,
                    EnumMap = new Dictionary<int, string> { { 0, "Off" }, { 1, "On" } },
                    PollGroup = "slow",
                },
                new TagDefinition
                {
                    Name = "status",
                    Description = "Device status string",
                    Unit = "text",
                    FunctionCode = FunctionCode.ReadDiscreteInputs,
                    Address = 100,
                    DataType = ModbusDataType.String,
                    WordOrder = WordOrder.HighWordFirst,
                    StringLength = 32,
                    Scale = 2.0,
                    Offset = 5.5,
                    Access = TagAccess.ReadOnly,
                    PollGroup = "fast",
                },
            ],
        };

        store.Save(profile);
        DeviceProfile loaded = store.Load("comprehensive");

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal("Comprehensive Test Profile", loaded.Name);
        Assert.Equal("ACME Corp", loaded.Vendor);
        Assert.Equal("2.5", loaded.Version);
        Assert.Equal(64, loaded.MaxRegistersPerRequest);
        Assert.Equal(2, loaded.PollGroups.Count);

        TagDefinition temp = loaded.Tags[0];
        Assert.Equal("temperature", temp.Name);
        Assert.Equal("Room temperature in Celsius", temp.Description);
        Assert.Equal("°C", temp.Unit);
        Assert.Equal(FunctionCode.ReadCoils, temp.FunctionCode);
        Assert.Equal(25, temp.Address);
        Assert.Equal(ModbusDataType.Int32, temp.DataType);
        Assert.Equal(WordOrder.LowWordFirst, temp.WordOrder);
        Assert.Equal(3, temp.BitIndex);
        Assert.Equal(0.5, temp.Scale);
        Assert.Equal(-10.0, temp.Offset);
        Assert.Equal(TagAccess.ReadWrite, temp.Access);
        Assert.Equal(-50.0, temp.Min);
        Assert.Equal(150.0, temp.Max);
        Assert.NotNull(temp.EnumMap);
        Assert.Equal("Off", temp.EnumMap[0]);
        Assert.Equal("On", temp.EnumMap[1]);
        Assert.Equal("slow", temp.PollGroup);

        TagDefinition status = loaded.Tags[1];
        Assert.Equal("status", status.Name);
        Assert.Equal("Device status string", status.Description);
        Assert.Equal("text", status.Unit);
        Assert.Equal(FunctionCode.ReadDiscreteInputs, status.FunctionCode);
        Assert.Equal(100, status.Address);
        Assert.Equal(ModbusDataType.String, status.DataType);
        Assert.Equal(32, status.StringLength);
        Assert.Equal(2.0, status.Scale);
        Assert.Equal(5.5, status.Offset);
        Assert.Equal(TagAccess.ReadOnly, status.Access);
        Assert.Equal("fast", status.PollGroup);
    }

    [Fact]
    public void CrashSafeWriteOverwritesExistingProfileAndLeavesNoTempFile()
    {
        var store = new ProfileStore(directory);
        var profile1 = new DeviceProfile { Id = "test-id", Name = "First Version" };
        var profile2 = new DeviceProfile { Id = "test-id", Name = "Second Version" };

        store.Save(profile1);
        DeviceProfile afterFirstSave = store.Load("test-id");
        Assert.Equal("First Version", afterFirstSave.Name);
        Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));

        store.Save(profile2);
        DeviceProfile afterSecondSave = store.Load("test-id");
        Assert.Equal("Second Version", afterSecondSave.Name);
        Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ATagWithoutRoleLoadsAsNone()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "plain.json"), """
            { "SchemaVersion": 1, "Id": "plain", "Name": "Plain",
              "PollGroups": [{ "Name": "default", "IntervalMs": 1000 }],
              "Tags": [{ "Name": "t", "Address": 0, "PollGroup": "default" }] }
            """);

        DeviceProfile loaded = new ProfileStore(directory).Load("plain");

        Assert.Equal(TagRole.None, Assert.Single(loaded.Tags).Role);
    }

    [Fact]
    public void RoleRoundTripsAsAString()
    {
        var store = new ProfileStore(directory);
        DeviceProfile profile = SampleProfile();
        profile.Tags[0].Role = TagRole.SlaveAddress;
        store.Save(profile);

        string json = File.ReadAllText(Path.Combine(directory, "acme-meter.json"));
        Assert.Contains("\"Role\": \"SlaveAddress\"", json);
        Assert.Equal(TagRole.SlaveAddress, Assert.Single(store.Load("acme-meter").Tags).Role);
    }
}
