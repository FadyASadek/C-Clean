using System.ComponentModel;
using System.Windows;

namespace Cclean.SuiteInstaller;

public partial class SuiteWindow : Window
{
    private readonly SuiteViewModel _viewModel;

    public SuiteWindow(SuiteViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsInstalling)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.CancelActiveInstallation();
        base.OnClosed(e);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CanCloseWindow)
        {
            Close();
        }
    }
}
