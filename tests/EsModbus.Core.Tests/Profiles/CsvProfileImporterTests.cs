using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public class CsvProfileImporterTests
{
    private static CsvImportResult Import(string csv, CsvColumnMap map) =>
        CsvProfileImporter.Import(new StringReader(csv), map);

    private static readonly CsvColumnMap FullMap = new()
    {
        Name = "Tag",
        Unit = "Unit",
        FunctionCode = "FC",
        Address = "Addr",
        DataType = "Type",
        Scale = "Scale",
        PollGroup = "Group",
    };

    [Fact]
    public void ReadHeadersReturnsTheColumnNames()
    {
        IReadOnlyList<string> headers =
            CsvProfileImporter.ReadHeaders(new StringReader("Tag,Addr,Type\nx,1,UInt16\n"));

        Assert.Equal(["Tag", "Addr", "Type"], headers);
    }

    [Fact]
    public void ReadHeadersDetectsSemicolonDelimitedFiles()
    {
        IReadOnlyList<string> headers =
            CsvProfileImporter.ReadHeaders(new StringReader("Tag;Addr;Type\n"));

        Assert.Equal(["Tag", "Addr", "Type"], headers);
    }

    [Fact]
    public void ImportMapsEveryColumnItIsGiven()
    {
        const string csv = """
            Tag,Unit,FC,Addr,Type,Scale,Group
            voltage,V,ReadInputRegisters,10,Float32,0.1,fast
            """;

        CsvImportResult result = Import(csv, FullMap);

        Assert.Empty(result.Errors);
        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal("voltage", tag.Name);
        Assert.Equal("V", tag.Unit);
        Assert.Equal(FunctionCode.ReadInputRegisters, tag.FunctionCode);
        Assert.Equal(10, tag.Address);
        Assert.Equal(ModbusDataType.Float32, tag.DataType);
        Assert.Equal(0.1, tag.Scale);
        Assert.Equal("fast", tag.PollGroup);
    }

    [Fact]
    public void UnmappedColumnsFallBackToTagDefaults()
    {
        const string csv = """
            Tag,Addr
            voltage,10
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, tag.FunctionCode);
        Assert.Equal(ModbusDataType.UInt16, tag.DataType);
        Assert.Equal(1.0, tag.Scale);
        Assert.Equal("default", tag.PollGroup);
    }

    [Fact]
    public void QuotedFieldsMayContainTheDelimiter()
    {
        const string csv = """
            Tag,Desc,Addr
            voltage,"Phase A, line to neutral",10
            """;

        CsvImportResult result = Import(
            csv,
            new CsvColumnMap { Name = "Tag", Description = "Desc", Address = "Addr" });

        Assert.Equal("Phase A, line to neutral", Assert.Single(result.Tags).Description);
    }

    [Fact]
    public void ABadRowIsSkippedAndReportedWhileGoodRowsStillImport()
    {
        const string csv = """
            Tag,Addr
            good_one,10
            bad_address,not-a-number
            good_two,11
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Equal(2, result.Tags.Count);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Equal(3, error.LineNumber);
        Assert.Contains("Addr", error.Message);
    }

    [Fact]
    public void ARowWithAnEmptyNameIsReported()
    {
        const string csv = """
            Tag,Addr
            ,10
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Empty(result.Tags);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void AMissingMappedColumnThrowsBecauseTheMappingItselfIsWrong()
    {
        const string csv = """
            Tag,Addr
            voltage,10
            """;

        Assert.Throws<InvalidOperationException>(
            () => Import(csv, new CsvColumnMap { Name = "Tag", Address = "NoSuchColumn" }));
    }

    [Fact]
    public void BlankLinesAreIgnored()
    {
        const string csv = "Tag,Addr\nvoltage,10\n\n\ncurrent,11\n";

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Equal(2, result.Tags.Count);
        Assert.Empty(result.Errors);
    }
}
