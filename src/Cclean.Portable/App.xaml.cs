using System.Windows;
using Cclean.Boundaries;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Cclean.Safety;

namespace Cclean.Portable;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        MainViewModel viewModel = CreateMainViewModel();
        MainWindow window = new(viewModel);
        MainWindow = window;
        window.Show();
    }

    private static MainViewModel CreateMainViewModel()
    {
        WindowsFileSystemBoundary fileSystem = new();
        WindowsProcessInspector processInspector = new();
        WindowsSystemEnvironmentBoundary systemEnvironment = new(processInspector);
        PortableEngineBoundaries boundaries = new(
            fileSystem,
            processInspector,
            new WindowsRecycleBinBoundary(),
            systemEnvironment);

        PortableStorageManager storageManager = new();
        PortableCleanupEngine engine = new(
            boundaries,
            storageManager,
            v3Boundaries: PortableEngineV3Boundaries.CreateWindowsDefaults(fileSystem));

        string systemLanguageCode = systemEnvironment.GetCurrentUiLanguageCode();
        PortableSettings loadedSettings = storageManager.LoadSettings(systemLanguageCode);
        PortableLanguage initialLanguage = PortableLanguageParser.Resolve(
            loadedSettings.LanguageCode,
            systemLanguageCode);

        LocalizationService localization = new(initialLanguage);
        return new MainViewModel(
            engine,
            storageManager,
            localization,
            new WindowsElevationLauncher(),
            new WpfUserConfirmationPrompt());
    }
}
