using EsModbus.Core.Storage;

namespace EsModbus.Core.Profiles;

public sealed class ProfileStore(string profilesDirectory)
{
    private readonly List<StoreLoadException> errors = [];

    /// <summary>
    /// Failures from the most recent <see cref="LoadAll"/>. A snapshot, not the
    /// live backing list: a caller that reads this after a later <see cref="LoadAll"/>
    /// call (e.g. a second, unrelated load elsewhere in the same operation) would
    /// otherwise see that later call's errors instead of the ones it actually asked
    /// about, since <see cref="LoadAll"/> clears and repopulates the same list.
    /// </summary>
    public IReadOnlyList<StoreLoadException> LastErrors => [.. errors];

    public IReadOnlyList<DeviceProfile> LoadAll()
    {
        errors.Clear();

        if (!Directory.Exists(profilesDirectory))
        {
            return [];
        }

        List<DeviceProfile> profiles = [];

        foreach (string path in Directory.EnumerateFiles(profilesDirectory, "*.json"))
        {
            try
            {
                profiles.Add(JsonStore.Read<DeviceProfile>(path));
            }
            catch (StoreLoadException exception)
            {
                // One unreadable profile must not stop the application from starting.
                errors.Add(exception);
            }
        }

        return profiles;
    }

    public DeviceProfile Load(string id) => JsonStore.Read<DeviceProfile>(PathFor(id));

    public void Save(DeviceProfile profile) => JsonStore.Write(PathFor(profile.Id), profile);

    public void Delete(string id) => File.Delete(PathFor(id));

    private string PathFor(string id) => Path.Combine(profilesDirectory, id + ".json");
}
