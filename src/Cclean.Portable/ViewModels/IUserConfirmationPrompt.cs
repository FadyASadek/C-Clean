using System.Windows;

namespace Cclean.Portable.ViewModels;

public interface IUserConfirmationPrompt
{
    bool Confirm(string title, string message);
}

public sealed class WpfUserConfirmationPrompt : IUserConfirmationPrompt
{
    public bool Confirm(string title, string message) =>
        MessageBox.Show(
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
}
