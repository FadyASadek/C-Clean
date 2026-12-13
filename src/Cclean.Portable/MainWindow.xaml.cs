using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Cclean.Drift;
using Cclean.Portable.ViewModels;

namespace Cclean.Portable;

public sealed class ByteSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long bytes ? DriftAnalyzer.FormatBytes(bytes) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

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
        _viewModel.CancelActiveOperation();
        _viewModel.RequestShutdown -= OnRequestShutdown;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
    }
}
