using Avalonia.Headless;
using AvaloniaSerialManager.Services;
using AvaloniaSerialManager.ViewModels;
using AvaloniaSerialManager.Views;

namespace AvaloniaSerialManager.Tests;

/// <summary>
/// Regression tests for the terminal view wiring.
/// The view used to declare its own <c>InitializeComponent</c>, which skipped the
/// generated field assignment: <c>x:Name</c> controls stayed null and the first
/// terminal entry threw a <see cref="NullReferenceException"/> from the
/// <c>CollectionChanged</c> handler, killing the dispatcher.
/// </summary>
public sealed class TerminalViewTests
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() =>
        HeadlessUnitTestSession.StartNew(typeof(Program)));

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static async Task RunOnUiThread(Action action)
    {
        await Gate.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Session.Value.Dispatch(action, timeout.Token);
        }
        finally
        {
            Gate.Release();
        }
    }

    [Fact]
    public async Task AddingEntriesToAnAttachedViewDoesNotThrow()
    {
        await RunOnUiThread(() =>
        {
            var viewModel = new TerminalViewModel(new SerialPortService());
            _ = new TerminalView { DataContext = viewModel };

            viewModel.AddSystem("Connesso a /dev/pts/3");
            viewModel.AddSystem("seconda riga");

            Assert.Equal(2, viewModel.Entries.Count);
        });
    }

    [Fact]
    public async Task ClearingAndRefillingTheTerminalKeepsTheViewUsable()
    {
        await RunOnUiThread(() =>
        {
            var viewModel = new TerminalViewModel(new SerialPortService());
            _ = new TerminalView { DataContext = viewModel };

            viewModel.AddSystem("prima");
            viewModel.Clear();
            viewModel.AddSystem("dopo il clear");

            Assert.Single(viewModel.Entries);
        });
    }
}
