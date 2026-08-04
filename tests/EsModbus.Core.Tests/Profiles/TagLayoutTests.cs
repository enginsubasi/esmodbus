using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public class TagLayoutTests
{
    [Theory]
    [InlineData(ModbusDataType.Bool, 1)]
    [InlineData(ModbusDataType.Int16, 1)]
    [InlineData(ModbusDataType.UInt16, 1)]
    [InlineData(ModbusDataType.Int32, 2)]
    [InlineData(ModbusDataType.UInt32, 2)]
    [InlineData(ModbusDataType.Float32, 2)]
    public void RegisterCountMatchesTheDataTypeWidth(ModbusDataType dataType, int expected)
    {
        var tag = new TagDefinition { Name = "t", DataType = dataType };

        Assert.Equal(expected, TagLayout.RegisterCount(tag));
    }

    [Fact]
    public void RegisterCountForAStringIsHalfItsLengthRoundedUp()
    {
        var tag = new TagDefinition
        {
            Name = "serial",
            DataType = ModbusDataType.String,
            StringLength = 9,
        };

        Assert.Equal(5, TagLayout.RegisterCount(tag));
    }

    [Fact]
    public void EndAddressExclusiveIsAddressPlusRegisterCount()
    {
        var tag = new TagDefinition
        {
            Name = "energy",
            Address = 100,
            DataType = ModbusDataType.UInt32,
        };

        Assert.Equal(102, TagLayout.EndAddressExclusive(tag));
    }

    [Fact]
    public void ADefaultTagIsAReadOnlyBigEndianHoldingRegisterWithUnitScale()
    {
        var tag = new TagDefinition { Name = "t" };

        Assert.Equal(FunctionCode.ReadHoldingRegisters, tag.FunctionCode);
        Assert.Equal(WordOrder.HighWordFirst, tag.WordOrder);
        Assert.Equal(TagAccess.ReadOnly, tag.Access);
        Assert.Equal(1.0, tag.Scale);
        Assert.Equal(0.0, tag.Offset);
        Assert.Null(tag.BitIndex);
    }

    [Fact]
    public void ADefaultProfileIsSchemaVersionOneAndAllowsTheProtocolMaximum()
    {
        var profile = new DeviceProfile { Id = "p", Name = "P" };

        Assert.Equal(1, profile.SchemaVersion);
        Assert.Equal(125, profile.MaxRegistersPerRequest);
        Assert.Empty(profile.Tags);
        Assert.Empty(profile.PollGroups);
    }
}
