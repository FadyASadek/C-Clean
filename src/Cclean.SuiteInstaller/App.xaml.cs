using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Cclean.SuiteInstaller;

public partial class App : Application
{
    private const string SuiteDisplayName = "Laptop Care Suite Setup";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        SuiteCliOptions cliOptions;
        try
        {
            cliOptions = SuiteCliOptions.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            ReportInvalidStartupArguments(e.Args, ex.Message);
            return;
        }

        SuiteInstallerEngine engine = SuiteInstallerEngine.CreateDefault();
        if (cliOptions.Silent)
        {
            _ = RunSilentInstallAsync(cliOptions, engine);
            return;
        }

        SuiteLocalizationService localization = new(SuiteLocalizationService.DetectDefaultLanguage());
        SuiteViewModel viewModel = new(engine, localization, cliOptions);
        SuiteWindow suiteWindow = new(viewModel);
        MainWindow = suiteWindow;
        suiteWindow.Show();
    }

    private async Task RunSilentInstallAsync(SuiteCliOptions cliOptions, SuiteInstallerEngine engine)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int exitCode = 1;

        try
        {
            SuiteInstallRequest request = cliOptions.ToInstallRequest();
            SuiteInstallResult outcome = await engine.InstallSelectedAsync(request).ConfigureAwait(true);

            exitCode = outcome.AllSucceeded ? 0 : 1;
            if (!outcome.AllSucceeded)
            {
                LogSilentInstallFailures(outcome);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError($"Laptop Care Suite silent setup error: {ex}");
            exitCode = 1;
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private static void LogSilentInstallFailures(SuiteInstallResult outcome)
    {
        foreach (SuiteAppInstallOutcome appOutcome in outcome.AppOutcomes)
        {
            if (!appOutcome.Succeeded)
            {
                Trace.TraceError(
                    $"Laptop Care Suite silent setup failed for {appOutcome.AppId} (exit code {appOutcome.ExitCode}): {appOutcome.ErrorMessage}");
            }
        }
    }

    private void ReportInvalidStartupArguments(string[] args, string errorMessage)
    {
        bool silentRequested = args.Any(arg => string.Equals(arg, "--silent", StringComparison.OrdinalIgnoreCase));
        if (silentRequested)
        {
            Trace.TraceError($"Invalid Laptop Care Suite arguments: {errorMessage}");
        }
        else
        {
            MessageBox.Show(
                errorMessage,
                SuiteDisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Shutdown(1);
    }
}
