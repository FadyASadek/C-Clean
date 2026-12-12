using System.Collections.ObjectModel;
using System.Security;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Drift;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record DevRelocatorBoundaries(
    IFileSystemBoundary FileSystem,
    IProcessInspector ProcessInspector,
    ISystemEnvironmentBoundary SystemEnvironment,
    IStorageDriveInspector StorageDriveInspector,
    IUserEnvironmentBoundary UserEnvironment,
    IPortableActionRunner ActionRunner);

public sealed class DevCacheRelocator
{
    public const long DefaultMinCacheBytes = 500L * 1024 * 1024;
    public const long DefaultMinTargetDriveFreeBytes = 20L * 1024 * 1024 * 1024;

    private const int DefaultPlanScanDepth = 3;
    private const int MaxVisitedEntriesPerCacheRoot = 500_000;
    private const string DevCacheFolderName = "DevCache";
    private const string NugetPackagesEnvVar = "NUGET_PACKAGES";
    private const string NugetHttpCacheEnvVar = "NUGET_HTTP_CACHE_PATH";
    private const string NpmConfigCacheEnvVar = "npm_config_cache";
    private const string PipCacheDirEnvVar = "PIP_CACHE_DIR";

    private static readonly TimeSpan NpmConfigCommandTimeout = TimeSpan.FromSeconds(10);
    private static readonly IReadOnlyDictionary<string, string> EmptyEnvironmentVariables =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    private static readonly string[] BlockingDevProcessNames =
    [
        "devenv",
        "Code",
        "rider64",
        "dotnet",
        "node",
        "python",
        "pythonw",
        "pip",
        "npm"
    ];

    private readonly DevRelocatorBoundaries _boundaries;
    private readonly string _portableHostDriveRoot;
    private readonly long _minCacheBytes;
    private readonly long _minTargetDriveFreeBytes;
    private readonly PlanGenerator _planGenerator;
    private readonly PlanExecutor _planExecutor;

    public DevCacheRelocator(
        DevRelocatorBoundaries boundaries,
        string portableHostRootDirectory,
        long minCacheBytes = DefaultMinCacheBytes,
        long minTargetDriveFreeBytes = DefaultMinTargetDriveFreeBytes)
    {
        ValidateBoundaries(boundaries);
        ArgumentNullException.ThrowIfNull(portableHostRootDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(minCacheBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(minTargetDriveFreeBytes);

        _boundaries = boundaries;
        _portableHostDriveRoot = TryExtractDriveRoot(portableHostRootDirectory) ?? string.Empty;
        _minCacheBytes = minCacheBytes;
        _minTargetDriveFreeBytes = minTargetDriveFreeBytes;
        _planGenerator = new PlanGenerator(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            new WslAdvisor(boundaries.FileSystem, boundaries.ProcessInspector),
            TimeProvider.System);
        _planExecutor = new PlanExecutor(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            new NoOpToolCommandRunner(),
            TimeProvider.System);
    }

    public static bool IsEligibleInternalFixedDrive(
        StorageDriveDescriptor drive,
        string systemDriveRoot,
        string portableHostDriveRoot,
        long minFreeBytes)
    {
        if (drive is null || !drive.IsReady || drive.DriveType != DriveType.Fixed)
        {
            return false;
        }

        if (!IsAllowedInternalBusKind(drive.BusKind) || minFreeBytes < 0 || drive.FreeBytes < minFreeBytes)
        {
            return false;
        }

        string? candidateDriveRoot = TryExtractDriveRoot(drive.DriveRoot);
        string? normalizedSystemRoot = TryExtractDriveRoot(systemDriveRoot);
        if (candidateDriveRoot is null || normalizedSystemRoot is null)
        {
            return false;
        }

        if (string.Equals(candidateDriveRoot, normalizedSystemRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? normalizedHostRoot = TryExtractDriveRoot(portableHostDriveRoot);
        return normalizedHostRoot is null
            || !string.Equals(candidateDriveRoot, normalizedHostRoot, StringComparison.OrdinalIgnoreCase);
    }

    public DevRelocationOpportunity DetectOpportunity(string targetDrive)
    {
        string normalizedTargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        IReadOnlyList<string> existingCacheRoots = DiscoverExistingSystemDriveCacheRoots(normalizedTargetDrive);
        long totalCacheBytes = MeasureCacheRootsTotalBytes(existingCacheRoots);
        IReadOnlyList<InternalDriveCandidate> eligibleDrives = FindEligibleInternalDrives(normalizedTargetDrive);
        IReadOnlyList<string> activeBlockers = DetectActiveBlockingProcesses();

        return new DevRelocationOpportunity
        {
            CurrentSystemDriveCacheBytes = totalCacheBytes,
            DetectedCacheRoots = totalCacheBytes >= _minCacheBytes ? existingCacheRoots : [],
            EligibleInternalDrives = eligibleDrives,
            ActiveBlockingProcesses = activeBlockers
        };
    }

    public Task<DevRelocationResult> RelocateAsync(
        string targetDrive,
        string destinationDriveRoot,
        CancellationToken cancellationToken = default)
    {
        string normalizedTargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        return Task.Run(
            () => ExecuteRelocation(normalizedTargetDrive, destinationDriveRoot, cancellationToken),
            cancellationToken);
    }

    private DevRelocationResult ExecuteRelocation(
        string normalizedTargetDrive,
        string destinationDriveRoot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<string> activeBlockers = DetectActiveBlockingProcesses();
        if (activeBlockers.Count > 0)
        {
            return CreateFailureResult(
                targetDevCacheRoot: string.Empty,
                blockingProcesses: activeBlockers,
                details: $"Active developer process(es) must be closed first: {string.Join(", ", activeBlockers)}.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        DestinationDriveSelection selection = SelectValidatedDestinationDrive(normalizedTargetDrive, destinationDriveRoot);
        if (selection.Candidate is null)
        {
            return CreateFailureResult(
                targetDevCacheRoot: string.Empty,
                blockingProcesses: [],
                details: selection.RejectionDetails);
        }

        return ApplyRelocationToValidatedDrive(normalizedTargetDrive, selection.Candidate, cancellationToken);
    }

    private DevRelocationResult ApplyRelocationToValidatedDrive(
        string normalizedTargetDrive,
        InternalDriveCandidate selectedDrive,
        CancellationToken cancellationToken)
    {
        RelocationTargetLayout layout = RelocationTargetLayout.FromRoot(selectedDrive.SuggestedDevCacheRoot);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCreateTargetDirectories(layout, out string directoryFailureReason))
        {
            return CreateFailureResult(layout.DevCacheRoot, [], directoryFailureReason);
        }

        cancellationToken.ThrowIfCancellationRequested();
        long bytesCleared = ClearSystemDriveDevCachesSafely(normalizedTargetDrive, layout.DevCacheRoot);

        cancellationToken.ThrowIfCancellationRequested();
        if (!TryApplyUserEnvironmentVariables(layout, out string envFailureReason))
        {
            return CreatePartialFailureResult(layout.DevCacheRoot, bytesCleared, EmptyEnvironmentVariables, envFailureReason);
        }

        cancellationToken.ThrowIfCancellationRequested();
        string npmConfigNote = TryConfigureNpmCache(layout.NpmCacheDir);

        return VerifyAndBuildFinalResult(layout, bytesCleared, npmConfigNote);
    }

    private DestinationDriveSelection SelectValidatedDestinationDrive(
        string normalizedTargetDrive,
        string destinationDriveRoot)
    {
        string? normalizedDestination = NormalizeDriveOrDirectoryRoot(destinationDriveRoot);
        if (normalizedDestination is null)
        {
            return new DestinationDriveSelection(null, $"Invalid destination drive root '{destinationDriveRoot}'.");
        }

        IReadOnlyList<StorageDriveDescriptor> drives = _boundaries.StorageDriveInspector.GetDrives();
        StorageDriveDescriptor? matchedDrive = FindDriveByNormalizedRoot(drives, normalizedDestination);
        if (matchedDrive is null)
        {
            return new DestinationDriveSelection(null, $"Destination drive '{normalizedDestination}' was not found.");
        }

        if (!IsEligibleInternalFixedDrive(
                matchedDrive,
                normalizedTargetDrive,
                _portableHostDriveRoot,
                _minTargetDriveFreeBytes))
        {
            return new DestinationDriveSelection(null, BuildDriveRejectionMessage(matchedDrive, normalizedTargetDrive));
        }

        return new DestinationDriveSelection(ToInternalDriveCandidate(matchedDrive, normalizedDestination), string.Empty);
    }

    private bool TryCreateTargetDirectories(RelocationTargetLayout layout, out string failureReason)
    {
        if (HasReparseOrCloudAttributesIfPresent(layout.DevCacheRoot))
        {
            failureReason = $"Target dev cache root is a reparse point or cloud placeholder: {layout.DevCacheRoot}";
            return false;
        }

        try
        {
            foreach (string targetDirectory in layout.AllTargetDirectories)
            {
                if (HasReparseOrCloudAttributesIfPresent(targetDirectory))
                {
                    failureReason = $"Target cache directory is a reparse point or cloud placeholder: {targetDirectory}";
                    return false;
                }

                Directory.CreateDirectory(targetDirectory);
            }

            failureReason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            failureReason = $"Failed to create destination directories under '{layout.DevCacheRoot}': {ex.Message}";
            return false;
        }
    }

    private long ClearSystemDriveDevCachesSafely(string normalizedTargetDrive, string targetDevCacheRoot)
    {
        IReadOnlyList<string> existingCacheRoots = DiscoverExistingSystemDriveCacheRoots(normalizedTargetDrive);
        if (existingCacheRoots.Count == 0)
        {
            return 0L;
        }

        List<ResolvedAgeDeleteRule> rules = BuildSystemDriveCacheRules(existingCacheRoots);
        ResolvedConfig trustedConfig = BuildSafeRelocationConfig(normalizedTargetDrive, targetDevCacheRoot, rules);
        CleanupPlan plan = _planGenerator.Generate(trustedConfig, PlanTier.Safe);
        if (plan.AgeDeleteItems.Count == 0)
        {
            return 0L;
        }

        string virtualPlanPath = Path.Combine(targetDevCacheRoot, "dev-cache-relocation.plan.json");
        ApplyAuditReport audit = _planExecutor.Execute(plan, trustedConfig, virtualPlanPath);
        return audit.BytesFreed;
    }

    private bool TryApplyUserEnvironmentVariables(RelocationTargetLayout layout, out string failureReason)
    {
        try
        {
            foreach (KeyValuePair<string, string> pair in layout.EnvironmentVariables)
            {
                _boundaries.UserEnvironment.SetUserEnvironmentVariable(pair.Key, pair.Value);
            }

            failureReason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            failureReason = $"Failed to persist user environment variables: {ex.Message}";
            return false;
        }
    }

    private string TryConfigureNpmCache(string npmCacheDir)
    {
        ToolCommandExecutionOutcome npmOutcome = _boundaries.ActionRunner.RunCommand(
            "npm",
            $"config set cache \"{npmCacheDir}\"",
            NpmConfigCommandTimeout);

        return !npmOutcome.FailedToStart && npmOutcome.ExitCode == 0
            ? "Updated npm config cache."
            : "npm CLI was not updated (npm unavailable or exited non-zero; npm_config_cache env var is set).";
    }

    private DevRelocationResult VerifyAndBuildFinalResult(
        RelocationTargetLayout layout,
        long bytesCleared,
        string npmConfigNote)
    {
        List<string> missingDirectories = layout.AllTargetDirectories
            .Where(directory => !VerifyExistingSafeDirectoryOnDisk(directory))
            .ToList();
        EnvironmentVerificationSummary envVerification = ReadBackVerifiedEnvironmentVariables(layout);

        if (missingDirectories.Count > 0 || envVerification.MismatchedVariables.Count > 0)
        {
            string details = BuildVerificationFailureDetails(missingDirectories, envVerification.MismatchedVariables);
            return CreatePartialFailureResult(
                layout.DevCacheRoot,
                bytesCleared,
                envVerification.VerifiedVariables,
                details);
        }

        return new DevRelocationResult
        {
            Succeeded = true,
            TargetDevCacheRoot = layout.DevCacheRoot,
            BytesClearedFromSystemDrive = bytesCleared,
            AppliedEnvironmentVariables = envVerification.VerifiedVariables,
            BlockingProcesses = [],
            Details = $"Relocated dev caches to '{layout.DevCacheRoot}', cleared {DriftAnalyzer.FormatBytes(bytesCleared)} from system drive, and verified all 4 user environment variables. {npmConfigNote}"
        };
    }

    private EnvironmentVerificationSummary ReadBackVerifiedEnvironmentVariables(RelocationTargetLayout layout)
    {
        Dictionary<string, string> verified = new(StringComparer.OrdinalIgnoreCase);
        List<string> mismatchedVariables = [];

        foreach (KeyValuePair<string, string> expected in layout.EnvironmentVariables)
        {
            string? actualValue = _boundaries.UserEnvironment.GetUserEnvironmentVariable(expected.Key);
            if (!string.IsNullOrWhiteSpace(actualValue)
                && string.Equals(actualValue.Trim(), expected.Value, StringComparison.OrdinalIgnoreCase))
            {
                verified[expected.Key] = actualValue.Trim();
            }
            else
            {
                mismatchedVariables.Add(expected.Key);
            }
        }

        return new EnvironmentVerificationSummary(
            new ReadOnlyDictionary<string, string>(verified),
            mismatchedVariables);
    }

    private IReadOnlyList<string> DiscoverExistingSystemDriveCacheRoots(string normalizedTargetDrive)
    {
        string? userProfile = ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Local");
        string? appData = ReadTrimmedEnvironmentVariable("APPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Roaming");

        string?[] candidatePaths =
        [
            CombineIfBasePresent(userProfile, ".nuget", "packages"),
            CombineIfBasePresent(localAppData, "NuGet", "v3-cache"),
            CombineIfBasePresent(localAppData, "npm-cache"),
            CombineIfBasePresent(appData, "npm-cache"),
            CombineIfBasePresent(localAppData, "pip", "cache")
        ];

        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<string> detectedRoots = [];
        foreach (string? candidatePath in candidatePaths)
        {
            string? safeRoot = TryNormalizeExistingSafeDirectory(candidatePath, normalizedTargetDrive);
            if (safeRoot is not null && seenRoots.Add(safeRoot))
            {
                detectedRoots.Add(safeRoot);
            }
        }

        return detectedRoots;
    }

    private IReadOnlyList<InternalDriveCandidate> FindEligibleInternalDrives(string normalizedTargetDrive)
    {
        List<InternalDriveCandidate> eligible = [];
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);

        foreach (StorageDriveDescriptor drive in _boundaries.StorageDriveInspector.GetDrives())
        {
            if (!IsEligibleInternalFixedDrive(
                    drive,
                    normalizedTargetDrive,
                    _portableHostDriveRoot,
                    _minTargetDriveFreeBytes))
            {
                continue;
            }

            string? normalizedRoot = NormalizeDriveOrDirectoryRoot(drive.DriveRoot);
            if (normalizedRoot is not null && seenRoots.Add(normalizedRoot))
            {
                eligible.Add(ToInternalDriveCandidate(drive, normalizedRoot));
            }
        }

        return eligible
            .OrderByDescending(candidate => candidate.FreeBytes)
            .ThenBy(candidate => candidate.DriveRoot, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IReadOnlyList<string> DetectActiveBlockingProcesses()
    {
        HashSet<string> runningProcessSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (string runningName in _boundaries.ProcessInspector.GetRunningProcessNames())
        {
            if (!string.IsNullOrWhiteSpace(runningName))
            {
                runningProcessSet.Add(StripExeSuffix(runningName.Trim()));
            }
        }

        return BlockingDevProcessNames
            .Where(runningProcessSet.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private long MeasureCacheRootsTotalBytes(IReadOnlyList<string> cacheRoots)
    {
        long totalBytes = 0;
        foreach (string cacheRoot in cacheRoots)
        {
            totalBytes += MeasureDirectoryBytesSafely(cacheRoot);
        }

        return totalBytes;
    }

    private long MeasureDirectoryBytesSafely(string rootDirectory)
    {
        DirectoryByteCounter counter = new();
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0 && counter.VisitedEntries < MaxVisitedEntriesPerCacheRoot)
        {
            AccumulateCacheDirectoryBytes(pendingDirectories.Pop(), pendingDirectories, counter);
        }

        return counter.TotalBytes;
    }

    private void AccumulateCacheDirectoryBytes(
        string directoryPath,
        Stack<string> pendingDirectories,
        DirectoryByteCounter counter)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _boundaries.FileSystem.EnumerateEntriesSkippingReparse(directoryPath))
            {
                if (counter.VisitedEntries >= MaxVisitedEntriesPerCacheRoot)
                {
                    break;
                }

                counter.VisitedEntries++;
                if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
                {
                    continue;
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
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Skip inaccessible subdirectories when estimating cache size.
        }
    }

    private ResolvedConfig BuildSafeRelocationConfig(
        string normalizedTargetDrive,
        string targetDevCacheRoot,
        IReadOnlyList<ResolvedAgeDeleteRule> rules) =>
        new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            TargetDrive = normalizedTargetDrive,
            ScanDepth = DefaultPlanScanDepth,
            Machine = new ResolvedMachineProfile(
                _boundaries.SystemEnvironment.GetMachineName(),
                "Portable",
                targetDevCacheRoot),
            DefaultDatabasePath = string.Empty,
            UserProfilePath = ReadTrimmedEnvironmentVariable("USERPROFILE") ?? string.Empty,
            LocalAppDataPath = ReadTrimmedEnvironmentVariable("LOCALAPPDATA") ?? string.Empty,
            KnownScanRoots = [],
            ActiveDevProcesses = BlockingDevProcessNames,
            AgeDeleteRules = rules,
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

    private static List<ResolvedAgeDeleteRule> BuildSystemDriveCacheRules(IReadOnlyList<string> cacheRoots)
    {
        List<ResolvedAgeDeleteRule> rules = new(cacheRoots.Count * 2);
        for (int index = 0; index < cacheRoots.Count; index++)
        {
            string root = cacheRoots[index];
            string prefix = $"dev-relocate-{index + 1}";
            rules.Add(CreateZeroAgeRule($"{prefix}-files", root, TargetEntryKind.File));
            rules.Add(CreateZeroAgeRule($"{prefix}-dirs", root, TargetEntryKind.Directory));
        }

        return rules;
    }

    private static ResolvedAgeDeleteRule CreateZeroAgeRule(
        string id,
        string normalizedRoot,
        TargetEntryKind targetKind) =>
        new()
        {
            Id = id,
            Tier = RuleTier.Safe,
            ResolvedRoot = normalizedRoot,
            TargetKind = targetKind,
            EmptyOnly = false,
            GlobPatterns = [],
            MinAgeHours = 0
        };

    private string? TryNormalizeExistingSafeDirectory(string? rawPath, string targetDrive)
    {
        string? normalizedPath = TryNormalizeTargetDriveSubpath(rawPath, targetDrive);
        if (normalizedPath is null || HasReparseOrCloudAncestor(normalizedPath))
        {
            return null;
        }

        if (!_boundaries.FileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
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
            _boundaries.FileSystem.NormalizeLongPath(rawPath));
        if (!PathNormalization.HasValidDriveRootPrefix(normalized) || PathNormalization.IsDriveRoot(normalized))
        {
            return null;
        }

        string rootDrive = PathNormalization.NormalizeDriveRoot(normalized[..3]);
        return string.Equals(rootDrive, targetDrive, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : null;
    }

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (_boundaries.FileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasReparseOrCloudAttributesIfPresent(string directoryPath) =>
        _boundaries.FileSystem.TryGetRawAttributes(directoryPath, out int rawAttributes)
        && (FileAttributeFlags.IsReparsePoint(rawAttributes) || FileAttributeFlags.IsCloudPlaceholder(rawAttributes));

    private string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? rawValue = _boundaries.SystemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(rawValue) ? null : rawValue.Trim();
    }

    private static bool VerifyExistingSafeDirectoryOnDisk(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return false;
        }

        try
        {
            int rawAttributes = unchecked((int)File.GetAttributes(directoryPath));
            return IsSafeDirectoryAttributes(rawAttributes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static StorageDriveDescriptor? FindDriveByNormalizedRoot(
        IReadOnlyList<StorageDriveDescriptor> drives,
        string normalizedDestination)
    {
        foreach (StorageDriveDescriptor drive in drives)
        {
            string? candidateRoot = NormalizeDriveOrDirectoryRoot(drive.DriveRoot);
            if (candidateRoot is not null
                && string.Equals(candidateRoot, normalizedDestination, StringComparison.OrdinalIgnoreCase))
            {
                return drive;
            }
        }

        return null;
    }

    private string BuildDriveRejectionMessage(StorageDriveDescriptor drive, string normalizedTargetDrive)
    {
        string? driveLetterRoot = TryExtractDriveRoot(drive.DriveRoot);
        if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !IsAllowedInternalBusKind(drive.BusKind))
        {
            return $"Drive '{drive.DriveRoot}' is not an eligible internal fixed drive (type={drive.DriveType}, bus={drive.BusKind}, ready={drive.IsReady}).";
        }

        if (driveLetterRoot is not null
            && string.Equals(driveLetterRoot, normalizedTargetDrive, StringComparison.OrdinalIgnoreCase))
        {
            return $"Drive '{drive.DriveRoot}' is the system target drive and cannot be used as a relocation destination.";
        }

        if (driveLetterRoot is not null
            && !string.IsNullOrEmpty(_portableHostDriveRoot)
            && string.Equals(driveLetterRoot, _portableHostDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return $"Drive '{drive.DriveRoot}' hosts the portable app and is excluded as a relocation destination.";
        }

        return $"Drive '{drive.DriveRoot}' has insufficient free space ({DriftAnalyzer.FormatBytes(drive.FreeBytes)} free; requires at least {DriftAnalyzer.FormatBytes(_minTargetDriveFreeBytes)}).";
    }

    private static string BuildVerificationFailureDetails(
        IReadOnlyList<string> missingDirectories,
        IReadOnlyList<string> mismatchedVars)
    {
        List<string> issues = [];
        if (missingDirectories.Count > 0)
        {
            issues.Add($"Missing target directories: {string.Join(", ", missingDirectories)}");
        }

        if (mismatchedVars.Count > 0)
        {
            issues.Add($"User environment variables failed read-back verification: {string.Join(", ", mismatchedVars)}");
        }

        return string.Join("; ", issues) + ".";
    }

    private static InternalDriveCandidate ToInternalDriveCandidate(
        StorageDriveDescriptor drive,
        string normalizedRoot) =>
        new()
        {
            DriveRoot = normalizedRoot,
            BusKind = drive.BusKind,
            TotalBytes = drive.TotalBytes,
            FreeBytes = drive.FreeBytes,
            SuggestedDevCacheRoot = Path.Combine(normalizedRoot, DevCacheFolderName)
        };

    private static DevRelocationResult CreateFailureResult(
        string targetDevCacheRoot,
        IReadOnlyList<string> blockingProcesses,
        string details) =>
        new()
        {
            Succeeded = false,
            TargetDevCacheRoot = targetDevCacheRoot,
            BytesClearedFromSystemDrive = 0,
            AppliedEnvironmentVariables = EmptyEnvironmentVariables,
            BlockingProcesses = blockingProcesses,
            Details = details
        };

    private static DevRelocationResult CreatePartialFailureResult(
        string targetDevCacheRoot,
        long bytesCleared,
        IReadOnlyDictionary<string, string> appliedVars,
        string details) =>
        new()
        {
            Succeeded = false,
            TargetDevCacheRoot = targetDevCacheRoot,
            BytesClearedFromSystemDrive = bytesCleared,
            AppliedEnvironmentVariables = appliedVars,
            BlockingProcesses = [],
            Details = details
        };

    private static bool IsAllowedInternalBusKind(StorageBusKind busKind) => busKind is
        StorageBusKind.Nvme
        or StorageBusKind.Sata
        or StorageBusKind.Ata
        or StorageBusKind.Atapi
        or StorageBusKind.Sas
        or StorageBusKind.Scsi
        or StorageBusKind.Raid
        or StorageBusKind.Spaces
        or StorageBusKind.Scm;

    private static string? TryExtractDriveRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        if (PathNormalization.HasValidDriveRootPrefix(trimmed))
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        return null;
    }

    private static string? NormalizeDriveOrDirectoryRoot(string? rawRoot)
    {
        if (string.IsNullOrWhiteSpace(rawRoot))
        {
            return null;
        }

        string trimmed = rawRoot.Trim().Replace('/', '\\');
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        if (!PathNormalization.HasValidDriveRootPrefix(trimmed))
        {
            return null;
        }

        return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(trimmed);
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

    private static string StripExeSuffix(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static void ValidateBoundaries(DevRelocatorBoundaries boundaries)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(boundaries.FileSystem);
        ArgumentNullException.ThrowIfNull(boundaries.ProcessInspector);
        ArgumentNullException.ThrowIfNull(boundaries.SystemEnvironment);
        ArgumentNullException.ThrowIfNull(boundaries.StorageDriveInspector);
        ArgumentNullException.ThrowIfNull(boundaries.UserEnvironment);
        ArgumentNullException.ThrowIfNull(boundaries.ActionRunner);
    }

    private sealed class DirectoryByteCounter
    {
        public long TotalBytes { get; set; }
        public int VisitedEntries { get; set; }
    }

    private sealed record DestinationDriveSelection(InternalDriveCandidate? Candidate, string RejectionDetails);

    private sealed record EnvironmentVerificationSummary(
        IReadOnlyDictionary<string, string> VerifiedVariables,
        IReadOnlyList<string> MismatchedVariables);

    private sealed class RelocationTargetLayout
    {
        private RelocationTargetLayout(string devCacheRoot)
        {
            DevCacheRoot = devCacheRoot;
            NugetPackagesDir = Path.Combine(devCacheRoot, "nuget-packages");
            NugetHttpCacheDir = Path.Combine(devCacheRoot, "nuget-http-cache");
            NpmCacheDir = Path.Combine(devCacheRoot, "npm-cache");
            PipCacheDir = Path.Combine(devCacheRoot, "pip-cache");
            AllTargetDirectories = [NugetPackagesDir, NugetHttpCacheDir, NpmCacheDir, PipCacheDir];
            EnvironmentVariables = new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [NugetPackagesEnvVar] = NugetPackagesDir,
                    [NugetHttpCacheEnvVar] = NugetHttpCacheDir,
                    [NpmConfigCacheEnvVar] = NpmCacheDir,
                    [PipCacheDirEnvVar] = PipCacheDir
                });
        }

        public string DevCacheRoot { get; }
        public string NugetPackagesDir { get; }
        public string NugetHttpCacheDir { get; }
        public string NpmCacheDir { get; }
        public string PipCacheDir { get; }
        public IReadOnlyList<string> AllTargetDirectories { get; }
        public IReadOnlyDictionary<string, string> EnvironmentVariables { get; }

        public static RelocationTargetLayout FromRoot(string devCacheRoot) => new(devCacheRoot);
    }

    private sealed class NoOpToolCommandRunner : IToolCommandRunner
    {
        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments) =>
            new(
                ExitCode: -1,
                StandardOutput: string.Empty,
                StandardError: "External tool commands are disabled during dev cache cleanup.",
                FailedToStart: true,
                ErrorMessage: "External tool commands are disabled during dev cache cleanup.");
    }
}
