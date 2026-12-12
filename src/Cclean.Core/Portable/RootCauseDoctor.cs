using System.Globalization;
using System.IO.Enumeration;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed class RootCauseDoctor
{
    private const int VsLeakFolderCountThreshold = 3;
    private const int CrashLoopWarningThreshold = 3;
    private const int CrashLoopCriticalThreshold = 10;
    private const int DockerRestartLoopThreshold = 25;
    private const int MaxDockerContainersToInspect = 50;
    private const int MaxVisitedEntriesPerFolder = 200_000;
    private const string VsInstallerExecutableName = "vs_installer.exe";
    private const string WslCrashDumpPrefix = "wsl-crash-";

    private static readonly TimeSpan DockerCommandTimeout = TimeSpan.FromSeconds(2);
    private static readonly string[] CrashDumpGlobs = ["*.dmp", "*.hdmp", "*.mdmp"];
    private static readonly string[] WslCrashDumpGlobs = ["wsl-crash-*.dmp"];

    private readonly IFileSystemBoundary _fileSystem;
    private readonly ISystemEnvironmentBoundary _systemEnvironment;
    private readonly IFileVersionInspector _fileVersionInspector;
    private readonly IPortableActionRunner _actionRunner;

    public RootCauseDoctor(
        IFileSystemBoundary fileSystem,
        ISystemEnvironmentBoundary systemEnvironment,
        IFileVersionInspector fileVersionInspector,
        IPortableActionRunner actionRunner)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(systemEnvironment);
        ArgumentNullException.ThrowIfNull(fileVersionInspector);
        ArgumentNullException.ThrowIfNull(actionRunner);

        _fileSystem = fileSystem;
        _systemEnvironment = systemEnvironment;
        _fileVersionInspector = fileVersionInspector;
        _actionRunner = actionRunner;
    }

    public IReadOnlyList<HealthDiagnosticItem> Diagnose(
        string targetDrive,
        CancellationToken cancellationToken = default)
    {
        string normalizedTargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        DoctorEnvironment environment = ResolveEnvironment(normalizedTargetDrive);
        List<HealthDiagnosticItem> diagnostics = [];

        HealthDiagnosticItem? vsLeak = DetectVsInstallerLeak(environment, cancellationToken);
        if (vsLeak is not null)
        {
            diagnostics.Add(vsLeak);
        }

        diagnostics.AddRange(DetectRepeatedCrashLoops(environment, cancellationToken));
        diagnostics.AddRange(DetectDockerRestartLoops(cancellationToken));

        return diagnostics
            .OrderByDescending(diagnostic => diagnostic.Severity)
            .ThenBy(diagnostic => diagnostic.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private DoctorEnvironment ResolveEnvironment(string targetDrive)
    {
        string? userProfile = ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Local");
        string? tempPath = ReadTrimmedEnvironmentVariable("TEMP")
            ?? ReadTrimmedEnvironmentVariable("TMP")
            ?? CombineIfBasePresent(localAppData, "Temp");
        string? programFilesX86 = ReadTrimmedEnvironmentVariable("ProgramFiles(x86)");

        return new DoctorEnvironment(targetDrive, localAppData, tempPath, programFilesX86);
    }

    private HealthDiagnosticItem? DetectVsInstallerLeak(
        DoctorEnvironment environment,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> tempRoots = CollectDistinctSafeTempRoots(environment);
        if (tempRoots.Count == 0)
        {
            return null;
        }

        VsInstallerScanSummary summary = ScanTempRootsForVsInstaller(tempRoots, cancellationToken);
        if (summary.FolderCount == 0)
        {
            return null;
        }

        Version? installedSetupVersion = TryReadInstalledVsSetupVersion(environment);
        bool triggeredByVersionSkew = installedSetupVersion is not null
            && summary.MaxUnpackedVersion is not null
            && installedSetupVersion < summary.MaxUnpackedVersion;

        if (summary.FolderCount < VsLeakFolderCountThreshold && !triggeredByVersionSkew)
        {
            return null;
        }

        return new HealthDiagnosticItem
        {
            Id = "vs-installer-leak",
            Severity = DiagnosticSeverity.Warning,
            TitleKey = PortableTextKeys.DoctorVsLeakTitle,
            SummaryKey = PortableTextKeys.DoctorVsLeakSummaryFormat,
            RecommendationKey = PortableTextKeys.DoctorVsLeakRecommendation,
            FormatArgs =
            [
                summary.FolderCount.ToString(CultureInfo.InvariantCulture),
                DriftAnalyzer.FormatBytes(summary.TotalBytes)
            ],
            AffectedPath = summary.AffectedTempRoot ?? tempRoots[0]
        };
    }

    private VsInstallerScanSummary ScanTempRootsForVsInstaller(
        IReadOnlyList<string> tempRoots,
        CancellationToken cancellationToken)
    {
        int folderCount = 0;
        long totalBytes = 0;
        Version? maxUnpackedVersion = null;
        string? affectedTempRoot = null;

        foreach (string tempRoot in tempRoots)
        {
            foreach (DirectoryEntrySnapshot childDir in EnumerateSafeSubdirectories(tempRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string installerExePath = Path.Combine(childDir.FullPath, VsInstallerExecutableName);
                if (!IsExistingSafeFile(installerExePath))
                {
                    continue;
                }

                folderCount++;
                affectedTempRoot ??= tempRoot;
                totalBytes += MeasureDirectoryBytesSafely(childDir.FullPath, cancellationToken);
                maxUnpackedVersion = SelectHigherVersion(
                    maxUnpackedVersion,
                    _fileVersionInspector.TryGetFileVersion(installerExePath));
            }
        }

        return new VsInstallerScanSummary(folderCount, totalBytes, maxUnpackedVersion, affectedTempRoot);
    }

    private Version? TryReadInstalledVsSetupVersion(DoctorEnvironment environment)
    {
        HashSet<string> checkedPaths = new(StringComparer.OrdinalIgnoreCase);
        string?[] candidateBaseDirs =
        [
            TryNormalizeTargetDriveSubpath(environment.ProgramFilesX86, environment.TargetDrive),
            Path.Combine(environment.TargetDrive, "Program Files (x86)")
        ];

        foreach (string? baseDir in candidateBaseDirs)
        {
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                continue;
            }

            string setupExePath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                Path.Combine(baseDir, "Microsoft Visual Studio", "Installer", "setup.exe"));
            if (!checkedPaths.Add(setupExePath))
            {
                continue;
            }

            Version? version = TryReadSafeFileVersion(setupExePath);
            if (version is not null)
            {
                return version;
            }
        }

        return null;
    }

    private Version? TryReadSafeFileVersion(string filePath)
    {
        if (HasReparseOrCloudAncestor(filePath))
        {
            return null;
        }

        if (_fileSystem.TryGetRawAttributes(filePath, out int rawAttributes)
            && !IsSafeFileAttributes(rawAttributes))
        {
            return null;
        }

        return _fileVersionInspector.TryGetFileVersion(filePath);
    }

    private IReadOnlyList<HealthDiagnosticItem> DetectRepeatedCrashLoops(
        DoctorEnvironment environment,
        CancellationToken cancellationToken)
    {
        CrashLoopAccumulator accumulator = new();

        string? crashDumpsDir = TryNormalizeExistingSafeDirectory(
            CombineIfBasePresent(environment.LocalAppData, "CrashDumps"),
            environment.TargetDrive);
        if (crashDumpsDir is not null)
        {
            ScanCrashDumpDirectory(crashDumpsDir, CrashDumpGlobs, accumulator, cancellationToken);
        }

        foreach (string tempRoot in CollectDistinctSafeTempRoots(environment))
        {
            string? wslCrashesDir = TryNormalizeExistingSafeDirectory(
                Path.Combine(tempRoot, "wsl-crashes"),
                environment.TargetDrive);
            if (wslCrashesDir is not null)
            {
                ScanCrashDumpDirectory(wslCrashesDir, WslCrashDumpGlobs, accumulator, cancellationToken);
            }

            ScanCrashDumpDirectory(tempRoot, WslCrashDumpGlobs, accumulator, cancellationToken);
        }

        return accumulator.BuildDiagnostics();
    }

    private void ScanCrashDumpDirectory(
        string directoryPath,
        IReadOnlyList<string> globPatterns,
        CrashLoopAccumulator accumulator,
        CancellationToken cancellationToken)
    {
        foreach (DirectoryEntrySnapshot entry in EnumerateSafeFiles(directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesAnyGlob(entry.Name, globPatterns))
            {
                continue;
            }

            string processName = ExtractProcessNameFromDumpFileName(entry.Name);
            accumulator.RecordCrashDump(entry.FullPath, processName, Math.Max(0L, entry.Length), directoryPath);
        }
    }

    private static string ExtractProcessNameFromDumpFileName(string fileName)
    {
        if (fileName.StartsWith(WslCrashDumpPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return "wsl";
        }

        int exeSegmentIndex = fileName.IndexOf(".exe.", StringComparison.OrdinalIgnoreCase);
        if (exeSegmentIndex > 0)
        {
            return fileName[..(exeSegmentIndex + 4)];
        }

        int firstDotIndex = fileName.IndexOf('.');
        if (firstDotIndex > 0)
        {
            return fileName[..firstDotIndex];
        }

        return Path.GetFileNameWithoutExtension(fileName);
    }

    private IReadOnlyList<HealthDiagnosticItem> DetectDockerRestartLoops(CancellationToken cancellationToken)
    {
        string? containerListOutput = RunDockerCommandOrNull("ps -a --format \"{{.ID}}\"", cancellationToken);
        if (containerListOutput is null)
        {
            return [];
        }

        List<string> containerIds = ParseContainerIds(containerListOutput);
        if (containerIds.Count == 0)
        {
            return [];
        }

        string inspectArguments = $"inspect --format \"{{{{.Name}}}}|{{{{.RestartCount}}}}\" {string.Join(' ', containerIds)}";
        string? inspectOutput = RunDockerCommandOrNull(inspectArguments, cancellationToken);
        return inspectOutput is null ? [] : ParseDockerRestartLoopDiagnostics(inspectOutput);
    }

    private string? RunDockerCommandOrNull(string arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ToolCommandExecutionOutcome outcome = _actionRunner.RunCommand("docker", arguments, DockerCommandTimeout);
        return outcome.FailedToStart || outcome.ExitCode != 0 || string.IsNullOrWhiteSpace(outcome.StandardOutput)
            ? null
            : outcome.StandardOutput;
    }

    private static List<string> ParseContainerIds(string standardOutput)
    {
        List<string> ids = [];
        foreach (string rawLine in standardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = rawLine.Trim();
            if (!IsSafeContainerIdToken(trimmed))
            {
                continue;
            }

            ids.Add(trimmed);
            if (ids.Count >= MaxDockerContainersToInspect)
            {
                break;
            }
        }

        return ids;
    }

    private static bool IsSafeContainerIdToken(string candidate)
    {
        if (candidate.Length == 0 || candidate.Length > 128)
        {
            return false;
        }

        foreach (char character in candidate)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<HealthDiagnosticItem> ParseDockerRestartLoopDiagnostics(string standardOutput)
    {
        HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);
        List<HealthDiagnosticItem> diagnostics = [];

        foreach (string rawLine in standardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseDockerRestartLine(rawLine, out string containerName, out int restartCount)
                || restartCount < DockerRestartLoopThreshold
                || !seenNames.Add(containerName))
            {
                continue;
            }

            diagnostics.Add(new HealthDiagnosticItem
            {
                Id = $"docker-restart-loop-{SanitizeIdToken(containerName)}",
                Severity = DiagnosticSeverity.Critical,
                TitleKey = PortableTextKeys.DoctorDockerLoopTitle,
                SummaryKey = PortableTextKeys.DoctorDockerLoopSummaryFormat,
                RecommendationKey = PortableTextKeys.DoctorDockerLoopRecommendation,
                FormatArgs = [containerName, restartCount.ToString(CultureInfo.InvariantCulture)],
                AffectedPath = null
            });
        }

        return diagnostics;
    }

    private static bool TryParseDockerRestartLine(string rawLine, out string containerName, out int restartCount)
    {
        containerName = string.Empty;
        restartCount = 0;

        int separatorIndex = rawLine.LastIndexOf('|');
        if (separatorIndex <= 0 || separatorIndex >= rawLine.Length - 1)
        {
            return false;
        }

        string parsedName = rawLine[..separatorIndex].Trim().TrimStart('/');
        string parsedCountText = rawLine[(separatorIndex + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(parsedName)
            || !int.TryParse(parsedCountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out restartCount))
        {
            return false;
        }

        containerName = parsedName;
        return true;
    }

    private IReadOnlyList<string> CollectDistinctSafeTempRoots(DoctorEnvironment environment)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<string> tempRoots = [];
        string?[] candidates =
        [
            environment.TempPath,
            CombineIfBasePresent(environment.LocalAppData, "Temp")
        ];

        foreach (string? candidate in candidates)
        {
            string? normalized = TryNormalizeExistingSafeDirectory(candidate, environment.TargetDrive);
            if (normalized is not null && seenRoots.Add(normalized))
            {
                tempRoots.Add(normalized);
            }
        }

        return tempRoots;
    }

    private long MeasureDirectoryBytesSafely(string rootDirectory, CancellationToken cancellationToken)
    {
        DirectoryByteCounter counter = new();
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0 && counter.VisitedEntries < MaxVisitedEntriesPerFolder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AccumulateSingleDirectoryBytes(pendingDirectories.Pop(), pendingDirectories, counter);
        }

        return counter.TotalBytes;
    }

    private void AccumulateSingleDirectoryBytes(
        string directoryPath,
        Stack<string> pendingDirectories,
        DirectoryByteCounter counter)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _fileSystem.EnumerateEntriesSkippingReparse(directoryPath))
            {
                if (counter.VisitedEntries >= MaxVisitedEntriesPerFolder)
                {
                    break;
                }

                counter.VisitedEntries++;
                RecordMeasuredEntry(entry, pendingDirectories, counter);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Read-only diagnostics skip inaccessible folders without aborting.
        }
    }

    private static void RecordMeasuredEntry(
        DirectoryEntrySnapshot entry,
        Stack<string> pendingDirectories,
        DirectoryByteCounter counter)
    {
        if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
        {
            return;
        }

        if (entry.IsDirectory)
        {
            pendingDirectories.Push(entry.FullPath);
        }
        else
        {
            counter.TotalBytes += Math.Max(0L, entry.Length);
        }
    }

    private IReadOnlyList<DirectoryEntrySnapshot> EnumerateSafeSubdirectories(string directoryPath)
    {
        try
        {
            return _fileSystem.EnumerateEntriesSkippingReparse(directoryPath)
                .Where(entry => entry.IsDirectory && IsSafeDirectoryAttributes(entry.RawAttributes))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private IReadOnlyList<DirectoryEntrySnapshot> EnumerateSafeFiles(string directoryPath)
    {
        try
        {
            return _fileSystem.EnumerateEntriesSkippingReparse(directoryPath)
                .Where(entry => !entry.IsDirectory && IsSafeFileAttributes(entry.RawAttributes))
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private string? TryNormalizeExistingSafeDirectory(string? rawPath, string targetDrive)
    {
        string? normalizedPath = TryNormalizeTargetDriveSubpath(rawPath, targetDrive);
        if (normalizedPath is null || HasReparseOrCloudAncestor(normalizedPath))
        {
            return null;
        }

        if (!_fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
            || !IsSafeDirectoryAttributes(rawAttributes))
        {
            return null;
        }

        return normalizedPath;
    }

    private string? TryNormalizeTargetDriveSubpath(string? rawPath, string targetDrive)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !PathNormalization.HasValidDriveRootPrefix(rawPath))
        {
            return null;
        }

        string normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(rawPath));
        if (!PathNormalization.HasValidDriveRootPrefix(normalized) || PathNormalization.IsDriveRoot(normalized))
        {
            return null;
        }

        string rootDrive = PathNormalization.NormalizeDriveRoot(normalized[..3]);
        return string.Equals(rootDrive, targetDrive, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : null;
    }

    private bool IsExistingSafeFile(string filePath) =>
        _fileSystem.TryGetRawAttributes(filePath, out int rawAttributes)
        && IsSafeFileAttributes(rawAttributes);

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? rawValue = _systemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(rawValue) ? null : rawValue.Trim();
    }

    private static string? CombineIfBasePresent(string? basePath, params string[] segments)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return null;
        }

        string combined = basePath;
        foreach (string segment in segments)
        {
            combined = Path.Combine(combined, segment);
        }

        return combined;
    }

    private static bool MatchesAnyGlob(string fileName, IReadOnlyList<string> globPatterns)
    {
        foreach (string pattern in globPatterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    private static Version? SelectHigherVersion(Version? currentMax, Version? candidate)
    {
        if (candidate is null)
        {
            return currentMax;
        }

        return currentMax is null || candidate > currentMax ? candidate : currentMax;
    }

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool IsSafeFileAttributes(int rawAttributes) =>
        !FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static string SanitizeIdToken(string rawName)
    {
        char[] buffer = new char[rawName.Length];
        for (int index = 0; index < rawName.Length; index++)
        {
            char character = rawName[index];
            buffer[index] = char.IsAsciiLetterOrDigit(character)
                ? char.ToLowerInvariant(character)
                : '-';
        }

        string sanitized = new string(buffer).Trim('-');
        return sanitized.Length > 0 ? sanitized : "entry";
    }

    private sealed record DoctorEnvironment(
        string TargetDrive,
        string? LocalAppData,
        string? TempPath,
        string? ProgramFilesX86);

    private sealed record VsInstallerScanSummary(
        int FolderCount,
        long TotalBytes,
        Version? MaxUnpackedVersion,
        string? AffectedTempRoot);

    private sealed class DirectoryByteCounter
    {
        public long TotalBytes { get; set; }
        public int VisitedEntries { get; set; }
    }

    private sealed class CrashGroupStats(string displayProcessName, string primaryDirectory)
    {
        public string DisplayProcessName { get; } = displayProcessName;
        public string PrimaryDirectory { get; } = primaryDirectory;
        public int Count { get; set; }
        public long TotalBytes { get; set; }
    }

    private sealed class CrashLoopAccumulator
    {
        private readonly HashSet<string> _seenDumpPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CrashGroupStats> _groups = new(StringComparer.OrdinalIgnoreCase);

        public void RecordCrashDump(string fullPath, string processName, long sizeBytes, string directoryPath)
        {
            string normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(fullPath);
            if (string.IsNullOrWhiteSpace(processName) || !_seenDumpPaths.Add(normalizedPath))
            {
                return;
            }

            if (!_groups.TryGetValue(processName, out CrashGroupStats? group))
            {
                group = new CrashGroupStats(processName, directoryPath);
                _groups[processName] = group;
            }

            group.Count++;
            group.TotalBytes += sizeBytes;
        }

        public IReadOnlyList<HealthDiagnosticItem> BuildDiagnostics()
        {
            List<HealthDiagnosticItem> diagnostics = [];
            foreach (CrashGroupStats group in _groups.Values)
            {
                if (group.Count < CrashLoopWarningThreshold)
                {
                    continue;
                }

                DiagnosticSeverity severity = group.Count >= CrashLoopCriticalThreshold
                    ? DiagnosticSeverity.Critical
                    : DiagnosticSeverity.Warning;

                diagnostics.Add(new HealthDiagnosticItem
                {
                    Id = $"repeated-app-crash-loop-{SanitizeIdToken(group.DisplayProcessName)}",
                    Severity = severity,
                    TitleKey = PortableTextKeys.DoctorCrashLoopTitle,
                    SummaryKey = PortableTextKeys.DoctorCrashLoopSummaryFormat,
                    RecommendationKey = PortableTextKeys.DoctorCrashLoopRecommendation,
                    FormatArgs =
                    [
                        group.DisplayProcessName,
                        group.Count.ToString(CultureInfo.InvariantCulture),
                        DriftAnalyzer.FormatBytes(group.TotalBytes)
                    ],
                    AffectedPath = group.PrimaryDirectory
                });
            }

            return diagnostics;
        }
    }
}
