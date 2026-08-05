using EsModbus.Core.Storage;

namespace EsModbus.Core.Workspaces;

public sealed class WorkspaceStore(string workspacesDirectory)
{
    public IReadOnlyList<string> ListNames() =>
        Directory.Exists(workspacesDirectory)
            ? [.. Directory.EnumerateFiles(workspacesDirectory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()]
            : [];

    public bool Exists(string name) => File.Exists(PathFor(name));

    public Workspace Load(string name) => JsonStore.Read<Workspace>(PathFor(name));

    public void Save(Workspace workspace) => JsonStore.Write(PathFor(workspace.Name), workspace);

    private string PathFor(string name) => Path.Combine(workspacesDirectory, name + ".json");
}
