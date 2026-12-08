using System.IO;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Validation;

public static class ProfileValidator
{
    /// <summary>Returns a message when the profile is invalid, null when it is fit to save.</summary>
    public static string? Validate(DeviceProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name))
        {
            return "Id and Name are required.";
        }

        // ProfileStore.PathFor combines this Id straight into a file path with no
        // sanitizing of its own. A '/' or '\' makes JsonStore.Write create and
        // write into a subdirectory that LoadAll/ListNames (which enumerate only
        // the top level) never sees again - Save reports success and the file
        // is effectively gone. A ':' throws a raw IOException out of Save. Both
        // are entirely plausible in a hand-typed id; reject them here, at the
        // one point the profile author can still fix it.
        int invalidIdChar = profile.Id.IndexOfAny(Path.GetInvalidFileNameChars());

        if (invalidIdChar >= 0)
        {
            return $"Profile id cannot contain '{profile.Id[invalidIdChar]}'.";
        }

        string? duplicate = profile.Tags
            .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1)?.Key;

        if (duplicate is not null)
        {
            return $"Tag name '{duplicate}' is used more than once.";
        }

        // Without this, a CSV import that lands two case-variant poll group names
        // (e.g. "Fast" and "fast") on the same profile saves cleanly: nothing else
        // in this validator, or in PollGroupBuilder/ChannelWorker's now
        // case-insensitive matching, ever notices two names that fold to the same
        // key. Left alone, ChannelWorker's schedule-key normalization collapses
        // them into one entry at run time rather than erroring - correct, but
        // silent - so this is caught here instead, at the point the profile author
        // can actually fix it.
        string? duplicateGroup = profile.PollGroups
            .GroupBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1)?.Key;

        if (duplicateGroup is not null)
        {
            return $"Poll group name '{duplicateGroup}' is used more than once.";
        }

        HashSet<string> groups = new(
            profile.PollGroups.Select(group => group.Name), StringComparer.OrdinalIgnoreCase);

        // One device has one address. Two tags claiming it would leave the
        // application unable to tell which write moves the device. The same holds
        // for the factory reset, the other write that moves it.
        foreach (TagRole role in new[] { TagRole.SlaveAddress, TagRole.FactoryReset })
        {
            List<TagDefinition> roleTags = [.. profile.Tags.Where(tag => tag.Role == role)];

            if (roleTags.Count > 1)
            {
                return $"Only one tag can have the {role} role; " +
                    $"'{roleTags[0].Name}' and '{roleTags[1].Name}' both do.";
            }
        }

        foreach (TagDefinition tag in profile.Tags)
        {
            if (tag.Role is TagRole.SlaveAddress or TagRole.FactoryReset)
            {
                if (tag.Access == TagAccess.ReadOnly)
                {
                    return $"Tag '{tag.Name}' has the {tag.Role} role and must be writable.";
                }

                if (tag.FunctionCode != FunctionCode.ReadHoldingRegisters
                    || tag.DataType != ModbusDataType.UInt16
                    || tag.BitIndex is not null)
                {
                    return $"Tag '{tag.Name}' has the {tag.Role} role and must be a UInt16 holding register.";
                }
            }

            // The reset moves the device to its factory address. Without one in the
            // profile, nothing could check that address is free or follow the device.
            if (tag.Role == TagRole.FactoryReset
                && profile.Discovery?.FactoryDefaultAddress is not (>= 1 and <= 247))
            {
                return $"Tag '{tag.Name}' has the FactoryReset role, so the profile needs " +
                    "a factory default address of 1 to 247.";
            }

            if (!groups.Contains(tag.PollGroup))
            {
                return $"Tag '{tag.Name}' names poll group '{tag.PollGroup}', which does not exist.";
            }

            // TagLayout gives a String tag (0+1)/2 = 0 registers when StringLength
            // is unset, and the editor grid had no column to set it from - so every
            // String tag created here decoded as TagValueDecoder's confident lie:
            // quality Good, value "", forever, with nothing on the wire to say why.
            // The CSV importer already maps StringLength; this brings the editor's
            // own save path in line with it.
            if (tag.DataType == ModbusDataType.String && tag.StringLength <= 0)
            {
                return $"Tag '{tag.Name}' is a String but has no String length set.";
            }

            // The same rule PollGroupBuilder enforces on the bus, caught where it is fixable.
            int width = TagLayout.RegisterCount(tag);

            if (width > profile.MaxRegistersPerRequest)
            {
                return $"Tag '{tag.Name}' spans {width} registers, " +
                    $"more than the request limit of {profile.MaxRegistersPerRequest}.";
            }

            // TagValueDecoder applies BitIndex after decoding, so on a Float32 it would select
            // a bit from the decoded value (e.g. (long)50.0) rather than from the IEEE-754 bit
            // pattern, and a String tag has no single numeric value to select a bit from.
            // BitIndex only makes sense for packed status words in integer types.
            if (tag.BitIndex is not null
                && tag.DataType is ModbusDataType.Float32 or ModbusDataType.String)
            {
                return $"Tag '{tag.Name}' sets Bit on a {tag.DataType} value; " +
                    "clear Bit or change the type to an integer type.";
            }
        }

        return null;
    }
}
