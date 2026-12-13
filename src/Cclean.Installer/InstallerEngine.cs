using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Cclean.Installer;

public static class AutoTrackingModes
{
    public const string None = "None";
    public const string HkcuRun = "HkcuRun";
    public const string HkcuRunAndScheduledTask = "HkcuRun+ScheduledTask";
}

public sealed record UninstallRegistrationInfo(
    string AppKeyName,
    string DisplayName,
    string DisplayVersion,
    string Publisher,
    string InstallLocation,
    string DisplayIcon,
    string UninstallString,
    string QuietUninstallString,
    int EstimatedSizeKilobytes,
    int NoModify = 1,
    int NoRepair = 1,
    string AutoTrackingMode = AutoTrackingModes.None);

public interface IUninstallRegistryBoundary
{
    void RegisterPerUserUninstall(UninstallRegistrationInfo registration);
    void RemovePerUserUninstall(string appKeyName);
}

public interface IShortcutBoundary
{
    void CreateShortcut(
        string shortcutPath,
        string targetExePath,
        string workingDirectory,
        string description,
        string iconPath);

    void DeleteShortcut(string shortcutPath);
}

public interface IUserRunRegistryBoundary
{
    void RegisterRunCommand(string valueName, string commandLine);
    void RemoveRunCommand(string valueName);
    bool IsRunCommandRegistered(string valueName);
}

public interface IScheduledTaskBoundary
{
    void RegisterTask(string taskName, string taskXmlContent);
    void UnregisterTask(string taskName);
    bool IsTaskRegistered(string taskName);
}

public interface IPayloadProvider
{
    Task ExtractAppExecutableAsync(string destinationExePath, CancellationToken cancellationToken);
}

public sealed record InstallerBoundaries(
    IPayloadProvider PayloadProvider,
    IUninstallRegistryBoundary RegistryBoundary,
    IShortcutBoundary ShortcutBoundary,
    IUserRunRegistryBoundary UserRunRegistryBoundary,
    IScheduledTaskBoundary ScheduledTaskBoundary);

public sealed record InstallerOptions
{
    public string InstallDirectory { get; init; } = InstallerPaths.GetDefaultInstallDirectory();
    public string DataDirectory { get; init; } = InstallerPaths.GetDefaultDataDirectory();
    public string StartMenuShortcutPath { get; init; } = InstallerPaths.GetDefaultStartMenuShortcutPath();
    public string DesktopShortcutPath { get; init; } = InstallerPaths.GetDefaultDesktopShortcutPath();
    public bool CreateDesktopShortcut { get; init; } = true;
    public bool RegisterScheduledTask { get; init; } = true;
    public bool SkipShortcuts { get; init; }
    public bool SkipScheduledTask { get; init; }
    public bool SkipRegistry { get; init; }
    public bool PurgeUserDataOnUninstall { get; init; }
    public string? CurrentInstallerExecutablePath { get; init; }
}

public sealed record InstallOperationResult(
    bool Succeeded,
    string InstalledExecutablePath,
    string InstallDirectory,
    string DataDirectory,
    bool ShortcutsCreated,
    bool RegistryRegistered,
    bool ScheduledTaskRegistered,
    bool DataPurged,
    string SummaryMessage,
    string? ErrorMessage = null,
    bool AutoStartRunRegistered = false,
    string AutoTrackingMode = AutoTrackingModes.None);

public static class InstallerPaths
{
    public static string GetDefaultInstallDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Programs", "CClean");
    }

    public static string GetDefaultDataDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "CClean");
    }

    public static string GetDefaultStartMenuShortcutPath()
    {
        string programsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programsDirectory))
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            programsDirectory = Path.Combine(appData, "Microsoft", "Windows", "Start Menu", "Programs");
        }

        return Path.Combine(programsDirectory, "C-Clean.lnk");
    }

    public static string GetDefaultDesktopShortcutPath()
    {
        string desktopDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktopDirectory))
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            desktopDirectory = Path.Combine(userProfile, "Desktop");
        }

        return Path.Combine(desktopDirectory, "C-Clean.lnk");
    }
}

public sealed class WindowsUninstallRegistryBoundary : IUninstallRegistryBoundary
{
    private const string UninstallRegistryBasePath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public void RegisterPerUserUninstall(UninstallRegistrationInfo registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentException.ThrowIfNullOrWhiteSpace(registration.AppKeyName);

        string subKeyPath = $"{UninstallRegistryBasePath}\\{registration.AppKeyName}";
        using RegistryKey appKey = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Unable to create registry key 'HKCU\\{subKeyPath}'.");

        WriteRegistrationValues(appKey, registration);
    }

    public void RemovePerUserUninstall(string appKeyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKeyName);

        using RegistryKey? parentKey = Registry.CurrentUser.OpenSubKey(UninstallRegistryBasePath, writable: true);
        parentKey?.DeleteSubKeyTree(appKeyName, throwOnMissingSubKey: false);
    }

    private static void WriteRegistrationValues(RegistryKey appKey, UninstallRegistrationInfo registration)
    {
        appKey.SetValue("DisplayName", registration.DisplayName, RegistryValueKind.String);
        appKey.SetValue("DisplayVersion", registration.DisplayVersion, RegistryValueKind.String);
        appKey.SetValue("Publisher", registration.Publisher, RegistryValueKind.String);
        appKey.SetValue("InstallLocation", registration.InstallLocation, RegistryValueKind.String);
        appKey.SetValue("DisplayIcon", registration.DisplayIcon, RegistryValueKind.String);
        appKey.SetValue("UninstallString", registration.UninstallString, RegistryValueKind.String);
        appKey.SetValue("QuietUninstallString", registration.QuietUninstallString, RegistryValueKind.String);
        appKey.SetValue("EstimatedSize", Math.Max(1, registration.EstimatedSizeKilobytes), RegistryValueKind.DWord);
        appKey.SetValue("NoModify", registration.NoModify, RegistryValueKind.DWord);
        appKey.SetValue("NoRepair", registration.NoRepair, RegistryValueKind.DWord);
        appKey.SetValue("AutoTrackingMode", registration.AutoTrackingMode, RegistryValueKind.String);
    }
}

public sealed class WindowsUserRunRegistryBoundary : IUserRunRegistryBoundary
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public void RegisterRunCommand(string valueName, string commandLine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLine);

        using RegistryKey runKey = Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true)
            ?? throw new InvalidOperationException($"Unable to open registry key 'HKCU\\{RunRegistryPath}'.");

        runKey.SetValue(valueName, commandLine, RegistryValueKind.String);
    }

    public void RemoveRunCommand(string valueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);

        using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
        runKey?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public bool IsRunCommandRegistered(string valueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);

        using RegistryKey? runKey = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
        return runKey?.GetValue(valueName) is string registeredCommand
            && !string.IsNullOrWhiteSpace(registeredCommand);
    }
}

public sealed class WindowsScheduledTaskBoundary : IScheduledTaskBoundary
{
    private const int SchtasksTimeoutMilliseconds = 15_000;

    public void RegisterTask(string taskName, string taskXmlContent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskName);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskXmlContent);

        string temporaryXmlPath = Path.Combine(
            Path.GetTempPath(),
            $"CClean-Task-{Guid.NewGuid():N}.xml");

        try
        {
            Encoding xmlEncoding = ResolveXmlFileEncoding(taskXmlContent);
            File.WriteAllText(temporaryXmlPath, taskXmlContent, xmlEncoding);

            SchtasksExecutionOutcome execution = RunSchtasks("/Create", "/TN", taskName, "/XML", temporaryXmlPath, "/F");
            if (execution.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Failed to register scheduled task '{taskName}' (exit code {execution.ExitCode}): {execution.DiagnosticOutput}");
            }
        }
        finally
        {
            TryDeleteTemporaryXml(temporaryXmlPath);
        }
    }

    public void UnregisterTask(string taskName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskName);

        if (!IsTaskRegistered(taskName))
        {
            return;
        }

        SchtasksExecutionOutcome execution = RunSchtasks("/Delete", "/TN", taskName, "/F");
        if (execution.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Failed to remove scheduled task '{taskName}' (exit code {execution.ExitCode}): {execution.DiagnosticOutput}");
        }
    }

    public bool IsTaskRegistered(string taskName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskName);

        SchtasksExecutionOutcome execution = RunSchtasks("/Query", "/TN", taskName);
        return execution.ExitCode == 0;
    }

    private static Encoding ResolveXmlFileEncoding(string taskXmlContent)
    {
        int declarationEnd = taskXmlContent.IndexOf("?>", StringComparison.Ordinal);
        bool declaresUtf8 = declarationEnd > 0
            && taskXmlContent.AsSpan(0, declarationEnd)
                .Contains("utf-8", StringComparison.OrdinalIgnoreCase);

        return declaresUtf8
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            : new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
    }

    private static SchtasksExecutionOutcome RunSchtasks(params string[] arguments)
    {
        ProcessStartInfo startInfo = CreateSchtasksStartInfo(arguments);
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start schtasks.exe.");

        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync();
        string standardOutput = process.StandardOutput.ReadToEnd();

        if (!process.WaitForExit(SchtasksTimeoutMilliseconds))
        {
            TryKillProcess(process);
            throw new InvalidOperationException("schtasks.exe timed out before completing.");
        }

        string standardError = standardErrorTask.GetAwaiter().GetResult();
        string diagnostics = string.IsNullOrWhiteSpace(standardError) ? standardOutput.Trim() : standardError.Trim();
        return new SchtasksExecutionOutcome(process.ExitCode, diagnostics);
    }

    private static ProcessStartInfo CreateSchtasksStartInfo(string[] arguments)
    {
        ProcessStartInfo startInfo = new("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning($"Unable to terminate timed-out schtasks.exe process: {ex.Message}");
        }
    }

    private static void TryDeleteTemporaryXml(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Unable to delete temporary scheduled task XML '{filePath}': {ex.Message}");
        }
    }

    private readonly record struct SchtasksExecutionOutcome(int ExitCode, string DiagnosticOutput);
}

public sealed class EmbeddedPayloadProvider : IPayloadProvider
{
    public const string EmbeddedPayloadResourceName = "Cclean.Installer.Payload.CClean.exe";

    private readonly Assembly _payloadAssembly;
    private readonly string? _fallbackPayloadPath;

    public EmbeddedPayloadProvider(string? fallbackPayloadPath = null, Assembly? payloadAssembly = null)
    {
        _fallbackPayloadPath = string.IsNullOrWhiteSpace(fallbackPayloadPath)
            ? null
            : Path.GetFullPath(fallbackPayloadPath);
        _payloadAssembly = payloadAssembly ?? Assembly.GetExecutingAssembly();
    }

    public async Task ExtractAppExecutableAsync(string destinationExePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationExePath);

        string fullDestinationPath = Path.GetFullPath(destinationExePath);
        using Stream? embeddedStream = _payloadAssembly.GetManifestResourceStream(EmbeddedPayloadResourceName);
        if (embeddedStream is not null)
        {
            EnsureParentDirectory(fullDestinationPath);
            await WriteStreamAtomicallyAsync(embeddedStream, fullDestinationPath, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_fallbackPayloadPath) && File.Exists(_fallbackPayloadPath))
        {
            EnsureParentDirectory(fullDestinationPath);
            await using FileStream fallbackStream = new(
                _fallbackPayloadPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81_920,
                useAsync: true);
            await WriteStreamAtomicallyAsync(fallbackStream, fullDestinationPath, cancellationToken).ConfigureAwait(false);
            return;
        }

        throw new InvalidOperationException(
            $"Embedded application payload '{EmbeddedPayloadResourceName}' was not found. Build the setup package with scripts/build-installer.ps1.");
    }

    private static void EnsureParentDirectory(string fullDestinationPath)
    {
        string? parentDirectory = Path.GetDirectoryName(fullDestinationPath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }
    }

    private static async Task WriteStreamAtomicallyAsync(
        Stream sourceStream,
        string fullDestinationPath,
        CancellationToken cancellationToken)
    {
        string stagingPath = $"{fullDestinationPath}.{Guid.NewGuid():N}.part";
        try
        {
            await using (FileStream destinationStream = new(
                stagingPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81_920,
                useAsync: true))
            {
                await sourceStream.CopyToAsync(destinationStream, cancellationToken).ConfigureAwait(false);
                await destinationStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(stagingPath, fullDestinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteStagingFile(stagingPath);
            throw;
        }
    }

    private static void TryDeleteStagingFile(string stagingPath)
    {
        try
        {
            if (File.Exists(stagingPath))
            {
                File.Delete(stagingPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Unable to delete payload staging file '{stagingPath}': {ex.Message}");
        }
    }
}

public sealed class InstallerEngine
{
    public const string AppDisplayName = "C-Clean";
    public const string AppDescription = "C-Clean - Smart Safe Windows Disk Cleaner & Space Inspector";
    public const string AppVersion = "4.1.1";
    public const string AppPublisher = "Fady Ashraf";
    public const string UninstallRegistryKeyName = "CClean";
    public const string ScheduledTaskName = "CClean-AutoHealthCheck";
    public const string AutoStartRunValueName = "CClean-AutoHealthCheck";
    public const string AutoStartRunArgument = "--background-check";
    public const string InstalledAppExecutableName = "CClean.exe";
    public const string UninstallerExecutableName = "Uninstall-CClean.exe";
    public const string EmbeddedPayloadResourceName = EmbeddedPayloadProvider.EmbeddedPayloadResourceName;
    public const string PortableMarkerFileName = "portable.marker";
    public const string ScheduledTaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static readonly Environment.SpecialFolder[] ProtectedPurgeFolders =
    [
        Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolder.CommonApplicationData,
        Environment.SpecialFolder.Windows,
        Environment.SpecialFolder.System,
        Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.DesktopDirectory,
        Environment.SpecialFolder.MyDocuments
    ];

    private readonly IPayloadProvider _payloadProvider;
    private readonly IUninstallRegistryBoundary _registryBoundary;
    private readonly IShortcutBoundary _shortcutBoundary;
    private readonly IUserRunRegistryBoundary _userRunRegistryBoundary;
    private readonly IScheduledTaskBoundary _scheduledTaskBoundary;

    public InstallerEngine(InstallerBoundaries boundaries)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        _payloadProvider = boundaries.PayloadProvider
            ?? throw new ArgumentNullException(nameof(boundaries), "PayloadProvider must not be null.");
        _registryBoundary = boundaries.RegistryBoundary
            ?? throw new ArgumentNullException(nameof(boundaries), "RegistryBoundary must not be null.");
        _shortcutBoundary = boundaries.ShortcutBoundary
            ?? throw new ArgumentNullException(nameof(boundaries), "ShortcutBoundary must not be null.");
        _userRunRegistryBoundary = boundaries.UserRunRegistryBoundary
            ?? throw new ArgumentNullException(nameof(boundaries), "UserRunRegistryBoundary must not be null.");
        _scheduledTaskBoundary = boundaries.ScheduledTaskBoundary
            ?? throw new ArgumentNullException(nameof(boundaries), "ScheduledTaskBoundary must not be null.");
    }

    public static InstallerEngine CreateDefault(string? fallbackPayloadPath = null) =>
        new(new InstallerBoundaries(
            new EmbeddedPayloadProvider(fallbackPayloadPath),
            new WindowsUninstallRegistryBoundary(),
            new NativeShortcutCreator(),
            new WindowsUserRunRegistryBoundary(),
            new WindowsScheduledTaskBoundary()));

    public static string BuildAutoStartRunCommand(string installedExePath)
    {
        if (string.IsNullOrWhiteSpace(installedExePath))
        {
            throw new ArgumentException("Installed executable path cannot be null or whitespace.", nameof(installedExePath));
        }

        if (installedExePath.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException(
                "Installed executable path cannot contain quotes or control characters.",
                nameof(installedExePath));
        }

        return $"\"{installedExePath}\" {AutoStartRunArgument}";
    }

    public static string BuildScheduledTaskXml(string installedExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installedExePath);

        XNamespace taskNs = ScheduledTaskNamespace;
        XDocument document = new(
            new XDeclaration("1.0", "UTF-16", standalone: null),
            new XElement(
                taskNs + "Task",
                new XAttribute("version", "1.2"),
                BuildRegistrationInfoElement(taskNs),
                BuildTriggersElement(taskNs),
                BuildPrincipalsElement(taskNs),
                BuildSettingsElement(taskNs),
                BuildActionsElement(taskNs, installedExePath)));

        using StringWriter writer = new(CultureInfo.InvariantCulture);
        document.Save(writer);
        return writer.ToString();
    }

    public async Task<InstallOperationResult> InstallAsync(
        InstallerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        (string installDirectory, string dataDirectory) = ResolveValidatedDirectories(options);

        string installedExePath = Path.Combine(installDirectory, InstalledAppExecutableName);
        string uninstallerExePath = Path.Combine(installDirectory, UninstallerExecutableName);
        InstallRollbackState rollback = new(installDirectory, dataDirectory, installedExePath, uninstallerExePath);

        try
        {
            return await ExecuteInstallStepsAsync(options, rollback, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RollbackInstall(options, rollback);
            throw;
        }
        catch (Exception ex)
        {
            RollbackInstall(options, rollback);
            return CreateFailedResult(
                rollback,
                "Installation failed and partial changes were rolled back.",
                ex.Message);
        }
    }

    public Task<InstallOperationResult> UninstallAsync(
        InstallerOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        (string installDirectory, string dataDirectory) = ResolveValidatedDirectories(options);
        string installedExePath = Path.Combine(installDirectory, InstalledAppExecutableName);
        string uninstallerExePath = Path.Combine(installDirectory, UninstallerExecutableName);
        InstallRollbackState locations = new(installDirectory, dataDirectory, installedExePath, uninstallerExePath);

        try
        {
            return Task.FromResult(ExecuteUninstallSteps(options, locations));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(CreateFailedResult(locations, "Uninstallation failed.", ex.Message));
        }
    }

    private async Task<InstallOperationResult> ExecuteInstallStepsAsync(
        InstallerOptions options,
        InstallRollbackState rollback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateTargetDirectories(rollback);

        rollback.AppExecutableExtracted = true;
        await _payloadProvider
            .ExtractAppExecutableAsync(rollback.InstalledExePath, cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        rollback.UninstallerCopied = CopyUninstallerExecutable(
            options.CurrentInstallerExecutablePath,
            rollback.UninstallerExePath);

        cancellationToken.ThrowIfCancellationRequested();
        bool shortcutsCreated = CreateConfiguredShortcuts(options, rollback);
        cancellationToken.ThrowIfCancellationRequested();
        AutoTrackingOutcome autoTracking = RegisterAutoTrackingIfEnabled(options, rollback);
        cancellationToken.ThrowIfCancellationRequested();
        bool registryRegistered = RegisterUninstallEntryIfEnabled(options, rollback, autoTracking.Mode);

        DeleteFileIfExists(Path.Combine(rollback.InstallDirectory, PortableMarkerFileName));

        return new InstallOperationResult(
            Succeeded: true,
            InstalledExecutablePath: rollback.InstalledExePath,
            InstallDirectory: rollback.InstallDirectory,
            DataDirectory: rollback.DataDirectory,
            ShortcutsCreated: shortcutsCreated,
            RegistryRegistered: registryRegistered,
            ScheduledTaskRegistered: autoTracking.ScheduledTaskRegistered,
            DataPurged: false,
            SummaryMessage: $"C-Clean installed to {rollback.InstallDirectory}.",
            ErrorMessage: null,
            AutoStartRunRegistered: autoTracking.AutoStartRunRegistered,
            AutoTrackingMode: autoTracking.Mode);
    }

    private static void CreateTargetDirectories(InstallRollbackState rollback)
    {
        rollback.InstallDirectoryCreatedByInstaller = !Directory.Exists(rollback.InstallDirectory);
        rollback.DataDirectoryCreatedByInstaller = !Directory.Exists(rollback.DataDirectory);
        Directory.CreateDirectory(rollback.InstallDirectory);
        Directory.CreateDirectory(rollback.DataDirectory);
    }

    private InstallOperationResult ExecuteUninstallSteps(
        InstallerOptions options,
        InstallRollbackState locations)
    {
        if (options.PurgeUserDataOnUninstall)
        {
            ValidatePurgeTarget(locations.DataDirectory);
        }

        RemoveOsIntegrations(options);

        bool uninstallerRetainedBecauseRunning = RemoveInstalledFiles(
            locations.InstallDirectory,
            locations.InstalledExePath,
            options.CurrentInstallerExecutablePath);

        bool dataPurged = PurgeDataDirectoryIfRequested(locations.DataDirectory, options.PurgeUserDataOnUninstall);
        string summary = BuildUninstallSummary(uninstallerRetainedBecauseRunning, dataPurged);

        return new InstallOperationResult(
            Succeeded: true,
            InstalledExecutablePath: locations.InstalledExePath,
            InstallDirectory: locations.InstallDirectory,
            DataDirectory: locations.DataDirectory,
            ShortcutsCreated: false,
            RegistryRegistered: false,
            ScheduledTaskRegistered: false,
            DataPurged: dataPurged,
            SummaryMessage: summary);
    }

    private void RemoveOsIntegrations(InstallerOptions options)
    {
        if (!options.SkipScheduledTask)
        {
            _userRunRegistryBoundary.RemoveRunCommand(AutoStartRunValueName);
            TryUnregisterBestEffortScheduledTask();
        }

        if (!options.SkipShortcuts)
        {
            _shortcutBoundary.DeleteShortcut(options.StartMenuShortcutPath);
            _shortcutBoundary.DeleteShortcut(options.DesktopShortcutPath);
        }

        if (!options.SkipRegistry)
        {
            _registryBoundary.RemovePerUserUninstall(UninstallRegistryKeyName);
        }
    }

    private void TryUnregisterBestEffortScheduledTask()
    {
        try
        {
            _scheduledTaskBoundary.UnregisterTask(ScheduledTaskName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or Win32Exception or IOException)
        {
            // Standard user accounts may get Access Denied from schtasks.exe; never fail uninstall over the optional task.
            Trace.TraceWarning($"Optional periodic scheduled task removal skipped: {ex.Message}");
        }
    }

    private static InstallOperationResult CreateFailedResult(
        InstallRollbackState locations,
        string summaryMessage,
        string errorMessage) =>
        new(
            Succeeded: false,
            InstalledExecutablePath: locations.InstalledExePath,
            InstallDirectory: locations.InstallDirectory,
            DataDirectory: locations.DataDirectory,
            ShortcutsCreated: false,
            RegistryRegistered: false,
            ScheduledTaskRegistered: false,
            DataPurged: false,
            SummaryMessage: summaryMessage,
            ErrorMessage: errorMessage);

    private bool CreateConfiguredShortcuts(InstallerOptions options, InstallRollbackState rollback)
    {
        if (options.SkipShortcuts)
        {
            return false;
        }

        string iconLocation = $"{rollback.InstalledExePath},0";
        _shortcutBoundary.CreateShortcut(
            options.StartMenuShortcutPath,
            rollback.InstalledExePath,
            rollback.InstallDirectory,
            AppDescription,
            iconLocation);
        rollback.StartMenuShortcutCreated = true;

        if (options.CreateDesktopShortcut)
        {
            _shortcutBoundary.CreateShortcut(
                options.DesktopShortcutPath,
                rollback.InstalledExePath,
                rollback.InstallDirectory,
                AppDescription,
                iconLocation);
            rollback.DesktopShortcutCreated = true;
        }

        return true;
    }

    private bool RegisterUninstallEntryIfEnabled(
        InstallerOptions options,
        InstallRollbackState rollback,
        string autoTrackingMode)
    {
        if (options.SkipRegistry)
        {
            return false;
        }

        int estimatedKilobytes = CalculateInstalledSizeKilobytes(
            rollback.InstalledExePath,
            rollback.UninstallerExePath);

        UninstallRegistrationInfo registration = new(
            AppKeyName: UninstallRegistryKeyName,
            DisplayName: AppDisplayName,
            DisplayVersion: AppVersion,
            Publisher: AppPublisher,
            InstallLocation: rollback.InstallDirectory,
            DisplayIcon: $"{rollback.InstalledExePath},0",
            UninstallString: $"\"{rollback.UninstallerExePath}\" --uninstall",
            QuietUninstallString: $"\"{rollback.UninstallerExePath}\" --uninstall --silent",
            EstimatedSizeKilobytes: estimatedKilobytes,
            AutoTrackingMode: autoTrackingMode);

        _registryBoundary.RegisterPerUserUninstall(registration);
        rollback.RegistryRegistered = true;
        return true;
    }

    private AutoTrackingOutcome RegisterAutoTrackingIfEnabled(InstallerOptions options, InstallRollbackState rollback)
    {
        if (!options.RegisterScheduledTask || options.SkipScheduledTask)
        {
            return new AutoTrackingOutcome(false, false, AutoTrackingModes.None);
        }

        string runCommand = BuildAutoStartRunCommand(rollback.InstalledExePath);
        _userRunRegistryBoundary.RegisterRunCommand(AutoStartRunValueName, runCommand);
        rollback.AutoStartRunRegistered = true;

        bool scheduledTaskRegistered = TryRegisterBestEffortScheduledTask(rollback);
        string mode = scheduledTaskRegistered
            ? AutoTrackingModes.HkcuRunAndScheduledTask
            : AutoTrackingModes.HkcuRun;

        return new AutoTrackingOutcome(true, scheduledTaskRegistered, mode);
    }

    private bool TryRegisterBestEffortScheduledTask(InstallRollbackState rollback)
    {
        try
        {
            string taskXml = BuildScheduledTaskXml(rollback.InstalledExePath);
            _scheduledTaskBoundary.RegisterTask(ScheduledTaskName, taskXml);
            rollback.ScheduledTaskRegistered = true;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or Win32Exception or IOException)
        {
            // Standard user accounts may lack Task Scheduler write access; HKCU\Run already provides zero-Admin logon checks.
            Trace.TraceWarning($"Optional periodic scheduled task registration skipped: {ex.Message}");
            return false;
        }
    }

    private void RollbackInstall(InstallerOptions options, InstallRollbackState rollback)
    {
        if (rollback.RegistryRegistered)
        {
            TryRollbackStep(() => _registryBoundary.RemovePerUserUninstall(UninstallRegistryKeyName));
        }

        if (rollback.ScheduledTaskRegistered)
        {
            TryRollbackStep(() => _scheduledTaskBoundary.UnregisterTask(ScheduledTaskName));
        }

        if (rollback.AutoStartRunRegistered)
        {
            TryRollbackStep(() => _userRunRegistryBoundary.RemoveRunCommand(AutoStartRunValueName));
        }

        if (rollback.DesktopShortcutCreated)
        {
            TryRollbackStep(() => _shortcutBoundary.DeleteShortcut(options.DesktopShortcutPath));
        }

        if (rollback.StartMenuShortcutCreated)
        {
            TryRollbackStep(() => _shortcutBoundary.DeleteShortcut(options.StartMenuShortcutPath));
        }

        RollbackInstalledFiles(rollback);
    }

    private static void RollbackInstalledFiles(InstallRollbackState rollback)
    {
        if (rollback.UninstallerCopied)
        {
            TryRollbackStep(() => DeleteFileIfExists(rollback.UninstallerExePath));
        }

        if (rollback.AppExecutableExtracted)
        {
            TryRollbackStep(() => DeleteFileIfExists(rollback.InstalledExePath));
        }

        if (rollback.InstallDirectoryCreatedByInstaller)
        {
            TryRollbackStep(() => DeleteDirectoryIfEmpty(rollback.InstallDirectory));
        }

        if (rollback.DataDirectoryCreatedByInstaller)
        {
            TryRollbackStep(() => DeleteDirectoryIfEmpty(rollback.DataDirectory));
        }
    }

    private static bool CopyUninstallerExecutable(string? currentInstallerPath, string destinationUninstallerPath)
    {
        if (string.IsNullOrWhiteSpace(currentInstallerPath))
        {
            return false;
        }

        string fullSourcePath = Path.GetFullPath(currentInstallerPath);
        if (!File.Exists(fullSourcePath) || AreSameFilePath(fullSourcePath, destinationUninstallerPath))
        {
            return false;
        }

        File.Copy(fullSourcePath, destinationUninstallerPath, overwrite: true);
        return true;
    }

    private static bool RemoveInstalledFiles(
        string installDirectory,
        string installedExePath,
        string? currentProcessExecutablePath)
    {
        DeleteFileIfExists(installedExePath);

        string uninstallerExePath = Path.Combine(installDirectory, UninstallerExecutableName);
        bool runningFromInstalledUninstaller = !string.IsNullOrWhiteSpace(currentProcessExecutablePath)
            && AreSameFilePath(currentProcessExecutablePath, uninstallerExePath);

        if (!runningFromInstalledUninstaller)
        {
            DeleteFileIfExists(uninstallerExePath);
            DeleteDirectoryIfEmpty(installDirectory);
            return false;
        }

        return File.Exists(uninstallerExePath);
    }

    private static bool PurgeDataDirectoryIfRequested(string dataDirectory, bool purgeRequested)
    {
        if (!purgeRequested)
        {
            return false;
        }

        ValidatePurgeTarget(dataDirectory);
        if (!Directory.Exists(dataDirectory))
        {
            return false;
        }

        Directory.Delete(dataDirectory, recursive: true);
        return true;
    }

    private static void ValidatePurgeTarget(string dataDirectory)
    {
        string normalizedTarget = NormalizeDirectoryForComparison(dataDirectory);
        if (MatchesDirectory(normalizedTarget, Path.GetPathRoot(dataDirectory)))
        {
            throw new InvalidOperationException($"Refusing to delete drive root '{dataDirectory}'.");
        }

        if (IsProtectedSystemOrProfileDirectory(normalizedTarget))
        {
            throw new InvalidOperationException($"Refusing to delete protected system or profile directory '{dataDirectory}'.");
        }
    }

    private static bool IsProtectedSystemOrProfileDirectory(string normalizedTarget)
    {
        if (MatchesDirectory(normalizedTarget, Path.GetTempPath()))
        {
            return true;
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? usersRoot = string.IsNullOrWhiteSpace(userProfile) ? null : Path.GetDirectoryName(userProfile);
        if (MatchesDirectory(normalizedTarget, usersRoot))
        {
            return true;
        }

        foreach (Environment.SpecialFolder folder in ProtectedPurgeFolders)
        {
            if (MatchesDirectory(normalizedTarget, Environment.GetFolderPath(folder)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesDirectory(string normalizedTarget, string? candidateDirectory) =>
        !string.IsNullOrWhiteSpace(candidateDirectory)
        && string.Equals(
            normalizedTarget,
            NormalizeDirectoryForComparison(candidateDirectory),
            StringComparison.OrdinalIgnoreCase);

    private static string NormalizeDirectoryForComparison(string directoryPath) =>
        Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string BuildUninstallSummary(bool uninstallerRetained, bool dataPurged)
    {
        string dataStatus = dataPurged
            ? "Saved C-Clean data (cclean.db, settings.json, logs) was permanently removed."
            : "Saved C-Clean data (cclean.db, settings.json, logs) was preserved.";

        return uninstallerRetained
            ? $"C-Clean was removed. You may delete the remaining uninstaller file after closing this window. {dataStatus}"
            : $"C-Clean was uninstalled. {dataStatus}";
    }

    private static (string InstallDirectory, string DataDirectory) ResolveValidatedDirectories(InstallerOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.InstallDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DataDirectory);
        return (Path.GetFullPath(options.InstallDirectory), Path.GetFullPath(options.DataDirectory));
    }

    private static int CalculateInstalledSizeKilobytes(string installedExePath, string uninstallerExePath)
    {
        long totalBytes = GetFileLengthOrZero(installedExePath) + GetFileLengthOrZero(uninstallerExePath);
        return Math.Max(1, (int)Math.Min(int.MaxValue, Math.Ceiling(totalBytes / 1024.0)));
    }

    private static long GetFileLengthOrZero(string filePath) =>
        File.Exists(filePath) ? new FileInfo(filePath).Length : 0;

    private static bool AreSameFilePath(string firstPath, string secondPath) =>
        string.Equals(Path.GetFullPath(firstPath), Path.GetFullPath(secondPath), StringComparison.OrdinalIgnoreCase);

    private static void DeleteFileIfExists(string filePath)
    {
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    private static void DeleteDirectoryIfEmpty(string directoryPath)
    {
        if (Directory.Exists(directoryPath) && !Directory.EnumerateFileSystemEntries(directoryPath).Any())
        {
            Directory.Delete(directoryPath, recursive: false);
        }
    }

    private static void TryRollbackStep(Action rollbackAction)
    {
        try
        {
            rollbackAction();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or COMException or Win32Exception)
        {
            Trace.TraceWarning($"Installer rollback cleanup step failed: {ex.Message}");
        }
    }

    private static XElement BuildRegistrationInfoElement(XNamespace taskNs) =>
        new(
            taskNs + "RegistrationInfo",
            new XElement(taskNs + "Author", AppPublisher),
            new XElement(
                taskNs + "Description",
                "Runs periodic silent C-Clean disk health and free-space checks for the current user."));

    private static XElement BuildTriggersElement(XNamespace taskNs) =>
        new(
            taskNs + "Triggers",
            new XElement(
                taskNs + "TimeTrigger",
                new XElement(
                    taskNs + "Repetition",
                    new XElement(taskNs + "Interval", "P3D"),
                    new XElement(taskNs + "StopAtDurationEnd", "false")),
                new XElement(taskNs + "StartBoundary", "2026-01-01T00:00:00"),
                new XElement(taskNs + "Enabled", "true")));

    private static XElement BuildPrincipalsElement(XNamespace taskNs) =>
        new(
            taskNs + "Principals",
            new XElement(
                taskNs + "Principal",
                new XAttribute("id", "Author"),
                new XElement(taskNs + "LogonType", "InteractiveToken"),
                new XElement(taskNs + "RunLevel", "LeastPrivilege")));

    private static XElement BuildSettingsElement(XNamespace taskNs) =>
        new(
            taskNs + "Settings",
            new XElement(taskNs + "MultipleInstancesPolicy", "IgnoreNew"),
            new XElement(taskNs + "DisallowStartIfOnBatteries", "false"),
            new XElement(taskNs + "StopIfGoingOnBatteries", "false"),
            new XElement(taskNs + "AllowHardTerminate", "true"),
            new XElement(taskNs + "StartWhenAvailable", "true"),
            new XElement(taskNs + "RunOnlyIfNetworkAvailable", "false"),
            new XElement(taskNs + "AllowStartOnDemand", "true"),
            new XElement(taskNs + "Enabled", "true"),
            new XElement(taskNs + "Hidden", "true"),
            new XElement(taskNs + "RunOnlyIfIdle", "false"),
            new XElement(taskNs + "WakeToRun", "false"),
            new XElement(taskNs + "ExecutionTimeLimit", "PT3M"),
            new XElement(taskNs + "Priority", "7"));

    private static XElement BuildActionsElement(XNamespace taskNs, string installedExePath) =>
        new(
            taskNs + "Actions",
            new XAttribute("Context", "Author"),
            new XElement(
                taskNs + "Exec",
                new XElement(taskNs + "Command", installedExePath),
                new XElement(taskNs + "Arguments", AutoStartRunArgument)));

    private readonly record struct AutoTrackingOutcome(
        bool AutoStartRunRegistered,
        bool ScheduledTaskRegistered,
        string Mode);

    private sealed class InstallRollbackState(
        string installDirectory,
        string dataDirectory,
        string installedExePath,
        string uninstallerExePath)
    {
        public string InstallDirectory { get; } = installDirectory;
        public string DataDirectory { get; } = dataDirectory;
        public string InstalledExePath { get; } = installedExePath;
        public string UninstallerExePath { get; } = uninstallerExePath;
        public bool InstallDirectoryCreatedByInstaller { get; set; }
        public bool DataDirectoryCreatedByInstaller { get; set; }
        public bool AppExecutableExtracted { get; set; }
        public bool UninstallerCopied { get; set; }
        public bool StartMenuShortcutCreated { get; set; }
        public bool DesktopShortcutCreated { get; set; }
        public bool AutoStartRunRegistered { get; set; }
        public bool RegistryRegistered { get; set; }
        public bool ScheduledTaskRegistered { get; set; }
    }
}
