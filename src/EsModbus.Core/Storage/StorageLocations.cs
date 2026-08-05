namespace EsModbus.Core.Storage;

public static class StorageLocations
{
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EsModbus");

    public static string ProfilesDirectory(string root) => Path.Combine(root, "profiles");

    public static string WorkspacesDirectory(string root) => Path.Combine(root, "workspaces");

    public static string LogsDirectory(string root) => Path.Combine(root, "logs");
}
