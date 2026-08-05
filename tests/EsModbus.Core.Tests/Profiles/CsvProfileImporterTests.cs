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

    [Fact]
    public void AStrayQuoteMidFieldIsTreatedAsLiteralNotAsAnEscape()
    {
        // An inch mark in free text ("24 inches") must not be mistaken for the
        // start of a quoted field. If it were, the delimiter after it would be
        // swallowed and Desc/Unit would merge into one wrong value.
        const string csv = """
            Tag,Addr,Desc,Unit
            voltage,10,Cable 24" length,V
            """;

        CsvImportResult result = Import(
            csv,
            new CsvColumnMap { Name = "Tag", Address = "Addr", Description = "Desc", Unit = "Unit" });

        Assert.Empty(result.Errors);
        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal("Cable 24\" length", tag.Description);
        Assert.Equal("V", tag.Unit);
    }

    [Fact]
    public void AnUnterminatedQuoteIsReportedInsteadOfMergingFields()
    {
        // The opening quote here is legitimate (it starts the Desc field), but
        // it is never closed, so everything to the end of the line -- including
        // the delimiter before "V" -- is swallowed into one field. The result
        // has fewer fields than the header, and that mismatch must be reported
        // rather than silently left with a missing Unit.
        const string csv = """
            Tag,Addr,Desc,Unit
            voltage,10,"Phase A,V
            """;

        CsvImportResult result = Import(
            csv,
            new CsvColumnMap { Name = "Tag", Address = "Addr", Description = "Desc", Unit = "Unit" });

        Assert.Empty(result.Tags);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Equal(2, error.LineNumber);
        Assert.Contains("3 fields", error.Message);
        Assert.Contains("4", error.Message);
    }

    [Fact]
    public void DelimiterSniffingIgnoresCommasInsideQuotedHeaderCells()
    {
        // Two semicolons (real delimiters) versus two commas that only exist
        // inside a quoted column name. Naive counting ties 2-2 and falls back
        // to comma, which is wrong for this semicolon-delimited file.
        const string csv = """
            Tag;Addr;"Notes, Extra, Info"
            voltage;10;something
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Empty(result.Errors);
        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal("voltage", tag.Name);
        Assert.Equal(10, tag.Address);
    }

    [Fact]
    public void LineNumbersAccountForBlankLinesBeforeTheHeader()
    {
        // Two blank lines, then the header on physical line 3, a good row on
        // physical line 4, and the bad row on physical line 5. The reported
        // error must point at line 5, the row Excel itself would show.
        const string csv = "\n\nTag,Addr\ngood,10\nbad,notanumber\n";

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Single(result.Tags);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Equal(5, error.LineNumber);
    }

    [Fact]
    public void ARowWithFewerFieldsThanTheHeaderIsReported()
    {
        // Desc must be mapped for this to be an error: the field-count guard
        // now only fires when a *mapped* column falls off the end of a short
        // row. An unmapped trailing column would be tolerated (see
        // RaggedTrailingColumnsThatArentMappedAreTolerated below), so this
        // test maps Desc to make the missing value one that actually matters.
        const string csv = """
            Tag,Addr,Desc
            voltage,10
            """;

        CsvImportResult result = Import(
            csv,
            new CsvColumnMap { Name = "Tag", Address = "Addr", Description = "Desc" });

        Assert.Empty(result.Tags);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Contains("2", error.Message);
        Assert.Contains("3", error.Message);
    }

    [Fact]
    public void RaggedTrailingColumnsThatArentMappedAreTolerated()
    {
        // A trailing column consistently omitted from every row is a routine
        // Excel export artifact, not corruption. As long as no mapped column
        // falls off the end, every row should still import.
        const string csv = """
            Tag,Addr,Extra
            voltage,10
            current,11
            power,12
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Equal(3, result.Tags.Count);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ARowWithMoreFieldsThanTheHeaderIsReported()
    {
        // A row cannot legitimately carry more columns than the header
        // declares; this is always corruption (e.g. an unescaped delimiter
        // inside a value shifting every later column), regardless of mapping.
        const string csv = """
            Tag,Addr
            voltage,10,extra
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Empty(result.Tags);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Contains("3", error.Message);
        Assert.Contains("2", error.Message);
    }
}
