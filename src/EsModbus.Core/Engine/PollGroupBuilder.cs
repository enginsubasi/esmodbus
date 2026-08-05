using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

/// <summary>
/// Merges a poll group's tags into the fewest wire transactions. Tags are merged
/// only across touching or overlapping spans: reading unmapped registers between
/// two islands makes many devices answer with an illegal-address exception.
/// </summary>
public static class PollGroupBuilder
{
    public static IReadOnlyList<PollRequest> Build(
        DeviceInstance device,
        DeviceProfile profile,
        string pollGroupName)
    {
        List<PollRequest> requests = [];

        // OrdinalIgnoreCase: poll-group names follow the domain-wide name-equality
        // rule (see CLAUDE.md) - a tag naming group "Default" must match a group
        // actually named "default", or it silently gets zero requests and its
        // cache entry defaults to Bad forever with no exception and no log line.
        IEnumerable<IGrouping<FunctionCode, TagDefinition>> byFunction = profile.Tags
            .Where(tag => string.Equals(tag.PollGroup, pollGroupName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(tag => tag.FunctionCode);

        foreach (IGrouping<FunctionCode, TagDefinition> group in byFunction)
        {
            requests.AddRange(BuildForFunction(device, profile, group.Key, [.. group]));
        }

        return requests;
    }

    private static List<PollRequest> BuildForFunction(
        DeviceInstance device,
        DeviceProfile profile,
        FunctionCode functionCode,
        List<TagDefinition> tags)
    {
        tags.Sort((left, right) => left.Address.CompareTo(right.Address));

        List<PollRequest> requests = [];
        List<TagDefinition> run = [];
        int runStart = 0;
        int runEnd = 0;

        foreach (TagDefinition tag in tags)
        {
            int width = TagLayout.RegisterCount(tag);

            if (width > profile.MaxRegistersPerRequest)
            {
                throw new InvalidOperationException(
                    $"Tag '{tag.Name}' spans {width} registers but profile '{profile.Id}' " +
                    $"limits a request to {profile.MaxRegistersPerRequest}.");
            }

            int tagEnd = tag.Address + width;
            bool wouldOverflow = tagEnd - runStart > profile.MaxRegistersPerRequest;
            bool hasGap = tag.Address > runEnd;

            if (run.Count > 0 && (hasGap || wouldOverflow))
            {
                requests.Add(Emit(device, functionCode, runStart, runEnd, run));
                run = [];
            }

            if (run.Count == 0)
            {
                runStart = tag.Address;
                runEnd = tagEnd;
            }
            else
            {
                runEnd = Math.Max(runEnd, tagEnd);
            }

            run.Add(tag);
        }

        if (run.Count > 0)
        {
            requests.Add(Emit(device, functionCode, runStart, runEnd, run));
        }

        return requests;
    }

    private static PollRequest Emit(
        DeviceInstance device,
        FunctionCode functionCode,
        int start,
        int end,
        List<TagDefinition> tags) =>
        new(
            device.SlaveId,
            functionCode,
            (ushort)start,
            (ushort)(end - start),
            [.. tags.Select(tag => new PollRequestTag(tag, tag.Address - start))]);
}
