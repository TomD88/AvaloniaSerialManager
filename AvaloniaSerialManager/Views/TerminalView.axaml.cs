using Avalonia.Controls;
using AvaloniaSerialManager.ViewModels;

namespace AvaloniaSerialManager.Views;

public partial class TerminalView : UserControl
{
    private TerminalViewModel? _viewModel;

    public TerminalView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
            _viewModel.Entries.CollectionChanged -= OnEntriesChanged;

        _viewModel = DataContext as TerminalViewModel;

        if (_viewModel is not null)
            _viewModel.Entries.CollectionChanged += OnEntriesChanged;
    }

    private void OnEntriesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel is not { AutoScroll: true } || OutputList.ItemCount == 0)
            return;

        OutputList.ScrollIntoView(OutputList.ItemCount - 1);
    }
}
