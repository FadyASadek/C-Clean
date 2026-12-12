using System.ComponentModel;
using System.Windows;
using Cclean.Portable.ViewModels;

namespace Cclean.Portable;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
        _viewModel.RequestShutdown += OnRequestShutdown;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private void OnRequestShutdown(object? sender, EventArgs e) =>
        Application.Current?.Shutdown();

    private void OnWindowClosing(object? sender, CancelEventArgs e) =>
        _viewModel.CancelActiveOperation();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.RequestShutdown -= OnRequestShutdown;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
    }
}
