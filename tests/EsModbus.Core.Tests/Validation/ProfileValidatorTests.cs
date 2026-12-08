using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Validation;

public class ProfileValidatorTests
{
    private static DeviceProfile Valid() => new()
    {
        Id = "acme-meter",
        Name = "Acme Meter",
        MaxRegistersPerRequest = 125,
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Address = 0,
                DataType = ModbusDataType.UInt16,
                PollGroup = "default",
            },
        ],
    };

    [Fact]
    public void AValidProfileReturnsNull()
    {
        Assert.Null(ProfileValidator.Validate(Valid()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyIdIsRejected(string id)
    {
        DeviceProfile profile = Valid();
        profile.Id = id;

        Assert.Contains("required", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AnEmptyNameIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Name = "";

        Assert.Contains("required", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void DuplicateTagNamesAreRejectedCaseInsensitively()
    {
        DeviceProfile profile = Valid();
        profile.Tags.Add(new TagDefinition
        {
            Name = "VOLTAGE",
            Address = 1,
            PollGroup = "default",
        });

        Assert.Contains("more than once", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void DuplicatePollGroupNamesAreRejectedCaseInsensitively()
    {
        DeviceProfile profile = Valid();
        profile.PollGroups.Add(new PollGroupDefinition { Name = "DEFAULT", IntervalMs = 500 });

        Assert.NotNull(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagNamingAMissingPollGroupIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].PollGroup = "nonexistent";

        Assert.Contains("nonexistent", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagPollGroupMatchingOnlyByCaseIsAccepted()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].PollGroup = "Default";

        Assert.Null(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagWiderThanTheRequestLimitIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.MaxRegistersPerRequest = 1;
        profile.Tags[0].DataType = ModbusDataType.Float32;

        Assert.Contains("voltage", ProfileValidator.Validate(profile));
    }

    [Theory]
    [InlineData(ModbusDataType.Float32)]
    [InlineData(ModbusDataType.String)]
    public void BitIndexOnAFloatOrStringTagIsRejected(ModbusDataType dataType)
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].DataType = dataType;
        profile.Tags[0].StringLength = 8;
        profile.Tags[0].BitIndex = 3;

        Assert.Contains("voltage", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AStringTagWithNoLengthIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].DataType = ModbusDataType.String;
        profile.Tags[0].StringLength = 0;

        Assert.NotNull(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AnIdContainingAPathSeparatorIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Id = "Line 3 / Bay 2";

        Assert.NotNull(ProfileValidator.Validate(profile));
    }

    private static TagDefinition AddressTag(string name = "slaveAddress") => new()
    {
        Name = name,
        Address = 16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        DataType = ModbusDataType.UInt16,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
        Role = TagRole.SlaveAddress,
    };

    [Fact]
    public void AWritableUInt16HoldingRegisterIsAValidSlaveAddressTag()
    {
        DeviceProfile profile = Valid();
        profile.Tags.Add(AddressTag());

        Assert.Null(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void TwoSlaveAddressTagsAreRejected()
    {
        DeviceProfile profile = Valid();
        profile.Tags.Add(AddressTag("a"));
        profile.Tags.Add(AddressTag("b"));

        Assert.Contains("Only one tag", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ASlaveAddressTagMustBeWritable()
    {
        DeviceProfile profile = Valid();
        TagDefinition tag = AddressTag();
        tag.Access = TagAccess.ReadOnly;
        profile.Tags.Add(tag);

        Assert.Contains("writable", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ASlaveAddressTagMustBeAUInt16HoldingRegister()
    {
        DeviceProfile profile = Valid();
        TagDefinition tag = AddressTag();
        tag.FunctionCode = FunctionCode.ReadCoils;
        tag.DataType = ModbusDataType.Bool;
        profile.Tags.Add(tag);

        Assert.Contains("UInt16 holding register", ProfileValidator.Validate(profile));
    }

    private static TagDefinition ResetTag(string name = "factoryReset")
    {
        TagDefinition tag = AddressTag(name);
        tag.Address = 48;
        tag.Access = TagAccess.WriteOnly;
        tag.Role = TagRole.FactoryReset;
        return tag;
    }

    [Fact]
    public void AFactoryResetTagNeedsAFactoryDefaultAddress()
    {
        DeviceProfile profile = Valid();
        profile.Tags.Add(ResetTag());

        Assert.Contains("factory default address", ProfileValidator.Validate(profile));

        profile.Discovery = new DiscoveryHints { FactoryDefaultAddress = 1 };

        Assert.Null(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void TwoFactoryResetTagsAreRejected()
    {
        DeviceProfile profile = Valid();
        profile.Discovery = new DiscoveryHints { FactoryDefaultAddress = 1 };
        profile.Tags.Add(ResetTag("a"));
        profile.Tags.Add(ResetTag("b"));

        Assert.Contains("Only one tag can have the FactoryReset role", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AFactoryResetTagMustBeAUInt16HoldingRegister()
    {
        DeviceProfile profile = Valid();
        profile.Discovery = new DiscoveryHints { FactoryDefaultAddress = 1 };
        TagDefinition tag = ResetTag();
        tag.BitIndex = 0;
        profile.Tags.Add(tag);

        Assert.Contains("UInt16 holding register", ProfileValidator.Validate(profile));
    }
}
