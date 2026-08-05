namespace EsModbus.Core.Tests;

public class SmokeTest
{
    [Fact]
    public void CoreAssemblyIsReferenced()
    {
        var assembly = typeof(EsModbus.Core.CoreMarker).Assembly;
        Assert.Equal("EsModbus.Core", assembly.GetName().Name);
    }
}
