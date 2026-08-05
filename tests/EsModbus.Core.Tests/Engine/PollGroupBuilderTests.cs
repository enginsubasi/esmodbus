using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class PollGroupBuilderTests
{
    private static DeviceInstance Device() => new()
    {
        Id = "d1",
        DisplayName = "D1",
        ProfileId = "p",
        SlaveId = 7,
    };

    private static DeviceProfile Profile(int maxRegisters, params TagDefinition[] tags) => new()
    {
        Id = "p",
        Name = "P",
        MaxRegistersPerRequest = maxRegisters,
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [.. tags],
    };

    private static TagDefinition Tag(
        string name,
        ushort address,
        ModbusDataType type = ModbusDataType.UInt16,
        FunctionCode functionCode = FunctionCode.ReadHoldingRegisters,
        string group = "default") =>
        new()
        {
            Name = name,
            Address = address,
            DataType = type,
            FunctionCode = functionCode,
            PollGroup = group,
        };

    [Fact]
    public void ContiguousTagsMergeIntoOneRequest()
    {
        DeviceProfile profile = Profile(125, Tag("a", 0), Tag("b", 1), Tag("c", 2));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "default"));

        Assert.Equal((byte)7, request.SlaveId);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, request.FunctionCode);
        Assert.Equal(0, request.StartAddress);
        Assert.Equal(3, request.Quantity);
        Assert.Equal(3, request.Tags.Count);
        Assert.Equal([0, 1, 2], request.Tags.Select(t => t.RegisterOffset));
    }

    [Fact]
    public void AGapSplitsTheRequestBecauseUnmappedRegistersProvokeExceptions()
    {
        DeviceProfile profile = Profile(125, Tag("a", 0), Tag("b", 1), Tag("c", 50));

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(2, requests.Count);
        Assert.Equal(0, requests[0].StartAddress);
        Assert.Equal(2, requests[0].Quantity);
        Assert.Equal(50, requests[1].StartAddress);
        Assert.Equal(1, requests[1].Quantity);
    }

    [Fact]
    public void MaxRegistersPerRequestSplitsALongRun()
    {
        TagDefinition[] tags = [.. Enumerable.Range(0, 10).Select(i => Tag($"t{i}", (ushort)i))];
        DeviceProfile profile = Profile(4, tags);

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(3, requests.Count);
        Assert.Equal(4, requests[0].Quantity);
        Assert.Equal(4, requests[1].Quantity);
        Assert.Equal(2, requests[2].Quantity);
        Assert.Equal(8, requests[2].StartAddress);
    }

    [Fact]
    public void DifferentFunctionCodesNeverShareARequest()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("h", 0),
            Tag("i", 0, functionCode: FunctionCode.ReadInputRegisters));

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(2, requests.Count);
        Assert.Contains(requests, r => r.FunctionCode == FunctionCode.ReadHoldingRegisters);
        Assert.Contains(requests, r => r.FunctionCode == FunctionCode.ReadInputRegisters);
    }

    [Fact]
    public void MultiRegisterTagsExtendTheSpanAndReportTheirOffset()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("energy", 0, ModbusDataType.UInt32),
            Tag("power", 2));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "default"));

        Assert.Equal(3, request.Quantity);
        Assert.Equal(0, request.Tags[0].RegisterOffset);
        Assert.Equal(2, request.Tags[1].RegisterOffset);
    }

    [Fact]
    public void OverlappingTagsShareRegistersWithoutInflatingTheQuantity()
    {
        // Two bit tags reading different bits of the same status word.
        var low = Tag("fault", 5);
        low.BitIndex = 0;
        var high = Tag("warning", 5);
        high.BitIndex = 1;

        PollRequest request = Assert.Single(
            PollGroupBuilder.Build(Device(), Profile(125, low, high), "default"));

        Assert.Equal(5, request.StartAddress);
        Assert.Equal(1, request.Quantity);
        Assert.Equal(2, request.Tags.Count);
    }

    [Fact]
    public void OnlyTagsInTheNamedGroupAreIncluded()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("fast_one", 0, group: "fast"),
            Tag("slow_one", 1, group: "slow"));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "fast"));

        Assert.Equal("fast_one", Assert.Single(request.Tags).Tag.Name);
    }

    [Fact]
    public void AnEmptyGroupProducesNoRequests()
    {
        Assert.Empty(PollGroupBuilder.Build(Device(), Profile(125, Tag("a", 0)), "nonexistent"));
    }

    [Fact]
    public void ATagWiderThanTheRequestLimitThrowsBecauseItCanNeverBeRead()
    {
        var wide = Tag("blob", 0, ModbusDataType.String);
        wide.StringLength = 20;

        Assert.Throws<InvalidOperationException>(
            () => PollGroupBuilder.Build(Device(), Profile(4, wide), "default"));
    }

    [Fact]
    public void GroupMatchingIsCaseInsensitiveBecauseNameEqualityIsCaseInsensitiveThroughoutTheDomain()
    {
        // A tag naming its group "Default" must be found by a caller asking for
        // "default" - and vice versa. Before this was fixed, the ordinal `==` here
        // returned zero requests for any case-variant pair: the tag's cache entry
        // then defaulted to Bad forever, with no exception and no log line to say
        // why.
        DeviceProfile profile = Profile(125, Tag("a", 0, group: "Default"));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "default"));

        Assert.Equal("a", Assert.Single(request.Tags).Tag.Name);
    }
}
