using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOptionsStoreTests : IDisposable
{
    private readonly string root = Path.Combine(
        Path.GetTempPath(), $"esmodbus-finder-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void LoadReturnsDefaultsWhenNothingHasBeenSaved()
    {
        FinderOptions options = new FinderOptionsStore(root).Load();

        Assert.Equal(1, options.SchemaVersion);
        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
    }

    [Fact]
    public void SavedOptionsRoundTrip()
    {
        var store = new FinderOptionsStore(root);

        store.Save(new FinderOptions
        {
            PortName = "COM7",
            BaudRates = [9600],
            Formats = [CharacterFormat.EightOddOne],
            FirstAddress = 5,
            LastAddress = 40,
            StopOnFirstHit = true,
            ProfileId = "esmodR0001",
        });

        FinderOptions restored = store.Load();

        Assert.Equal("COM7", restored.PortName);
        Assert.Equal([9600], restored.BaudRates);
        Assert.Equal([CharacterFormat.EightOddOne], restored.Formats);
        Assert.Equal(5, restored.FirstAddress);
        Assert.Equal(40, restored.LastAddress);
        Assert.True(restored.StopOnFirstHit);
        Assert.Equal("esmodR0001", restored.ProfileId);
    }

    [Fact]
    public void FormatsArePersistedAsStrings()
    {
        var store = new FinderOptionsStore(root);
        store.Save(new FinderOptions { Formats = [CharacterFormat.EightNoneTwo] });

        string json = File.ReadAllText(Path.Combine(root, "finder.json"));

        Assert.Contains("EightNoneTwo", json);
    }

    [Fact]
    public void ACorruptFileFallsBackToDefaultsRatherThanThrowing()
    {
        // A corrupt file must never prevent the window from opening, matching
        // AppSettingsStore.
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "finder.json"), "{ not json");

        FinderOptions options = new FinderOptionsStore(root).Load();

        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
    }

    [Fact]
    public void SaveLeavesNoTemporaryFileBehind()
    {
        var store = new FinderOptionsStore(root);
        store.Save(new FinderOptions());

        Assert.False(File.Exists(Path.Combine(root, "finder.json.tmp")));
    }
}
