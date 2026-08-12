using System.Globalization;
using System.Text;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Stage 3's identification chain, in order: Report Server ID, then the profile's
/// own registers, then nothing. Reads only, and never throws: identification
/// failure must not downgrade a hit, because the address and the line settings are
/// already the answer the user came for.
/// </summary>
public static class DeviceIdentifier
{
    public static DeviceIdentification? Identify(
        ModbusRtuClient client, byte slaveId, string profileId, DiscoveryHints? hints)
    {
        // 1. If 0x11 is answered, the payload identifies the device directly and no
        //    convention is required.
        try
        {
            byte[] payload = client.ReportServerId(slaveId);

            if (payload.Length > 0)
            {
                return new DeviceIdentification("Report Server ID", DecodeServerId(payload));
            }
        }
        catch (ModbusProtocolException)
        {
            // 0x11 is optional and frequently absent. Moving on is the normal path,
            // not an error worth reporting.
        }

        // 2. Product-profile probes, read through the profile rather than hard-coded
        //    here, so a second ESMOD model needs a profile file and no code change.
        if (hints is null || hints.IdentificationRegisters.Count == 0)
        {
            return null;
        }

        List<string> parts = [];

        foreach (IdentificationRegister register in hints.IdentificationRegisters)
        {
            if (register.RegisterCount < 1)
            {
                continue;
            }

            try
            {
                ushort[] registers = client.ReadRegisters(
                    slaveId,
                    register.FunctionCode,
                    register.Address,
                    (ushort)register.RegisterCount);

                parts.Add($"{register.Label}={Join(registers)}");
            }
            catch (ModbusProtocolException)
            {
                // One unreadable register says nothing about the others. A device
                // that answers two of three still identifies itself better than one
                // reported as unidentified.
            }
        }

        // 3. Nothing. Reported as unidentified, with its address and line settings.
        return parts.Count == 0
            ? null
            : new DeviceIdentification(profileId, string.Join("; ", parts));
    }

    /// <summary>
    /// Renders a Report Server ID payload for a human. Vendors put ASCII there far
    /// more often than not, so text is tried first and hex is the fallback rather
    /// than the default.
    /// </summary>
    public static string DecodeServerId(byte[] payload)
    {
        if (payload.Length == 0)
        {
            return string.Empty;
        }

        int printable = payload.Count(value => value is >= 0x20 and <= 0x7E);

        if (printable == 0)
        {
            return string.Join(
                " ", payload.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
        }

        var text = new StringBuilder(payload.Length);

        foreach (byte value in payload)
        {
            text.Append(value is >= 0x20 and <= 0x7E ? (char)value : '.');
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Two registers read as a dotted pair, which is how firmware versions are
    /// written; anything else is joined plainly. InvariantCulture because this is a
    /// device identifier, not a measurement the operator's locale should reformat.
    /// </summary>
    private static string Join(ushort[] registers) =>
        registers.Length == 2
            ? string.Create(CultureInfo.InvariantCulture, $"{registers[0]}.{registers[1]}")
            : string.Join(
                " ", registers.Select(value => value.ToString(CultureInfo.InvariantCulture)));
}
