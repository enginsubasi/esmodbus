using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Validation;

/// <summary>
/// The extra rule for a write that moves a device: a <see cref="TagRole.SlaveAddress"/>
/// tag, whose value is the new address, or a <see cref="TagRole.FactoryReset"/> tag,
/// which sends the device to its profile's factory default address. The target
/// must be a usable unicast address and must not already belong to another device
/// on the same bus. Two devices at one address answer together, their responses
/// collide, and neither can be reached until one is unplugged.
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

    /// <summary>
    /// The audit and completion reason for an acknowledged factory reset. The App
    /// recognises the move by this exact text, as for <see cref="MovedReason"/>.
    /// </summary>
    public const string FactoryResetReason =
        "factory settings restored; confirmed by the next poll at the factory address";

    /// <summary>
    /// The address a write moves the device to, or null when the write does not
    /// move it. The App asks the same question to follow the device.
    /// </summary>
    public static byte? TargetAddress(TagDefinition tag, double value, byte? factoryDefaultAddress) =>
        tag.Role switch
        {
            TagRole.SlaveAddress when value >= 1 && value <= 247 && value == Math.Floor(value) => (byte)value,
            TagRole.FactoryReset => factoryDefaultAddress,
            _ => null,
        };

    public static WriteCheck Check(
        IReadOnlyList<DeviceInstance> channelDevices,
        string deviceInstanceId,
        TagDefinition tag,
        double value,
        byte? factoryDefaultAddress = null)
    {
        if (tag.Role == TagRole.FactoryReset)
        {
            if (factoryDefaultAddress is not (>= 1 and <= 247))
            {
                return WriteCheck.Deny(
                    "The profile gives no factory default address, so the device could not be followed after the reset.");
            }

            return CheckOccupant(channelDevices, deviceInstanceId, factoryDefaultAddress.Value,
                occupant => string.Create(
                    CultureInfo.InvariantCulture,
                    $"A factory reset moves the device to address {factoryDefaultAddress}, " +
                    $"which '{occupant}' already uses on this channel."));
        }

        if (tag.Role != TagRole.SlaveAddress)
        {
            return WriteCheck.Ok();
        }

        if (value < 1 || value > 247 || value != Math.Floor(value))
        {
            return WriteCheck.Deny("Slave address must be 1 to 247.");
        }

        byte target = (byte)value;

        return CheckOccupant(channelDevices, deviceInstanceId, target,
            occupant => string.Create(
                CultureInfo.InvariantCulture,
                $"Slave address {target} is already used by '{occupant}' on this channel."));
    }

    private static WriteCheck CheckOccupant(
        IReadOnlyList<DeviceInstance> channelDevices,
        string deviceInstanceId,
        byte target,
        Func<string, string> reason)
    {
        DeviceInstance? occupant = channelDevices.FirstOrDefault(device =>
            device.SlaveId == target
            && !string.Equals(device.Id, deviceInstanceId, StringComparison.OrdinalIgnoreCase));

        return occupant is null
            ? WriteCheck.Ok()
            : WriteCheck.Deny(reason(occupant.Id));
    }
}
