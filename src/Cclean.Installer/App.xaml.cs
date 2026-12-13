using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Cclean.Installer;

public sealed record InstallerCliOptions(
    bool Silent,
    bool IsUninstall,
    bool PurgeData,
    string? InstallDirectory,
    string? DataDirectory,
    bool NoDesktopShortcut,
    bool SkipShortcuts,
    bool SkipTask,
    bool SkipRegistry)
{
    public static InstallerCliOptions Parse(string[] args) =>
        Parse(args, Environment.ProcessPath);

    public static InstallerCliOptions Parse(string[] args, string? currentExecutablePath)
    {
        ArgumentNullException.ThrowIfNull(args);

        CliParseAccumulator state = new(DetectUninstallFromExecutableName(currentExecutablePath));
        CliArgumentCursor cursor = new(args);
        while (cursor.MoveNext())
        {
            ApplyCurrentArgument(cursor, state);
        }

        return state.Build();
    }

    public InstallerOptions ToInstallerOptions(string? currentExecutablePath = null) =>
        new()
        {
            InstallDirectory = string.IsNullOrWhiteSpace(InstallDirectory)
                ? InstallerPaths.GetDefaultInstallDirectory()
                : Path.GetFullPath(InstallDirectory),
            DataDirectory = string.IsNullOrWhiteSpace(DataDirectory)
                ? InstallerPaths.GetDefaultDataDirectory()
                : Path.GetFullPath(DataDirectory),
            CreateDesktopShortcut = !NoDesktopShortcut,
            RegisterScheduledTask = !SkipTask,
            SkipShortcuts = SkipShortcuts,
            SkipScheduledTask = SkipTask,
            SkipRegistry = SkipRegistry,
            PurgeUserDataOnUninstall = PurgeData,
            CurrentInstallerExecutablePath = ResolveInstallerSelfPath(currentExecutablePath)
        };

    private static bool DetectUninstallFromExecutableName(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        string fileName = Path.GetFileNameWithoutExtension(executablePath);
        return fileName.Contains("Uninstall", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyCurrentArgument(CliArgumentCursor cursor, CliParseAccumulator state)
    {
        string token = cursor.Current.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        if (cursor.MatchesOption("--install-dir"))
        {
            state.InstallDirectory = cursor.ReadRequiredOptionValue("--install-dir");
            return;
        }

        if (cursor.MatchesOption("--data-dir"))
        {
            state.DataDirectory = cursor.ReadRequiredOptionValue("--data-dir");
            return;
        }

        ApplySwitchFlag(token, state);
    }

    private static void ApplySwitchFlag(string flag, CliParseAccumulator state)
    {
        switch (flag.ToLowerInvariant())
        {
            case "--silent":
                state.Silent = true;
                break;
            case "--uninstall":
                state.IsUninstall = true;
                break;
            case "--purge-data":
                state.PurgeData = true;
                break;
            case "--desktop-shortcut":
                state.NoDesktopShortcut = false;
                break;
            case "--no-desktop-shortcut":
                state.NoDesktopShortcut = true;
                break;
            case "--skip-shortcuts":
                state.SkipShortcuts = true;
                break;
            case "--skip-task":
                state.SkipTask = true;
                break;
            case "--skip-registry":
                state.SkipRegistry = true;
                break;
        }
    }

    private static string? ResolveInstallerSelfPath(string? currentExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(currentExecutablePath))
        {
            return null;
        }

        string fileName = Path.GetFileName(currentExecutablePath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetFullPath(currentExecutablePath);
    }

    private sealed class CliArgumentCursor(string[] args)
    {
        private int _index = -1;

        public string Current => args[_index];

        public bool MoveNext()
        {
            _index++;
            return _index < args.Length;
        }

        public bool MatchesOption(string flagName)
        {
            string token = Current.Trim();
            return string.Equals(token, flagName, StringComparison.OrdinalIgnoreCase)
                || token.StartsWith($"{flagName}=", StringComparison.OrdinalIgnoreCase);
        }

        public string ReadRequiredOptionValue(string flagName)
        {
            string token = Current.Trim();
            string inlinePrefix = $"{flagName}=";
            if (token.StartsWith(inlinePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string inlineValue = token[inlinePrefix.Length..].Trim();
                return string.IsNullOrWhiteSpace(inlineValue)
                    ? throw new ArgumentException($"Option '{flagName}' requires a non-empty directory path.")
                    : inlineValue;
            }

            if (!MoveNext() || string.IsNullOrWhiteSpace(Current))
            {
                throw new ArgumentException($"Option '{flagName}' requires a directory path argument.");
            }

            string nextValue = Current.Trim();
            if (nextValue.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Option '{flagName}' requires a directory path argument before '{nextValue}'.");
            }

            return nextValue;
        }
    }

    private sealed class CliParseAccumulator(bool initialIsUninstall)
    {
        public bool Silent { get; set; }
        public bool IsUninstall { get; set; } = initialIsUninstall;
        public bool PurgeData { get; set; }
        public string? InstallDirectory { get; set; }
        public string? DataDirectory { get; set; }
        public bool NoDesktopShortcut { get; set; }
        public bool SkipShortcuts { get; set; }
        public bool SkipTask { get; set; }
        public bool SkipRegistry { get; set; }

        public InstallerCliOptions Build() =>
            new(
                Silent,
                IsUninstall,
                PurgeData,
                InstallDirectory,
                DataDirectory,
                NoDesktopShortcut,
                SkipShortcuts,
                SkipTask,
                SkipRegistry);
    }
}

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        InstallerCliOptions cliOptions;
        try
        {
            cliOptions = InstallerCliOptions.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            ReportInvalidStartupArguments(e.Args, ex.Message);
            return;
        }

        InstallerEngine engine = InstallerEngine.CreateDefault();
        if (cliOptions.Silent)
        {
            _ = RunSilentOperationAsync(cliOptions, engine);
            return;
        }

        SetupWindow setupWindow = new(cliOptions, engine);
        MainWindow = setupWindow;
        setupWindow.Show();
    }

    private async Task RunSilentOperationAsync(InstallerCliOptions cliOptions, InstallerEngine engine)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int exitCode = 1;

        try
        {
            InstallerOptions options = cliOptions.ToInstallerOptions(Environment.ProcessPath);
            InstallOperationResult outcome = cliOptions.IsUninstall
                ? await engine.UninstallAsync(options).ConfigureAwait(true)
                : await engine.InstallAsync(options).ConfigureAwait(true);

            exitCode = outcome.Succeeded ? 0 : 1;
            if (!outcome.Succeeded)
            {
                Trace.TraceError($"C-Clean silent setup failed: {outcome.ErrorMessage ?? outcome.SummaryMessage}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError($"C-Clean silent setup error: {ex}");
            exitCode = 1;
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private void ReportInvalidStartupArguments(string[] args, string errorMessage)
    {
        bool silentRequested = args.Any(arg => string.Equals(arg, "--silent", StringComparison.OrdinalIgnoreCase));
        if (silentRequested)
        {
            Trace.TraceError($"Invalid C-Clean setup arguments: {errorMessage}");
        }
        else
        {
            MessageBox.Show(
                errorMessage,
                InstallerEngine.AppDisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Shutdown(1);
    }
}
