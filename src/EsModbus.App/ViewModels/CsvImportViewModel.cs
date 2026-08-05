using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using Microsoft.Win32;

namespace EsModbus.App.ViewModels;

public sealed partial class CsvImportViewModel : ObservableObject
{
    [ObservableProperty]
    private string? filePath;

    [ObservableProperty]
    private string? nameColumn;

    [ObservableProperty]
    private string? addressColumn;

    [ObservableProperty]
    private string? descriptionColumn;

    [ObservableProperty]
    private string? unitColumn;

    [ObservableProperty]
    private string? functionCodeColumn;

    [ObservableProperty]
    private string? dataTypeColumn;

    [ObservableProperty]
    private string? wordOrderColumn;

    [ObservableProperty]
    private string? bitIndexColumn;

    [ObservableProperty]
    private string? scaleColumn;

    [ObservableProperty]
    private string? offsetColumn;

    [ObservableProperty]
    private string? accessColumn;

    [ObservableProperty]
    private string? pollGroupColumn;

    [ObservableProperty]
    private string? stringLengthColumn;

    [ObservableProperty]
    private string? statusMessage;

    [ObservableProperty]
    private bool canImport;

    public ObservableCollection<string> Headers { get; } = [];

    public ObservableCollection<TagDefinition> Preview { get; } = [];

    public ObservableCollection<CsvImportRowError> Errors { get; } = [];

    public IReadOnlyList<TagDefinition>? ImportedTags { get; private set; }

    [RelayCommand]
    public void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        FilePath = dialog.FileName;
        Headers.Clear();

        using var reader = new StreamReader(FilePath);

        foreach (string header in CsvProfileImporter.ReadHeaders(reader))
        {
            Headers.Add(header);
        }

        // Best-effort guesses, so the common case needs no clicking.
        NameColumn ??= Guess("name", "tag", "etiket");
        AddressColumn ??= Guess("address", "addr", "register", "adres");
        UnitColumn ??= Guess("unit", "birim");
        DataTypeColumn ??= Guess("type", "datatype", "tip");
        FunctionCodeColumn ??= Guess("function", "fc");
        ScaleColumn ??= Guess("scale", "factor", "carpan");

        StatusMessage = $"{Headers.Count} columns found. Map at least Name and Address.";
    }

    [RelayCommand]
    public void PreviewImport()
    {
        Preview.Clear();
        Errors.Clear();
        CanImport = false;

        if (FilePath is null || NameColumn is null || AddressColumn is null)
        {
            StatusMessage = "Choose a file and map both Name and Address.";
            return;
        }

        var map = new CsvColumnMap
        {
            Name = NameColumn,
            Address = AddressColumn,
            Description = DescriptionColumn,
            Unit = UnitColumn,
            FunctionCode = FunctionCodeColumn,
            DataType = DataTypeColumn,
            WordOrder = WordOrderColumn,
            BitIndex = BitIndexColumn,
            Scale = ScaleColumn,
            Offset = OffsetColumn,
            Access = AccessColumn,
            PollGroup = PollGroupColumn,
            StringLength = StringLengthColumn,
        };

        try
        {
            using var reader = new StreamReader(FilePath);
            CsvImportResult result = CsvProfileImporter.Import(reader, map);

            foreach (TagDefinition tag in result.Tags)
            {
                Preview.Add(tag);
            }

            foreach (CsvImportRowError error in result.Errors)
            {
                Errors.Add(error);
            }

            CanImport = Preview.Count > 0;
            StatusMessage = $"{Preview.Count} tags ready, {Errors.Count} rows skipped.";
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
        }
    }

    [RelayCommand]
    public void Import()
    {
        if (Preview.Count > 0)
        {
            ImportedTags = [.. Preview];
        }
    }

    private string? Guess(params string[] candidates) =>
        Headers.FirstOrDefault(header =>
            candidates.Any(candidate =>
                header.Contains(candidate, StringComparison.OrdinalIgnoreCase)));
}
