using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Validation;

/// <summary>
/// The extra rule for a write to a <see cref="TagRole.SlaveAddress"/> tag: the
/// target must be a usable unicast address and must not already belong to
/// another device on the same bus. Two devices at one address answer together,
/// their responses collide, and neither can be reached until one is unplugged.
/// Called by <see cref="Engine.EngineHost.CheckWrite"/> and by the channel
/// worker immediately before the frame is built, like <see cref="WritePolicy"/>.
/// </summary>
public static class SlaveAddressPolicy
{
    /// <summary>
    /// The audit and completion reason for an acknowledged address write. The App
    /// recognises a move by this exact text, so it is a constant, not a literal.
    /// </summary>
    public const string MovedReason =
        "slave address changed; confirmed by the next poll at the new address";

    public static WriteCheck Check(
        IReadOnlyList<DeviceInstance> channelDevices,
        string deviceInstanceId,
        TagDefinition tag,
        double value)
    {
        if (tag.Role != TagRole.SlaveAddress)
        {
            return WriteCheck.Ok();
        }

        if (value < 1 || value > 247 || value != Math.Floor(value))
        {
            return WriteCheck.Deny("Slave address must be 1 to 247.");
        }

        byte target = (byte)value;

        DeviceInstance? occupant = channelDevices.FirstOrDefault(device =>
            device.SlaveId == target
            && !string.Equals(device.Id, deviceInstanceId, StringComparison.OrdinalIgnoreCase));

        return occupant is null
            ? WriteCheck.Ok()
            : WriteCheck.Deny(string.Create(
                CultureInfo.InvariantCulture,
                $"Slave address {target} is already used by '{occupant.Id}' on this channel."));
    }
}
