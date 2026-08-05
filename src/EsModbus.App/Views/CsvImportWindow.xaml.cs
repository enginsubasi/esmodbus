using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class CsvImportWindow : Window
{
    public CsvImportWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public CsvImportViewModel ViewModel { get; } = new();

    private void OnImport(object sender, RoutedEventArgs e)
    {
        ViewModel.ImportCommand.Execute(null);

        if (ViewModel.ImportedTags is not null)
        {
            DialogResult = true;
        }
    }
}
