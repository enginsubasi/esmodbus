using EsModbus.Core.Profiles;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Validation;

public class WritePolicyTests
{
    private static TagDefinition Writable() => new()
    {
        Name = "setpoint",
        DataType = ModbusDataType.Int16,
        Access = TagAccess.ReadWrite,
    };

    [Fact]
    public void AReadWriteTagWithinLimitsIsAllowed()
    {
        Assert.True(WritePolicy.Check(Writable(), 42).Allowed);
    }

    [Fact]
    public void AReadOnlyTagIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.ReadOnly;

        WriteCheck check = WritePolicy.Check(tag, 42);

        Assert.False(check.Allowed);
        Assert.Contains("read-only", check.Reason);
    }

    [Fact]
    public void AWriteOnlyTagIsAllowed()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.WriteOnly;

        Assert.True(WritePolicy.Check(tag, 42).Allowed);
    }

    [Fact]
    public void AStringTagIsDenied()
    {
        TagDefinition tag = Writable();
        tag.DataType = ModbusDataType.String;
        tag.StringLength = 8;

        Assert.False(WritePolicy.Check(tag, 1).Allowed);
    }

    [Fact]
    public void AValueBelowTheMinimumIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Min = 10;

        WriteCheck check = WritePolicy.Check(tag, 9.9);

        Assert.False(check.Allowed);
        Assert.Contains("minimum", check.Reason);
    }

    [Fact]
    public void AValueAboveTheMaximumIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Max = 100;

        WriteCheck check = WritePolicy.Check(tag, 100.1);

        Assert.False(check.Allowed);
        Assert.Contains("maximum", check.Reason);
    }

    [Fact]
    public void ValuesExactlyAtTheLimitsAreAllowed()
    {
        TagDefinition tag = Writable();
        tag.Min = 10;
        tag.Max = 100;

        Assert.True(WritePolicy.Check(tag, 10).Allowed);
        Assert.True(WritePolicy.Check(tag, 100).Allowed);
    }

    [Fact]
    public void AMissingLimitDoesNotConstrain()
    {
        TagDefinition tag = Writable();
        tag.Min = null;
        tag.Max = null;

        Assert.True(WritePolicy.Check(tag, -99999).Allowed);
        Assert.True(WritePolicy.Check(tag, 99999).Allowed);
    }

    [Fact]
    public void AValueOutsideTheEnumMapIsDenied()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = new Dictionary<int, string> { [0] = "Off", [1] = "On" };

        WriteCheck check = WritePolicy.Check(tag, 2);

        Assert.False(check.Allowed);
        Assert.Contains("0", check.Reason);
        Assert.Contains("1", check.Reason);
    }

    [Fact]
    public void AValueInsideTheEnumMapIsAllowed()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = new Dictionary<int, string> { [0] = "Off", [1] = "On" };

        Assert.True(WritePolicy.Check(tag, 1).Allowed);
    }

    [Fact]
    public void AnEmptyEnumMapDoesNotConstrain()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = [];

        Assert.True(WritePolicy.Check(tag, 7).Allowed);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonFiniteValueIsDenied(double value)
    {
        Assert.False(WritePolicy.Check(Writable(), value).Allowed);
    }

    [Fact]
    public void ReadOnlyIsReportedBeforeARangeProblem()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.ReadOnly;
        tag.Max = 10;

        Assert.Contains("read-only", WritePolicy.Check(tag, 999).Reason);
    }
}
