using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Cclean.SuiteInstaller;

public enum SuiteAppId
{
    Cclean,
    BatteryDoctor
}

public sealed record SuiteProcessOutcome(
    int ExitCode,
    string StandardError,
    bool FailedToStart,
    string? ErrorMessage = null);

public interface ISuiteProcessRunner
{
    Task<SuiteProcessOutcome> RunInstallerAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken);

    bool TryLaunchInstalledApp(string executablePath);
}

public sealed class WindowsSuiteProcessRunner : ISuiteProcessRunner
{
    private static readonly TimeSpan InstallerTimeout = TimeSpan.FromMinutes(5);

    public async Task<SuiteProcessOutcome> RunInstallerAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        cancellationToken.ThrowIfCancellationRequested();

        ProcessStartInfo startInfo = CreateInstallerStartInfo(executablePath, arguments);
        ProcessStartAttempt startAttempt = TryStartProcess(startInfo);
        if (startAttempt.Process is null)
        {
            return new SuiteProcessOutcome(-1, string.Empty, FailedToStart: true, ErrorMessage: startAttempt.ErrorMessage);
        }

        using Process process = startAttempt.Process;
        return await WaitForProcessOutcomeAsync(process, cancellationToken).ConfigureAwait(false);
    }

    public bool TryLaunchInstalledApp(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return false;
        }

        try
        {
            ProcessStartInfo startInfo = new(executablePath)
            {
                UseShellExecute = true
            };

            string? parentDirectory = Path.GetDirectoryName(executablePath);
            if (!string.IsNullOrWhiteSpace(parentDirectory))
            {
                startInfo.WorkingDirectory = parentDirectory;
            }

            using Process? launchedProcess = Process.Start(startInfo);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning($"Unable to launch '{executablePath}': {ex.Message}");
            return false;
        }
    }

    private static ProcessStartInfo CreateInstallerStartInfo(string executablePath, IReadOnlyList<string> arguments)
    {
        ProcessStartInfo startInfo = new(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };

        string? parentDirectory = Path.GetDirectoryName(executablePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            startInfo.WorkingDirectory = parentDirectory;
        }

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static ProcessStartAttempt TryStartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            Process? startedProcess = Process.Start(startInfo);
            return startedProcess is null
                ? new ProcessStartAttempt(null, "Child installer process failed to start.")
                : new ProcessStartAttempt(startedProcess, null);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new ProcessStartAttempt(null, ex.Message);
        }
    }

    private readonly record struct ProcessStartAttempt(Process? Process, string? ErrorMessage);

    private static async Task<SuiteProcessOutcome> WaitForProcessOutcomeAsync(
        Process process,
        CancellationToken cancellationToken)
    {
        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(InstallerTimeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            string partialError = await ReadStandardErrorQuietlyAsync(standardErrorTask).ConfigureAwait(false);
            string timeoutMessage = $"Installer process timed out after {(int)InstallerTimeout.TotalMinutes} minutes.";
            return new SuiteProcessOutcome(-1, partialError, FailedToStart: false, ErrorMessage: timeoutMessage);
        }

        string standardError = (await standardErrorTask.ConfigureAwait(false)).Trim();
        string? errorMessage = ResolveProcessErrorMessage(process.ExitCode, standardError);
        return new SuiteProcessOutcome(process.ExitCode, standardError, FailedToStart: false, ErrorMessage: errorMessage);
    }

    private static string? ResolveProcessErrorMessage(int exitCode, string standardError)
    {
        if (exitCode == 0)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(standardError)
            ? $"Child installer exited with code {exitCode}."
            : standardError;
    }

    private static async Task<string> ReadStandardErrorQuietlyAsync(Task<string> standardErrorTask)
    {
        try
        {
            return (await standardErrorTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false)).Trim();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private static void TryKillProcessTree(Process process)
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
            Trace.TraceWarning($"Unable to terminate child installer process tree: {ex.Message}");
        }
    }
}

public sealed record SuiteInstallRequest
{
    public bool InstallCclean { get; init; } = true;
    public bool InstallBatteryDoctor { get; init; } = true;
    public bool CreateDesktopShortcuts { get; init; } = true;
    public string? CcleanSetupPath { get; init; }
    public string? BatteryDoctorSetupPath { get; init; }
    public string? CcleanInstallDirectory { get; init; }
    public string? CcleanDataDirectory { get; init; }
    public string? BatteryDoctorInstallDirectory { get; init; }
    public string? BatteryDoctorDataDirectory { get; init; }
    public bool SkipShortcuts { get; init; }
    public bool SkipTask { get; init; }
    public bool SkipRegistry { get; init; }
    public string? SuiteBaseDirectory { get; init; }
}

public sealed record SuiteAppInstallOutcome(
    SuiteAppId AppId,
    bool Succeeded,
    int ExitCode,
    string InstalledExecutablePath,
    string? ErrorMessage = null);

public sealed record SuiteInstallResult(
    bool AllSucceeded,
    IReadOnlyList<SuiteAppInstallOutcome> AppOutcomes);

public sealed record SuiteInstallProgress(
    int CompletedSteps,
    int TotalSteps,
    SuiteAppId CurrentApp);

public sealed class SuiteInstallerEngine
{
    public const string InstallersFolderName = "Installers";
    public const string CcleanSetupFileName = "C-Clean-Setup.exe";
    public const string BatteryDoctorSetupFileName = "Battery-Doctor-Setup.exe";
    public const string CcleanEmbeddedResourceName = "Cclean.SuiteInstaller.Payloads.C-Clean-Setup.exe";
    public const string BatteryDoctorEmbeddedResourceName = "Cclean.SuiteInstaller.Payloads.Battery-Doctor-Setup.exe";
    public const string CcleanExecutableName = "CClean.exe";
    public const string BatteryDoctorExecutableName = "BatteryDoctor.exe";

    private readonly ISuiteProcessRunner _processRunner;
    private readonly Assembly _payloadAssembly;

    public SuiteInstallerEngine(ISuiteProcessRunner? processRunner = null, Assembly? payloadAssembly = null)
    {
        _processRunner = processRunner ?? new WindowsSuiteProcessRunner();
        _payloadAssembly = payloadAssembly ?? typeof(SuiteInstallerEngine).Assembly;
    }

    public static SuiteInstallerEngine CreateDefault() => new(new WindowsSuiteProcessRunner());

    public static string GetInstalledExecutablePath(SuiteAppId appId, SuiteInstallRequest? request = null)
    {
        string? configuredInstallDirectory = appId == SuiteAppId.Cclean
            ? request?.CcleanInstallDirectory
            : request?.BatteryDoctorInstallDirectory;

        string installDirectory = string.IsNullOrWhiteSpace(configuredInstallDirectory)
            ? GetDefaultInstallDirectory(appId)
            : Path.GetFullPath(configuredInstallDirectory.Trim());

        string executableName = appId == SuiteAppId.Cclean ? CcleanExecutableName : BatteryDoctorExecutableName;
        return Path.Combine(installDirectory, executableName);
    }

    public static IReadOnlyList<string> BuildChildInstallerArguments(SuiteAppId appId, SuiteInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<string> arguments = ["--silent"];
        AppendDesktopShortcutArgument(arguments, appId, request.CreateDesktopShortcuts);
        AppendDirectoryOverrides(arguments, appId, request);
        AppendSkipFlags(arguments, request);
        return arguments;
    }

    public bool IsPayloadAvailable(SuiteAppId appId, SuiteInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? explicitPath = GetExplicitSetupPath(appId, request);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(Path.GetFullPath(explicitPath.Trim()));
        }

        if (TryFindDiskPayload(appId, request.SuiteBaseDirectory) is not null)
        {
            return true;
        }

        string resourceName = GetEmbeddedResourceName(appId);
        return _payloadAssembly.GetManifestResourceInfo(resourceName) is not null;
    }

    public async Task<(string ExecutablePath, bool IsTemporaryExtracted)> ResolveInstallerPayloadAsync(
        SuiteAppId appId,
        SuiteInstallRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string? explicitPath = GetExplicitSetupPath(appId, request);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return ResolveExplicitSetupPath(explicitPath);
        }

        string? diskPayloadPath = TryFindDiskPayload(appId, request.SuiteBaseDirectory);
        if (diskPayloadPath is not null)
        {
            return (diskPayloadPath, false);
        }

        string? extractedPath = await TryExtractEmbeddedPayloadAsync(appId, cancellationToken).ConfigureAwait(false);
        if (extractedPath is not null)
        {
            return (extractedPath, true);
        }

        string setupFileName = GetSetupFileName(appId);
        string baseDirectory = ResolveBaseDirectory(request.SuiteBaseDirectory);
        string installersDirectory = Path.Combine(baseDirectory, InstallersFolderName);
        throw new FileNotFoundException(
            $"Installer payload '{setupFileName}' was not found in '{installersDirectory}', '{baseDirectory}', or embedded resources.",
            setupFileName);
    }

    public async Task<SuiteInstallResult> InstallSelectedAsync(
        SuiteInstallRequest request,
        IProgress<SuiteInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        IReadOnlyList<SuiteAppId> selectedApps = BuildSelectedAppQueue(request);
        if (selectedApps.Count == 0)
        {
            return new SuiteInstallResult(AllSucceeded: false, AppOutcomes: Array.Empty<SuiteAppInstallOutcome>());
        }

        List<SuiteAppInstallOutcome> outcomes = new(selectedApps.Count);
        for (int stepIndex = 0; stepIndex < selectedApps.Count; stepIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            SuiteAppId currentApp = selectedApps[stepIndex];
            progress?.Report(new SuiteInstallProgress(stepIndex, selectedApps.Count, currentApp));

            SuiteAppInstallOutcome appOutcome = await InstallSingleAppAsync(currentApp, request, cancellationToken)
                .ConfigureAwait(false);
            outcomes.Add(appOutcome);
        }

        bool allSucceeded = outcomes.All(outcome => outcome.Succeeded);
        return new SuiteInstallResult(allSucceeded, outcomes);
    }

    public bool TryLaunchApp(string executablePath) =>
        _processRunner.TryLaunchInstalledApp(executablePath);

    private async Task<SuiteAppInstallOutcome> InstallSingleAppAsync(
        SuiteAppId appId,
        SuiteInstallRequest request,
        CancellationToken cancellationToken)
    {
        string installedExecutablePath = GetInstalledExecutablePath(appId, request);
        string? payloadExecutablePath = null;
        bool isTemporaryExtracted = false;

        try
        {
            (payloadExecutablePath, isTemporaryExtracted) =
                await ResolveInstallerPayloadAsync(appId, request, cancellationToken).ConfigureAwait(false);

            IReadOnlyList<string> arguments = BuildChildInstallerArguments(appId, request);
            SuiteProcessOutcome processOutcome = await _processRunner
                .RunInstallerAsync(payloadExecutablePath, arguments, cancellationToken)
                .ConfigureAwait(false);

            bool succeeded = !processOutcome.FailedToStart && processOutcome.ExitCode == 0;
            string? errorMessage = succeeded
                ? null
                : ResolveFailureDetail(processOutcome);

            return new SuiteAppInstallOutcome(
                appId,
                succeeded,
                processOutcome.ExitCode,
                installedExecutablePath,
                errorMessage);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return new SuiteAppInstallOutcome(
                appId,
                Succeeded: false,
                ExitCode: -1,
                installedExecutablePath,
                ErrorMessage: ex.Message);
        }
        finally
        {
            if (isTemporaryExtracted && !string.IsNullOrWhiteSpace(payloadExecutablePath))
            {
                TryDeleteTemporaryPayload(payloadExecutablePath);
            }
        }
    }

    private string? TryFindDiskPayload(SuiteAppId appId, string? configuredBaseDirectory)
    {
        string baseDirectory = ResolveBaseDirectory(configuredBaseDirectory);
        string setupFileName = GetSetupFileName(appId);

        string installersCandidate = Path.Combine(baseDirectory, InstallersFolderName, setupFileName);
        if (File.Exists(installersCandidate))
        {
            return installersCandidate;
        }

        string siblingCandidate = Path.Combine(baseDirectory, setupFileName);
        return File.Exists(siblingCandidate) ? siblingCandidate : null;
    }

    private async Task<string?> TryExtractEmbeddedPayloadAsync(SuiteAppId appId, CancellationToken cancellationToken)
    {
        string resourceName = GetEmbeddedResourceName(appId);
        await using Stream? resourceStream = _payloadAssembly.GetManifestResourceStream(resourceName);
        if (resourceStream is null)
        {
            return null;
        }

        string setupFileName = GetSetupFileName(appId);
        string extractedExecutablePath = Path.Combine(
            Path.GetTempPath(),
            $"LaptopCareSuite-{Guid.NewGuid():N}-{setupFileName}");

        try
        {
            await using FileStream destinationStream = new(
                extractedExecutablePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81_920,
                useAsync: true);

            await resourceStream.CopyToAsync(destinationStream, cancellationToken).ConfigureAwait(false);
            await destinationStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return extractedExecutablePath;
        }
        catch
        {
            TryDeleteTemporaryPayload(extractedExecutablePath);
            throw;
        }
    }

    private static (string ExecutablePath, bool IsTemporaryExtracted) ResolveExplicitSetupPath(string explicitPath)
    {
        string fullExplicitPath = Path.GetFullPath(explicitPath.Trim());
        if (!File.Exists(fullExplicitPath))
        {
            throw new FileNotFoundException(
                $"Configured installer payload was not found at '{fullExplicitPath}'.",
                fullExplicitPath);
        }

        return (fullExplicitPath, false);
    }

    private static List<SuiteAppId> BuildSelectedAppQueue(SuiteInstallRequest request)
    {
        List<SuiteAppId> queue = new(2);
        if (request.InstallCclean)
        {
            queue.Add(SuiteAppId.Cclean);
        }

        if (request.InstallBatteryDoctor)
        {
            queue.Add(SuiteAppId.BatteryDoctor);
        }

        return queue;
    }

    private static void AppendDesktopShortcutArgument(
        List<string> arguments,
        SuiteAppId appId,
        bool createDesktopShortcuts)
    {
        if (appId == SuiteAppId.Cclean)
        {
            arguments.Add(createDesktopShortcuts ? "--desktop-shortcut" : "--no-desktop-shortcut");
            return;
        }

        // Battery Doctor's CLI defaults desktop shortcuts to true and does not accept --desktop-shortcut.
        if (!createDesktopShortcuts)
        {
            arguments.Add("--no-desktop-shortcut");
        }
    }

    private static void AppendDirectoryOverrides(
        List<string> arguments,
        SuiteAppId appId,
        SuiteInstallRequest request)
    {
        string? installDirectory = appId == SuiteAppId.Cclean
            ? request.CcleanInstallDirectory
            : request.BatteryDoctorInstallDirectory;
        string? dataDirectory = appId == SuiteAppId.Cclean
            ? request.CcleanDataDirectory
            : request.BatteryDoctorDataDirectory;

        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            arguments.Add("--install-dir");
            arguments.Add(Path.GetFullPath(installDirectory.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            arguments.Add("--data-dir");
            arguments.Add(Path.GetFullPath(dataDirectory.Trim()));
        }
    }

    private static void AppendSkipFlags(List<string> arguments, SuiteInstallRequest request)
    {
        if (request.SkipShortcuts)
        {
            arguments.Add("--skip-shortcuts");
        }

        if (request.SkipTask)
        {
            arguments.Add("--skip-task");
        }

        if (request.SkipRegistry)
        {
            arguments.Add("--skip-registry");
        }
    }

    private static string ResolveFailureDetail(SuiteProcessOutcome processOutcome)
    {
        if (!string.IsNullOrWhiteSpace(processOutcome.ErrorMessage))
        {
            return processOutcome.ErrorMessage;
        }

        if (!string.IsNullOrWhiteSpace(processOutcome.StandardError))
        {
            return processOutcome.StandardError;
        }

        return $"Installer failed with exit code {processOutcome.ExitCode}.";
    }

    private static string GetDefaultInstallDirectory(SuiteAppId appId)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appFolder = appId == SuiteAppId.Cclean ? "CClean" : "BatteryDoctor";
        return Path.Combine(localAppData, "Programs", appFolder);
    }

    private static string? GetExplicitSetupPath(SuiteAppId appId, SuiteInstallRequest request) =>
        appId == SuiteAppId.Cclean ? request.CcleanSetupPath : request.BatteryDoctorSetupPath;

    private static string GetSetupFileName(SuiteAppId appId) =>
        appId == SuiteAppId.Cclean ? CcleanSetupFileName : BatteryDoctorSetupFileName;

    private static string GetEmbeddedResourceName(SuiteAppId appId) =>
        appId == SuiteAppId.Cclean ? CcleanEmbeddedResourceName : BatteryDoctorEmbeddedResourceName;

    private static string ResolveBaseDirectory(string? configuredBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredBaseDirectory))
        {
            return Path.GetFullPath(configuredBaseDirectory.Trim());
        }

        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            string fileName = Path.GetFileName(processPath);
            if (!string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                string? processDirectory = Path.GetDirectoryName(processPath);
                if (!string.IsNullOrWhiteSpace(processDirectory))
                {
                    return Path.GetFullPath(processDirectory);
                }
            }
        }

        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    private static void TryDeleteTemporaryPayload(string filePath)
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
            Trace.TraceWarning($"Unable to delete temporary extracted installer '{filePath}': {ex.Message}");
        }
    }
}
