using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Cclean.Boundaries;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record PortableStartupOptions(
    bool IsSmokeTest,
    bool IsBackgroundCheck,
    string? ExplicitDataDirectory,
    string? RawTargetProfilePath,
    string? RawTargetUserSid,
    bool ForceBackgroundCheck = false)
{
    public const string SmokeTestArgumentName = "--smoke-test";
    public const string BackgroundCheckArgumentName = "--background-check";
    public const string ForceArgumentName = "--force";
    public const string DataDirectoryArgumentName = "--data-dir";

    public static PortableStartupOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        bool isSmokeTest = false;
        bool isBackgroundCheck = false;
        bool forceBackgroundCheck = false;
        string? explicitDataDirectory = null;

        for (int index = 0; index < args.Count; index++)
        {
            string? current = args[index];
            if (string.IsNullOrWhiteSpace(current))
            {
                continue;
            }

            if (string.Equals(current, SmokeTestArgumentName, StringComparison.OrdinalIgnoreCase))
            {
                isSmokeTest = true;
            }
            else if (string.Equals(current, BackgroundCheckArgumentName, StringComparison.OrdinalIgnoreCase))
            {
                isBackgroundCheck = true;
            }
            else if (string.Equals(current, ForceArgumentName, StringComparison.OrdinalIgnoreCase))
            {
                forceBackgroundCheck = true;
            }
            else if (TryExtractDataDirectoryOption(args, ref index, out string? dataDirectoryCandidate))
            {
                explicitDataDirectory = NormalizeOptionalArgument(dataDirectoryCandidate);
            }
        }

        TargetUserProfileResolver.TryParseCommandLineArgs(
            args,
            out string? rawTargetProfilePath,
            out string? rawTargetUserSid);

        return new PortableStartupOptions(
            IsSmokeTest: isSmokeTest,
            IsBackgroundCheck: isBackgroundCheck,
            ExplicitDataDirectory: explicitDataDirectory,
            RawTargetProfilePath: rawTargetProfilePath,
            RawTargetUserSid: rawTargetUserSid,
            ForceBackgroundCheck: forceBackgroundCheck);
    }

    private static bool TryExtractDataDirectoryOption(
        IReadOnlyList<string> args,
        ref int index,
        out string? dataDirectoryValue)
    {
        dataDirectoryValue = null;
        string current = args[index];

        if (string.Equals(current, DataDirectoryArgumentName, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Count && !IsKnownOptionToken(args[index + 1]))
            {
                index++;
                dataDirectoryValue = args[index];
            }

            return true;
        }

        if (HasEqualsOptionPrefix(current, DataDirectoryArgumentName))
        {
            dataDirectoryValue = current[(DataDirectoryArgumentName.Length + 1)..];
            return true;
        }

        return false;
    }

    private static bool IsKnownOptionToken(string? candidate) =>
        MatchesOptionToken(candidate, SmokeTestArgumentName)
        || MatchesOptionToken(candidate, BackgroundCheckArgumentName)
        || MatchesOptionToken(candidate, ForceArgumentName)
        || MatchesOptionToken(candidate, DataDirectoryArgumentName)
        || MatchesOptionToken(candidate, TargetUserProfileResolver.TargetProfileArgumentName)
        || MatchesOptionToken(candidate, TargetUserProfileResolver.TargetSidArgumentName);

    private static bool MatchesOptionToken(string? candidate, string optionName) =>
        !string.IsNullOrEmpty(candidate)
        && (string.Equals(candidate, optionName, StringComparison.OrdinalIgnoreCase)
            || HasEqualsOptionPrefix(candidate, optionName));

    private static bool HasEqualsOptionPrefix(string candidate, string optionName) =>
        candidate.Length > optionName.Length
        && candidate[optionName.Length] == '='
        && candidate.StartsWith(optionName, StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeOptionalArgument(string? candidate) =>
        string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim();
}

public partial class App : Application
{
    private static readonly TimeSpan ElevationHandoffMutexTimeout = TimeSpan.FromMilliseconds(3500);

    private SingleInstanceGuard? _singleInstanceGuard;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        PortableStartupOptions options = PortableStartupOptions.Parse(e.Args);
        if (options.IsSmokeTest)
        {
            RunSmokeTest(options);
            return;
        }

        if (options.IsBackgroundCheck)
        {
            RunBackgroundCheck(options);
            return;
        }

        LaunchGuiApplication(options);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstanceGuard();
        base.OnExit(e);
    }

    private void RunSmokeTest(PortableStartupOptions options)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            PortableStorageManager storageManager = PortableStorageManager.CreateAutoDetected(
                explicitDataDirectory: options.ExplicitDataDirectory);
            WindowsSystemEnvironmentBoundary systemEnvironment = new();

            bool isHealthy = !string.IsNullOrWhiteSpace(storageManager.DataDirectory)
                && LocalizationCatalog.English.Count > 0
                && LocalizationCatalog.English.Count == LocalizationCatalog.Arabic.Count
                && !string.IsNullOrWhiteSpace(systemEnvironment.GetSystemDriveRoot());

            Shutdown(isHealthy ? 0 : 1);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Portable smoke test failed: {ex.Message}");
            Shutdown(1);
        }
    }

    private void RunBackgroundCheck(PortableStartupOptions options)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            ExecuteBackgroundHealthCheck(options);
            Shutdown(0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            Trace.TraceWarning($"Headless background check encountered non-fatal error: {ex.Message}");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Headless background check failed: {ex.Message}");
            Shutdown(1);
        }
    }

    private static void ExecuteBackgroundHealthCheck(PortableStartupOptions options)
    {
        WindowsFileSystemBoundary fileSystem = new();
        WindowsSystemEnvironmentBoundary systemEnvironment = new();
        PortableStorageManager storageManager = PortableStorageManager.CreateAutoDetected(
            explicitDataDirectory: options.ExplicitDataDirectory);
        PortableLanguage language = ResolveConfiguredLanguage(storageManager, systemEnvironment);

        BackgroundHealthCheckService healthCheckService = new(
            fileSystem,
            systemEnvironment,
            new WindowsTrayNotificationBoundary());
        if (options.ForceBackgroundCheck)
        {
            healthCheckService.RunForcedReadOnlyCheck(storageManager, language);
            return;
        }

        healthCheckService.RunReadOnlyCheck(storageManager, language);
    }

    private void LaunchGuiApplication(PortableStartupOptions options)
    {
        TimeSpan handoffTimeout = !string.IsNullOrWhiteSpace(options.RawTargetProfilePath)
            ? ElevationHandoffMutexTimeout
            : TimeSpan.Zero;

        _singleInstanceGuard = SingleInstanceGuard.TryAcquire(acquireTimeout: handoffTimeout);
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ReleaseSingleInstanceGuard();
            Shutdown(0);
            return;
        }

        MainViewModel viewModel = CreateMainViewModel(options);
        // Subscribe before MainWindow attaches its shutdown handler so the mutex frees before process exit begins.
        viewModel.RequestShutdown += (_, _) => _singleInstanceGuard?.Release();

        MainWindow window = new(viewModel);
        MainWindow = window;
        window.Show();
    }

    private static MainViewModel CreateMainViewModel(PortableStartupOptions options)
    {
        WindowsFileSystemBoundary fileSystem = new();
        WindowsProcessInspector processInspector = new();
        TargetUserProfileOverride? validatedOverride = ResolveValidatedProfileOverride(
            options,
            fileSystem,
            processInspector);

        WindowsSystemEnvironmentBoundary systemEnvironment = new(processInspector, validatedOverride);
        PortableEngineBoundaries boundaries = new(
            fileSystem,
            processInspector,
            new WindowsRecycleBinBoundary(),
            systemEnvironment);

        PortableStorageManager storageManager = PortableStorageManager.CreateAutoDetected(
            explicitDataDirectory: options.ExplicitDataDirectory);
        PortableCleanupEngine engine = new(
            boundaries,
            storageManager,
            v3Boundaries: PortableEngineV3Boundaries.CreateWindowsDefaults(fileSystem, validatedOverride?.UserSid));

        LocalizationService localization = new(ResolveConfiguredLanguage(storageManager, systemEnvironment));
        return new MainViewModel(
            engine,
            storageManager,
            localization,
            new WindowsElevationLauncher(),
            new WpfUserConfirmationPrompt());
    }

    private static PortableLanguage ResolveConfiguredLanguage(
        PortableStorageManager storageManager,
        ISystemEnvironmentBoundary systemEnvironment)
    {
        string systemLanguageCode = systemEnvironment.GetCurrentUiLanguageCode();
        PortableSettings loadedSettings = storageManager.LoadSettings(systemLanguageCode);
        return PortableLanguageParser.Resolve(loadedSettings.LanguageCode, systemLanguageCode);
    }

    private static TargetUserProfileOverride? ResolveValidatedProfileOverride(
        PortableStartupOptions options,
        WindowsFileSystemBoundary fileSystem,
        WindowsProcessInspector processInspector)
    {
        if (string.IsNullOrWhiteSpace(options.RawTargetProfilePath))
        {
            return null;
        }

        WindowsSystemEnvironmentBoundary elevationProbe = new(processInspector);
        if (!elevationProbe.IsElevated())
        {
            return null;
        }

        string systemDriveRoot = elevationProbe.GetSystemDriveRoot();
        return TargetUserProfileResolver.TryValidate(
            options.RawTargetProfilePath,
            options.RawTargetUserSid,
            systemDriveRoot,
            fileSystem,
            out TargetUserProfileOverride? validatedOverride)
            ? validatedOverride
            : null;
    }

    private void ReleaseSingleInstanceGuard()
    {
        SingleInstanceGuard? activeGuard = Interlocked.Exchange(ref _singleInstanceGuard, null);
        activeGuard?.Dispose();
    }
}
