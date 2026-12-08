using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var viewModel = new MainViewModel(App.Services);
        DataContext = viewModel;

        // Throttled to ~1 Hz by MainViewModel; only redrawn here when the
        // Trend tab is actually the one on screen - a redraw the user cannot
        // see is a wasted one.
        viewModel.BurstRefreshRequested += (_, _) => viewModel.Burst.RenderInto(BurstPlot);

        viewModel.TrendRefreshRequested += (_, _) =>
        {
            if (TrendTab.IsSelected)
            {
                viewModel.Trend?.RenderInto(TrendPlot);
            }
        };
    }

    /// <summary>
    /// TreeView.SelectedItem is read-only and cannot be bound, so the selection is
    /// handed to the view model here; it narrows the Live Values grid.
    /// </summary>
    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.SelectedNode = e.NewValue;
        }
    }

    /// <summary>
    /// The burst runs only while its tab is on screen: switching away hands the bus
    /// back to normal polling. SelectionChanged bubbles up from the combo boxes
    /// inside the tabs too, so only the TabControl's own event is acted on.
    /// </summary>
    private void OnMainTabChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == sender && DataContext is MainViewModel viewModel)
        {
            viewModel.Burst.IsActive = BurstTab.IsSelected;
        }
    }

    private void OnTrendTagChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        (DataContext as ViewModels.MainViewModel)?.Trend?.RenderInto(TrendPlot);
    }

    /// <summary>
    /// A read-only tag's Value cell never enters edit mode at all. Refusing the
    /// edit here rather than rejecting it on commit means the operator is never
    /// invited to type a value that was never going to be accepted.
    /// </summary>
    private void OnValueBeginningEdit(
        object sender, System.Windows.Controls.DataGridBeginningEditEventArgs e)
    {
        // A Bool tag is switched with its button, never typed into.
        if (e.Row.Item is ObservableTag tag && (!tag.IsWritable || tag.IsBool))
        {
            e.Cancel = true;
            return;
        }

        if (e.Row.Item is ObservableTag editing)
        {
            // Seed the editor with what is on screen, so a stray Enter re-sends the
            // current value rather than an empty string. The raw number, not the
            // enum label beside it, so the seed always parses.
            editing.EditValue = editing.RawValue == "—" ? string.Empty : editing.RawValue;
        }
    }

    private void OnValueCellEditEnding(
        object sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != System.Windows.Controls.DataGridEditAction.Commit
            || e.Row.Item is not ObservableTag tag
            || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        // Deferred: showing a modal dialog while the DataGrid is still tearing down
        // its edit state re-enters the grid and leaves the cell stuck in edit mode.
        Dispatcher.BeginInvoke(() => viewModel.CommitWriteCommand.Execute(tag));
    }
}
