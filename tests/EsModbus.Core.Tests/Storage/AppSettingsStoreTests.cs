using EsModbus.Core.Storage;

namespace EsModbus.Core.Tests.Storage;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void LoadReturnsDefaultsWhenNoFileExists()
    {
        AppSettings settings = new AppSettingsStore(root).Load();

        Assert.Equal(1, settings.SchemaVersion);
        Assert.Null(settings.LastWorkspaceName);
        Assert.False(settings.StartWithWindows);
        Assert.True(settings.ConnectOnStartup);
        Assert.Equal(60, settings.TrendWindowMinutes);
    }

    [Fact]
    public void SaveThenLoadRoundTrips()
    {
        var store = new AppSettingsStore(root);

        store.Save(new AppSettings
        {
            LastWorkspaceName = "site-a",
            StartWithWindows = true,
            TrendWindowMinutes = 15,
            HistorianDeadband = 0.5,
        });

        AppSettings loaded = store.Load();
        Assert.Equal("site-a", loaded.LastWorkspaceName);
        Assert.True(loaded.StartWithWindows);
        Assert.Equal(15, loaded.TrendWindowMinutes);
        Assert.Equal(0.5, loaded.HistorianDeadband);
    }

    [Fact]
    public void LoadReturnsDefaultsWhenTheFileIsCorruptBecauseStartupMustNotFail()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "settings.json"), "{ not json");

        Assert.Null(new AppSettingsStore(root).Load().LastWorkspaceName);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
