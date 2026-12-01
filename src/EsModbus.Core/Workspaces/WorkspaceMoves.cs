namespace EsModbus.Core.Workspaces;

/// <summary>Edits a workspace to follow a device that changed its own address.</summary>
public static class WorkspaceMoves
{
    /// <summary>
    /// Sets the device's <see cref="DeviceInstance.SlaveId"/>. Returns false when
    /// no device has that id, or when it already has that address — writing a
    /// device's current address is not a move, and the caller should not reload.
    /// </summary>
    public static bool MoveDevice(Workspace workspace, string deviceInstanceId, byte slaveId)
    {
        DeviceInstance? device = workspace.Channels
            .SelectMany(channel => channel.Devices)
            .FirstOrDefault(candidate => string.Equals(
                candidate.Id, deviceInstanceId, StringComparison.OrdinalIgnoreCase));

        if (device is null || device.SlaveId == slaveId)
        {
            return false;
        }

        device.SlaveId = slaveId;
        return true;
    }
}
