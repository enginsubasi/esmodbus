using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Validation;

public class SlaveAddressPolicyTests
{
    private static readonly List<DeviceInstance> Devices =
    [
        new() { Id = "board-1", DisplayName = "Board 1", ProfileId = "p", SlaveId = 1 },
        new() { Id = "board-2", DisplayName = "Board 2", ProfileId = "p", SlaveId = 3 },
    ];

    private static TagDefinition AddressTag(TagRole role = TagRole.SlaveAddress) => new()
    {
        Name = "slaveAddress",
        Address = 16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        DataType = ModbusDataType.UInt16,
        Access = TagAccess.ReadWrite,
        Role = role,
    };

    [Fact]
    public void ATagWithoutTheRoleIsAlwaysAllowed()
    {
        Assert.True(SlaveAddressPolicy.Check(Devices, "board-2", AddressTag(TagRole.None), 1).Allowed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(248)]
    [InlineData(3.5)]
    public void AnAddressOutside1To247IsRefused(double value)
    {
        WriteCheck check = SlaveAddressPolicy.Check(Devices, "board-2", AddressTag(), value);

        Assert.False(check.Allowed);
        Assert.Contains("1 to 247", check.Reason);
    }

    [Fact]
    public void AnAddressUsedByAnotherDeviceOnTheChannelIsRefused()
    {
        WriteCheck check = SlaveAddressPolicy.Check(Devices, "board-2", AddressTag(), 1);

        Assert.False(check.Allowed);
        Assert.Contains("board-1", check.Reason);
    }

    [Fact]
    public void WritingTheCurrentAddressIsAllowed()
    {
        Assert.True(SlaveAddressPolicy.Check(Devices, "BOARD-2", AddressTag(), 3).Allowed);
    }

    [Fact]
    public void AFreeAddressIsAllowed()
    {
        Assert.True(SlaveAddressPolicy.Check(Devices, "board-2", AddressTag(), 4).Allowed);
    }

    [Fact]
    public void AFactoryResetOntoAnAddressAnotherDeviceUsesIsRefused()
    {
        WriteCheck check = SlaveAddressPolicy.Check(
            Devices, "board-2", AddressTag(TagRole.FactoryReset), 0xFAC7, factoryDefaultAddress: 1);

        Assert.False(check.Allowed);
        Assert.Contains("board-1", check.Reason);
        Assert.Contains("factory reset", check.Reason);
    }

    [Fact]
    public void AFactoryResetOfTheDeviceAlreadyAtTheFactoryAddressIsAllowed()
    {
        Assert.True(SlaveAddressPolicy.Check(
            Devices, "board-1", AddressTag(TagRole.FactoryReset), 0xFAC7, factoryDefaultAddress: 1).Allowed);
    }

    [Fact]
    public void AFactoryResetOntoAFreeAddressIsAllowed()
    {
        Assert.True(SlaveAddressPolicy.Check(
            Devices, "board-2", AddressTag(TagRole.FactoryReset), 0xFAC7, factoryDefaultAddress: 7).Allowed);
    }

    [Fact]
    public void AFactoryResetWithoutAFactoryAddressIsRefused()
    {
        WriteCheck check = SlaveAddressPolicy.Check(
            Devices, "board-2", AddressTag(TagRole.FactoryReset), 0xFAC7, factoryDefaultAddress: null);

        Assert.False(check.Allowed);
        Assert.Contains("factory default address", check.Reason);
    }

    [Theory]
    [InlineData(TagRole.SlaveAddress, 5, 5)]
    [InlineData(TagRole.SlaveAddress, 300, null)]
    [InlineData(TagRole.FactoryReset, 0xFAC7, 1)]
    [InlineData(TagRole.None, 5, null)]
    public void TargetAddressIsWhereTheWriteMovesTheDevice(TagRole role, double value, int? expected)
    {
        byte? target = SlaveAddressPolicy.TargetAddress(AddressTag(role), value, factoryDefaultAddress: 1);

        Assert.Equal(expected, target);
    }
}
