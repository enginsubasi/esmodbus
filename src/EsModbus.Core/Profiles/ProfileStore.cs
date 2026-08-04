using EsModbus.Core.Storage;

namespace EsModbus.Core.Profiles;

public sealed class ProfileStore(string profilesDirectory)
{
    private readonly List<StoreLoadException> errors = [];

    /// <summary>Failures from the most recent <see cref="LoadAll"/>.</summary>
    public IReadOnlyList<StoreLoadException> LastErrors => errors;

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
