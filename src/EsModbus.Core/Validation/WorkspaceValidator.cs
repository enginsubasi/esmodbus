using System.IO;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Validation;

public static class WorkspaceValidator
{
    /// <summary>
    /// Returns a message when the workspace is invalid, null when it is fit to save.
    /// Known profile ids are passed in rather than read from a store, so this stays
    /// pure and testable without touching the filesystem.
    /// </summary>
    public static string? Validate(Workspace workspace, IEnumerable<string> knownProfileIds)
    {
        if (string.IsNullOrWhiteSpace(workspace.Name))
        {
            return "Workspace name is required.";
        }

        // WorkspaceStore.PathFor combines this Name straight into a file path
        // with no sanitizing of its own. A '/' or '\' makes JsonStore.Write
        // create and write into a subdirectory that ListNames/LoadAll (which
        // enumerate only the top level) never sees again - Save reports success
        // and the file is effectively gone. A ':' throws a raw IOException out
        // of Save. Both are entirely plausible in a hand-typed site name (e.g.
        // "Line 3 / Bay 2"); reject them here, at the one point the author can
        // still fix it.
        int invalidNameChar = workspace.Name.IndexOfAny(Path.GetInvalidFileNameChars());

        if (invalidNameChar >= 0)
        {
            return $"Workspace name cannot contain '{workspace.Name[invalidNameChar]}'.";
        }

        // OrdinalIgnoreCase, not the default comparer: one profile, one notion of
        // name equality (Tasks 22 and 23 both hit defects where two code paths
        // compared names with different comparers, so one operation reported
        // success while guaranteeing the next would fail). A workspace referencing
        // 'Acme-Meter' against a profile with id 'acme-meter' must not be rejected
        // as missing.
        HashSet<string> knownProfiles = new(knownProfileIds, StringComparer.OrdinalIgnoreCase);

        // TagKey is (DeviceInstanceId, TagName) - two devices sharing an id,
        // even across different channels, collide in TagCache, in
        // ChannelWorker.groups (silently overwriting a whole poll group) and in
        // MainViewModel's rows dictionary (one grid row never updates). Ids are
        // auto-generated GUIDs, so this needs a hand-edited or copied workspace
        // to trigger - but the README describes these files as shareable, so
        // copies are an expected workflow. Checked across ALL channels, not
        // just within one, and OrdinalIgnoreCase like every other name-equality
        // check in this method (device ids are the one exception noted in
        // ChannelWorker.cs's schedule-key comment, but that carve-out is about
        // not merging two DIFFERENT devices together at poll time - it says
        // nothing about allowing two devices to share the same id in the first
        // place, which is the defect this guards against).
        List<string> duplicateDeviceIds =
        [
            .. workspace.Channels
                .SelectMany(channel => channel.Devices)
                .GroupBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key),
        ];

        if (duplicateDeviceIds.Count > 0)
        {
            return $"Device id '{duplicateDeviceIds[0]}' is used by more than one device.";
        }

        foreach (ChannelConfig channel in workspace.Channels)
        {
            // Test whether a duplicate exists rather than inferring it from the
            // value: FirstOrDefault() on an empty sequence also yields 0 (byte's
            // default), so "no duplicates" and "duplicates at slave id 0" were
            // indistinguishable, and a `> 0` filter discarded the real case - two
            // devices both at slave id 0 saved without complaint.
            List<byte> duplicates =
            [
                .. channel.Devices
                    .GroupBy(device => device.SlaveId)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key),
            ];

            if (duplicates.Count > 0)
            {
                return $"Channel '{channel.Id}' has two devices at slave id {duplicates[0]}.";
            }

            foreach (DeviceInstance device in channel.Devices)
            {
                if (!knownProfiles.Contains(device.ProfileId))
                {
                    return $"Device '{device.DisplayName}' names profile " +
                        $"'{device.ProfileId}', which does not exist.";
                }
            }
        }

        return null;
    }
}
