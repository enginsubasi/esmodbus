using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class ConfirmWriteWindow : Window
{
    public ConfirmWriteWindow(ConfirmWriteViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
