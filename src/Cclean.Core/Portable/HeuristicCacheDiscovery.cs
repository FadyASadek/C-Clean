using System.IO.Enumeration;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Planning;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record HeuristicDiscoveryBoundaries(
    IFileSystemBoundary FileSystem,
    IProcessInspector ProcessInspector,
    IProcessExecutableInspector ProcessExecutableInspector,
    IFileLockInspector FileLockInspector,
    ISystemEnvironmentBoundary SystemEnvironment)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(FileSystem);
        ArgumentNullException.ThrowIfNull(ProcessInspector);
        ArgumentNullException.ThrowIfNull(ProcessExecutableInspector);
        ArgumentNullException.ThrowIfNull(FileLockInspector);
        ArgumentNullException.ThrowIfNull(SystemEnvironment);
    }

    internal string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? rawValue = SystemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(rawValue) ? null : rawValue.Trim();
    }

    internal string? TryNormalizeExistingSafeDirectory(string? rawPath, string targetDrive)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !PathNormalization.HasValidDriveRootPrefix(rawPath))
        {
            return null;
        }

        string normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            FileSystem.NormalizeLongPath(rawPath));
        if (!PathNormalization.HasValidDriveRootPrefix(normalized)
            || PathNormalization.IsDriveRoot(normalized)
            || !string.Equals(PathNormalization.NormalizeDriveRoot(normalized[..3]), targetDrive, StringComparison.OrdinalIgnoreCase)
            || HasReparseOrCloudAncestor(normalized))
        {
            return null;
        }

        return FileSystem.TryGetRawAttributes(normalized, out int rawAttributes)
            && IsSafeDirectoryAttributes(rawAttributes)
            ? normalized
            : null;
    }

    internal IReadOnlyList<DirectoryEntrySnapshot> EnumerateSafeSubdirectories(string directoryPath)
    {
        try
        {
            return FileSystem.EnumerateEntriesSkippingReparse(directoryPath)
                .Where(entry => entry.IsDirectory && IsSafeDirectoryAttributes(entry.RawAttributes))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    internal IReadOnlyList<DirectoryEntrySnapshot>? ReadAuditEntriesOrNull(string directoryPath)
    {
        try
        {
            return FileSystem.EnumerateAllEntriesForAudit(directoryPath).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal IReadOnlyList<string> CaptureNormalizedRunningExecutables()
    {
        List<string> normalizedPaths = [];
        foreach (string rawExePath in ProcessExecutableInspector.GetRunningProcessExecutablePaths())
        {
            if (PathNormalization.HasValidDriveRootPrefix(rawExePath))
            {
                string longPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                    FileSystem.NormalizeLongPath(rawExePath));
                normalizedPaths.Add(longPath);
            }
        }

        return normalizedPaths;
    }

    internal static string? CombineIfBasePresent(string? basePath, params string[] segments)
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

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (FileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);
}

public sealed class HeuristicCacheDiscovery
{
    public const long DefaultMinCacheBytes = 50L * 1024 * 1024;

    private const int MaxWalkDepth = 5;
    private const int MaxRestartManagerSampleFiles = 32;
    private const int MinAlphanumericAppNameLength = 3;
    private const int DefaultPortableScanDepth = 3;
    private const string UpdaterFolderSuffix = "-updater";
    private const string UserDataSegmentName = "User Data";
    private const string CacheDataSegmentName = "Cache_Data";
    private const string PendingSegmentName = "pending";

    private static readonly TimeSpan RestartManagerTimeout = TimeSpan.FromMilliseconds(1500);

    private static readonly HashSet<string> BuiltInCoveredTopLevelSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord",
        "Spotify",
        "CrashDumps",
        "Temp",
        "NuGet",
        "npm-cache",
        "pip",
        "NVIDIA",
        "NVIDIA Corporation",
        "AMD",
        "Intel",
        "D3DSCache",
        "CapCut",
        "Canva",
        "Zoom",
        "WebEx",
        "CiscoSpark",
        "Apple Computer",
        "Apple",
        "Code",
        "JetBrains",
        "Postman",
        "Docker",
        "Package Cache"
    };

    private static readonly HashSet<string> BuiltInCoveredRelativePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        @"Google\Chrome",
        @"Microsoft\Edge",
        @"BraveSoftware\Brave-Browser",
        @"Mozilla\Firefox",
        @"Microsoft\Teams",
        @"Adobe\Common",
        @"Microsoft\Windows\Explorer",
        @"Microsoft\Windows\WER",
        @"Microsoft\Windows Defender",
        @"Microsoft\Crypto",
        @"Microsoft\Protect",
        @"Microsoft\Credentials",
        @"Microsoft\Vault",
        @"Microsoft\Windows\DeliveryOptimization",
        @"Packages\MSTeams_8wekyb3d8bbwe"
    };

    private static readonly HashSet<string> ForbiddenDirectorySegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Local Storage",
        "Session Storage",
        "IndexedDB",
        "MobileSync",
        "Backup",
        "Projects",
        "Extensions",
        "Databases",
        "Profiles",
        "tdata",
        "config",
        "settings",
        "keychain",
        "Credentials"
    };

    private static readonly HashSet<string> HighConfidenceSingleSegmentLeaves = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code Cache",
        "GPUCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "GrShaderCache",
        "ShaderCache",
        "DXCache",
        "GLCache"
    };

    private static readonly HashSet<string> ForbiddenContaminationFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies",
        "Login Data",
        "Web Data",
        "History",
        "Bookmarks",
        "Preferences",
        "settings.json",
        "logins.json",
        "key4.db",
        "cert9.db"
    };

    private static readonly HashSet<string> ForbiddenContaminationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sqlite",
        ".sqlite3",
        ".kdbx",
        ".wallet",
        ".pfx",
        ".p12"
    };

    private static readonly HashSet<string> LevelDbProtectedSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Local Storage",
        "IndexedDB"
    };

    private static readonly string[] AllowedDbCacheGlobs = ["thumbcache_*.db", "iconcache_*.db"];

    private readonly HeuristicDiscoveryBoundaries _boundaries;
    private readonly long _minCacheBytes;
    private readonly PlanGenerator _planGenerator;

    public HeuristicCacheDiscovery(
        HeuristicDiscoveryBoundaries boundaries,
        TimeProvider? timeProvider = null,
        long minCacheBytes = DefaultMinCacheBytes)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        boundaries.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(minCacheBytes);

        _boundaries = boundaries;
        _minCacheBytes = minCacheBytes;
        _planGenerator = new PlanGenerator(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            new WslAdvisor(boundaries.FileSystem, boundaries.ProcessInspector),
            timeProvider ?? TimeProvider.System);
    }

    public IReadOnlyList<PortableDiscoveredSubItem> Discover(
        string targetDrive,
        IReadOnlySet<string>? excludedRootPaths = null,
        CancellationToken cancellationToken = default)
    {
        string normalizedDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        IReadOnlyList<ScanRootSpec> scanRoots = ResolveScanRoots(normalizedDrive);
        if (scanRoots.Count == 0)
        {
            return [];
        }

        DiscoveryContext context = CreateDiscoveryContext(normalizedDrive, scanRoots, excludedRootPaths);
        DiscoveryWalkState walkState = new(context, cancellationToken);

        foreach (ScanRootSpec scanRoot in scanRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DiscoverWithinScanRoot(scanRoot, walkState);
        }

        return walkState.DiscoveredItems
            .OrderByDescending(item => item.ReclaimableBytes)
            .ThenBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IReadOnlyList<ScanRootSpec> ResolveScanRoots(string normalizedDrive)
    {
        string? userProfile = _boundaries.ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = _boundaries.ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? HeuristicDiscoveryBoundaries.CombineIfBasePresent(userProfile, "AppData", "Local");
        string? localLow = HeuristicDiscoveryBoundaries.CombineIfBasePresent(userProfile, "AppData", "LocalLow");
        string? appData = _boundaries.ReadTrimmedEnvironmentVariable("APPDATA")
            ?? HeuristicDiscoveryBoundaries.CombineIfBasePresent(userProfile, "AppData", "Roaming");
        string programData = _boundaries.ReadTrimmedEnvironmentVariable("ProgramData")
            ?? _boundaries.ReadTrimmedEnvironmentVariable("ALLUSERSPROFILE")
            ?? Path.Combine(normalizedDrive, "ProgramData");

        (string Tag, string? RawPath)[] candidates =
        [
            ("local", localAppData),
            ("locallow", localLow),
            ("roaming", appData),
            ("programdata", programData)
        ];

        return CollectUniqueSafeScanRoots(candidates, normalizedDrive);
    }

    private IReadOnlyList<ScanRootSpec> CollectUniqueSafeScanRoots(
        IReadOnlyList<(string Tag, string? RawPath)> candidates,
        string normalizedDrive)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<ScanRootSpec> roots = [];

        foreach ((string tag, string? rawPath) in candidates)
        {
            string? safeRoot = _boundaries.TryNormalizeExistingSafeDirectory(rawPath, normalizedDrive);
            if (safeRoot is not null && seenRoots.Add(safeRoot))
            {
                roots.Add(new ScanRootSpec(tag, safeRoot));
            }
        }

        return roots;
    }

    private DiscoveryContext CreateDiscoveryContext(
        string normalizedDrive,
        IReadOnlyList<ScanRootSpec> scanRoots,
        IReadOnlySet<string>? excludedRootPaths)
    {
        string userProfile = _boundaries.ReadTrimmedEnvironmentVariable("USERPROFILE") ?? string.Empty;
        string localAppData = _boundaries.ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? HeuristicDiscoveryBoundaries.CombineIfBasePresent(userProfile, "AppData", "Local")
            ?? string.Empty;

        return new DiscoveryContext
        {
            TargetDrive = normalizedDrive,
            MachineName = _boundaries.SystemEnvironment.GetMachineName(),
            UserProfilePath = userProfile,
            LocalAppDataPath = localAppData,
            WalkPolicy = new SafetyPolicy(normalizedDrive, scanRoots.Select(root => root.Path).ToList()),
            ExcludedRoots = NormalizeExcludedPaths(excludedRootPaths),
            RunningProcesses = new RunningProcessSnapshot(
                BuildNormalizedRunningProcessMap(),
                _boundaries.CaptureNormalizedRunningExecutables())
        };
    }

    private Dictionary<string, string> BuildNormalizedRunningProcessMap()
    {
        Dictionary<string, string> normalizedNameToDisplay = new(StringComparer.Ordinal);
        foreach (string rawName in _boundaries.ProcessInspector.GetRunningProcessNames())
        {
            string cleanName = StripExeSuffix(rawName.Trim());
            string normalized = NormalizeAlphanumeric(cleanName);
            if (normalized.Length >= MinAlphanumericAppNameLength)
            {
                normalizedNameToDisplay.TryAdd(normalized, cleanName);
            }
        }

        return normalizedNameToDisplay;
    }

    private void DiscoverWithinScanRoot(ScanRootSpec scanRoot, DiscoveryWalkState state)
    {
        Queue<WalkNode> pendingNodes = new();
        EnqueueTopLevelAppDirectories(scanRoot, state, pendingNodes);

        while (pendingNodes.Count > 0)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            InspectChildDirectories(pendingNodes.Dequeue(), state, pendingNodes);
        }
    }

    private void EnqueueTopLevelAppDirectories(
        ScanRootSpec scanRoot,
        DiscoveryWalkState state,
        Queue<WalkNode> pendingNodes)
    {
        foreach (DirectoryEntrySnapshot topEntry in _boundaries.EnumerateSafeSubdirectories(scanRoot.Path))
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            if (ShouldSkipTopLevelDirectory(topEntry, state.Context))
            {
                continue;
            }

            pendingNodes.Enqueue(new WalkNode
            {
                RootTag = scanRoot.Tag,
                FullPath = topEntry.FullPath,
                AppRootDirectory = topEntry.FullPath,
                TopLevelSegment = topEntry.Name,
                CurrentName = topEntry.Name,
                RelativeFromScanRoot = topEntry.Name,
                Depth = 1
            });
        }
    }

    private void InspectChildDirectories(
        WalkNode parentNode,
        DiscoveryWalkState state,
        Queue<WalkNode> pendingNodes)
    {
        int childDepth = parentNode.Depth + 1;
        foreach (DirectoryEntrySnapshot childEntry in _boundaries.EnumerateSafeSubdirectories(parentNode.FullPath))
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            string relativeFromScanRoot = $"{parentNode.RelativeFromScanRoot}\\{childEntry.Name}";
            if (ShouldSkipNestedDirectory(childEntry, relativeFromScanRoot, state.Context))
            {
                continue;
            }

            ChildDirectoryStep childStep = new(parentNode, childEntry, relativeFromScanRoot, childDepth);
            EvaluateOrEnqueueChildDirectory(childStep, state, pendingNodes);
        }
    }

    private void EvaluateOrEnqueueChildDirectory(
        ChildDirectoryStep childStep,
        DiscoveryWalkState state,
        Queue<WalkNode> pendingNodes)
    {
        LeafDecision decision = ClassifyChildDirectory(childStep.ParentNode.CurrentName, childStep.ChildEntry);
        if (decision is LeafDecision.MatchHigh or LeafDecision.MatchMedium)
        {
            HeuristicConfidence confidence = decision == LeafDecision.MatchHigh
                ? HeuristicConfidence.High
                : HeuristicConfidence.Medium;
            EvaluateMatchedLeaf(CreateMatchedLeafCandidate(childStep, confidence), state);
            return;
        }

        if (decision == LeafDecision.Descend && childStep.ChildDepth < MaxWalkDepth)
        {
            pendingNodes.Enqueue(CreateDescendantWalkNode(childStep));
        }
    }

    private LeafDecision ClassifyChildDirectory(string parentName, DirectoryEntrySnapshot childEntry)
    {
        if (string.Equals(childEntry.Name, UserDataSegmentName, StringComparison.OrdinalIgnoreCase))
        {
            return LeafDecision.Descend;
        }

        if (IsHighConfidenceTwoSegmentLeaf(parentName, childEntry.Name)
            || HighConfidenceSingleSegmentLeaves.Contains(childEntry.Name))
        {
            return LeafDecision.MatchHigh;
        }

        if (IsUpdaterPendingLeaf(parentName, childEntry.Name))
        {
            return LeafDecision.MatchMedium;
        }

        if (IsStandaloneCacheSegment(childEntry.Name))
        {
            return HasDirectSubdirectory(childEntry.FullPath, CacheDataSegmentName)
                ? LeafDecision.Descend
                : LeafDecision.MatchMedium;
        }

        return LeafDecision.Descend;
    }

    private void EvaluateMatchedLeaf(MatchedLeafCandidate candidate, DiscoveryWalkState state)
    {
        if (ContainsExcludedDescendant(candidate.LeafPath, state.Context.ExcludedRoots))
        {
            return;
        }

        LeafSubtreeAudit? audit = AuditLeafSubtree(
            candidate.LeafPath,
            state.Context.WalkPolicy,
            state.CancellationToken);
        if (audit is null || audit.TotalBytes < _minCacheBytes || (audit.TotalBytes == 0 && audit.FileCount == 0))
        {
            return;
        }

        PortableDiscoveredSubItem? subItem = BuildDiscoveredSubItem(candidate, audit, state);
        if (subItem is not null)
        {
            state.DiscoveredItems.Add(subItem);
        }
    }

    private LeafSubtreeAudit? AuditLeafSubtree(
        string leafPath,
        SafetyPolicy walkPolicy,
        CancellationToken cancellationToken)
    {
        Queue<string> pendingDirs = new();
        pendingDirs.Enqueue(leafPath);
        LeafAuditAccumulator accumulator = new();

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DirectoryEntrySnapshot>? entries = _boundaries.ReadAuditEntriesOrNull(pendingDirs.Dequeue());
            if (entries is null || !AccumulateSafeAuditEntries(entries, walkPolicy, pendingDirs, accumulator))
            {
                return null;
            }
        }

        return accumulator.BuildAuditSnapshot();
    }

    private static bool AccumulateSafeAuditEntries(
        IReadOnlyList<DirectoryEntrySnapshot> entries,
        SafetyPolicy walkPolicy,
        Queue<string> pendingDirs,
        LeafAuditAccumulator accumulator)
    {
        foreach (DirectoryEntrySnapshot entry in entries)
        {
            if (IsContaminatedOrUnsafeEntry(entry, walkPolicy))
            {
                return false;
            }

            if (entry.IsDirectory)
            {
                pendingDirs.Enqueue(entry.FullPath);
            }
            else
            {
                accumulator.RecordFile(entry);
            }
        }

        return true;
    }

    private static bool IsContaminatedOrUnsafeEntry(DirectoryEntrySnapshot entry, SafetyPolicy walkPolicy)
    {
        if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes)
            || HardProtectedPaths.IsHardProtected(entry.FullPath, walkPolicy))
        {
            return true;
        }

        return entry.IsDirectory
            ? ForbiddenDirectorySegments.Contains(entry.Name)
            : IsContaminatedFile(entry);
    }

    private static bool IsContaminatedFile(DirectoryEntrySnapshot fileEntry)
    {
        if (ForbiddenContaminationFileNames.Contains(fileEntry.Name))
        {
            return true;
        }

        string extension = Path.GetExtension(fileEntry.Name);
        if (ForbiddenContaminationExtensions.Contains(extension))
        {
            return true;
        }

        if (string.Equals(extension, ".db", StringComparison.OrdinalIgnoreCase))
        {
            return !MatchesAllowedDbCacheGlob(fileEntry.Name);
        }

        return string.Equals(extension, ".ldb", StringComparison.OrdinalIgnoreCase)
            && IsInsideProtectedLevelDbFolder(fileEntry.FullPath);
    }

    private static bool MatchesAllowedDbCacheGlob(string fileName)
    {
        foreach (string glob in AllowedDbCacheGlobs)
        {
            if (FileSystemName.MatchesSimpleExpression(glob, fileName, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideProtectedLevelDbFolder(string fullPath)
    {
        string[] segments = PathNormalization.GetPathSegmentsBelowDriveRoot(fullPath);
        for (int index = 0; index < segments.Length - 1; index++)
        {
            if (LevelDbProtectedSegments.Contains(segments[index]))
            {
                return true;
            }
        }

        return false;
    }

    private PortableDiscoveredSubItem? BuildDiscoveredSubItem(
        MatchedLeafCandidate candidate,
        LeafSubtreeAudit audit,
        DiscoveryWalkState state)
    {
        string appName = DeriveAppName(candidate.TopLevelSegment);
        IReadOnlyList<string> blockingProcesses = DetectBlockingProcesses(
            appName,
            candidate.AppRootDirectory,
            audit.SampleFiles,
            state.Context.RunningProcesses);

        string itemId = AllocateUniqueItemId(candidate.RootTag, candidate.RelativeFromScanRoot, state.UsedIds);
        ResolvedConfig trustedConfig = BuildTrustedLeafConfig(itemId, candidate.LeafPath, state.Context);
        CleanupPlan plan = _planGenerator.Generate(trustedConfig, PlanTier.Safe);

        if (HasHardGuardrailRejection(plan) || (plan.AgeDeleteItems.Count == 0 && blockingProcesses.Count == 0))
        {
            return null;
        }

        return TryAssembleSubItem(
            new SubItemAssemblyInput(itemId, appName, candidate, audit, blockingProcesses, plan, trustedConfig));
    }

    private PortableDiscoveredSubItem? TryAssembleSubItem(SubItemAssemblyInput input)
    {
        bool hasPlannedItems = input.Plan.AgeDeleteItems.Count > 0;
        long reclaimableBytes = hasPlannedItems
            ? input.Plan.AgeDeleteItems.Sum(item => item.SizeBytes)
            : input.Audit.TotalBytes;
        if (reclaimableBytes < _minCacheBytes)
        {
            return null;
        }

        long itemCount = hasPlannedItems
            ? input.Plan.AgeDeleteItems.Sum(item => (long)Math.Max(1, item.FileCount))
            : input.Audit.FileCount;
        bool isSelectable = input.BlockingProcesses.Count == 0 && hasPlannedItems;

        return new PortableDiscoveredSubItem
        {
            Id = input.ItemId,
            AppName = input.AppName,
            RelativeLeafLabel = ExtractRelativeLeafLabel(input.Candidate.AppRootDirectory, input.Candidate.LeafPath),
            FullPath = input.Candidate.LeafPath,
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            Confidence = input.Candidate.Confidence,
            IsSelectable = isSelectable,
            CheckedByDefault = isSelectable && input.Candidate.Confidence == HeuristicConfidence.High,
            BlockingProcesses = input.BlockingProcesses,
            RequiredClosedProcesses = BuildRequiredClosedProcesses(
                input.AppName,
                input.Candidate.TopLevelSegment,
                input.BlockingProcesses),
            Plan = input.Plan,
            TrustedConfig = input.TrustedConfig
        };
    }

    private static bool HasHardGuardrailRejection(CleanupPlan plan)
    {
        foreach (SkippedCandidateItem skipped in plan.SkippedCandidates)
        {
            if (Enum.TryParse(skipped.ReasonCode, ignoreCase: false, out PathGuardStatus status)
                && PathValidationOutcome.IsHardRejection(status))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<string> DetectBlockingProcesses(
        string appName,
        string appRootDirectory,
        IReadOnlyList<string> sampleFiles,
        RunningProcessSnapshot runningProcesses)
    {
        HashSet<string> blockers = new(StringComparer.OrdinalIgnoreCase);

        AddMatchingProcessNameBlocker(appName, runningProcesses, blockers);
        AddExecutablePathBlockers(appRootDirectory, runningProcesses.ExecutablePaths, blockers);
        AddFileLockBlockers(appName, sampleFiles, blockers);

        return blockers.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddMatchingProcessNameBlocker(
        string appName,
        RunningProcessSnapshot runningProcesses,
        HashSet<string> blockers)
    {
        string normalizedAppName = NormalizeAlphanumeric(appName);
        if (normalizedAppName.Length >= MinAlphanumericAppNameLength
            && runningProcesses.NormalizedNamesToDisplay.TryGetValue(normalizedAppName, out string? runningName))
        {
            blockers.Add(runningName);
        }
    }

    private static void AddExecutablePathBlockers(
        string appRootDirectory,
        IReadOnlyList<string> runningExecutablePaths,
        HashSet<string> blockers)
    {
        foreach (string executablePath in runningExecutablePaths)
        {
            if (!PathNormalization.IsEqualOrDescendantOf(executablePath, appRootDirectory))
            {
                continue;
            }

            string processName = Path.GetFileNameWithoutExtension(executablePath);
            if (!string.IsNullOrWhiteSpace(processName))
            {
                blockers.Add(processName);
            }
        }
    }

    private void AddFileLockBlockers(
        string appName,
        IReadOnlyList<string> sampleFiles,
        HashSet<string> blockers)
    {
        if (sampleFiles.Count == 0)
        {
            return;
        }

        FileLockInspectionResult lockResult = _boundaries.FileLockInspector.InspectFiles(
            sampleFiles,
            RestartManagerTimeout);
        if (!lockResult.IsLockedByActiveProcess)
        {
            return;
        }

        int blockersBefore = blockers.Count;
        foreach (string processName in lockResult.LockingProcessNames)
        {
            string cleanName = StripExeSuffix(processName.Trim());
            if (cleanName.Length > 0)
            {
                blockers.Add(cleanName);
            }
        }

        if (blockers.Count == blockersBefore)
        {
            blockers.Add(string.IsNullOrWhiteSpace(appName) ? "ActiveProcess" : appName);
        }
    }

    private static IReadOnlyList<string> BuildRequiredClosedProcesses(
        string appName,
        string topLevelSegment,
        IReadOnlyList<string> blockingProcesses)
    {
        HashSet<string> required = new(blockingProcesses, StringComparer.OrdinalIgnoreCase);

        if (NormalizeAlphanumeric(appName).Length >= MinAlphanumericAppNameLength)
        {
            required.Add(appName);
            string compactAppName = appName.Replace(" ", string.Empty, StringComparison.Ordinal);
            if (compactAppName.Length >= MinAlphanumericAppNameLength)
            {
                required.Add(compactAppName);
            }
        }

        string strippedSegment = StripUpdaterSuffix(topLevelSegment);
        if (NormalizeAlphanumeric(strippedSegment).Length >= MinAlphanumericAppNameLength)
        {
            required.Add(strippedSegment);
        }

        return required.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static ResolvedConfig BuildTrustedLeafConfig(
        string itemId,
        string leafPath,
        DiscoveryContext context) =>
        new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            TargetDrive = context.TargetDrive,
            ScanDepth = DefaultPortableScanDepth,
            Machine = new ResolvedMachineProfile(context.MachineName, "Portable", string.Empty),
            DefaultDatabasePath = string.Empty,
            UserProfilePath = context.UserProfilePath,
            LocalAppDataPath = context.LocalAppDataPath,
            KnownScanRoots = [],
            ActiveDevProcesses = [],
            AgeDeleteRules =
            [
                CreateImmediateLeafRule($"{itemId}-files", leafPath, TargetEntryKind.File),
                CreateImmediateLeafRule($"{itemId}-dirs", leafPath, TargetEntryKind.Directory)
            ],
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

    private static ResolvedAgeDeleteRule CreateImmediateLeafRule(
        string ruleId,
        string leafPath,
        TargetEntryKind targetKind) =>
        new()
        {
            Id = ruleId,
            Tier = RuleTier.Safe,
            ResolvedRoot = leafPath,
            TargetKind = targetKind,
            EmptyOnly = false,
            GlobPatterns = [],
            MinAgeHours = 0
        };

    private static MatchedLeafCandidate CreateMatchedLeafCandidate(
        ChildDirectoryStep childStep,
        HeuristicConfidence confidence) =>
        new()
        {
            RootTag = childStep.ParentNode.RootTag,
            AppRootDirectory = childStep.ParentNode.AppRootDirectory,
            TopLevelSegment = childStep.ParentNode.TopLevelSegment,
            LeafPath = childStep.ChildEntry.FullPath,
            RelativeFromScanRoot = childStep.RelativeFromScanRoot,
            Confidence = confidence
        };

    private static WalkNode CreateDescendantWalkNode(ChildDirectoryStep childStep) =>
        new()
        {
            RootTag = childStep.ParentNode.RootTag,
            FullPath = childStep.ChildEntry.FullPath,
            AppRootDirectory = childStep.ParentNode.AppRootDirectory,
            TopLevelSegment = childStep.ParentNode.TopLevelSegment,
            CurrentName = childStep.ChildEntry.Name,
            RelativeFromScanRoot = childStep.RelativeFromScanRoot,
            Depth = childStep.ChildDepth
        };

    private static bool ShouldSkipTopLevelDirectory(DirectoryEntrySnapshot entry, DiscoveryContext context) =>
        BuiltInCoveredTopLevelSegments.Contains(entry.Name)
        || ForbiddenDirectorySegments.Contains(entry.Name)
        || HardProtectedPaths.IsHardProtected(entry.FullPath, context.WalkPolicy)
        || IsWithinAnyExcludedRoot(entry.FullPath, context.ExcludedRoots);

    private static bool ShouldSkipNestedDirectory(
        DirectoryEntrySnapshot entry,
        string relativeFromScanRoot,
        DiscoveryContext context) =>
        BuiltInCoveredRelativePaths.Contains(relativeFromScanRoot)
        || ForbiddenDirectorySegments.Contains(entry.Name)
        || HardProtectedPaths.IsHardProtected(entry.FullPath, context.WalkPolicy)
        || IsWithinAnyExcludedRoot(entry.FullPath, context.ExcludedRoots);

    private static bool IsHighConfidenceTwoSegmentLeaf(string parentName, string childName) =>
        (IsStandaloneCacheSegment(parentName)
            && string.Equals(childName, CacheDataSegmentName, StringComparison.OrdinalIgnoreCase))
        || (string.Equals(parentName, "Service Worker", StringComparison.OrdinalIgnoreCase)
            && string.Equals(childName, "CacheStorage", StringComparison.OrdinalIgnoreCase))
        || (string.Equals(parentName, "Crashpad", StringComparison.OrdinalIgnoreCase)
            && string.Equals(childName, "reports", StringComparison.OrdinalIgnoreCase));

    private static bool IsUpdaterPendingLeaf(string parentName, string childName) =>
        parentName.EndsWith(UpdaterFolderSuffix, StringComparison.OrdinalIgnoreCase)
        && parentName.Length > UpdaterFolderSuffix.Length
        && string.Equals(childName, PendingSegmentName, StringComparison.OrdinalIgnoreCase);

    private static bool IsStandaloneCacheSegment(string directoryName) =>
        string.Equals(directoryName, "Cache", StringComparison.OrdinalIgnoreCase)
        || string.Equals(directoryName, "Caches", StringComparison.OrdinalIgnoreCase);

    private bool HasDirectSubdirectory(string directoryPath, string childDirectoryName)
    {
        string childPath = Path.Combine(directoryPath, childDirectoryName);
        return _boundaries.FileSystem.TryGetRawAttributes(childPath, out int childAttributes)
            && FileAttributeFlags.IsDirectory(childAttributes);
    }

    private IReadOnlyList<string> NormalizeExcludedPaths(IReadOnlySet<string>? excludedRootPaths)
    {
        if (excludedRootPaths is null || excludedRootPaths.Count == 0)
        {
            return [];
        }

        HashSet<string> normalizedSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (string rawPath in excludedRootPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !PathNormalization.HasValidDriveRootPrefix(rawPath))
            {
                continue;
            }

            string normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                _boundaries.FileSystem.NormalizeLongPath(rawPath));
            normalizedSet.Add(normalized);
        }

        return normalizedSet.ToList();
    }

    private static bool IsWithinAnyExcludedRoot(string candidatePath, IReadOnlyList<string> excludedRoots)
    {
        foreach (string excludedRoot in excludedRoots)
        {
            if (PathNormalization.IsEqualOrDescendantOf(candidatePath, excludedRoot))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsExcludedDescendant(string leafPath, IReadOnlyList<string> excludedRoots)
    {
        foreach (string excludedRoot in excludedRoots)
        {
            if (PathNormalization.IsEqualOrDescendantOf(excludedRoot, leafPath))
            {
                return true;
            }
        }

        return false;
    }

    private static string DeriveAppName(string topLevelSegment)
    {
        string stripped = StripUpdaterSuffix(topLevelSegment);
        if (stripped.Length == 0)
        {
            return topLevelSegment.Trim();
        }

        return IsAllLowercaseAscii(stripped)
            ? char.ToUpperInvariant(stripped[0]) + stripped[1..]
            : stripped;
    }

    private static string StripUpdaterSuffix(string rawSegment)
    {
        string trimmed = rawSegment.Trim();
        return trimmed.EndsWith(UpdaterFolderSuffix, StringComparison.OrdinalIgnoreCase)
            && trimmed.Length > UpdaterFolderSuffix.Length
            ? trimmed[..^UpdaterFolderSuffix.Length].TrimEnd('-', '_', ' ')
            : trimmed;
    }

    private static bool IsAllLowercaseAscii(string text)
    {
        bool hasAsciiLetter = false;
        foreach (char character in text)
        {
            if (char.IsAsciiLetterUpper(character))
            {
                return false;
            }

            if (char.IsAsciiLetterLower(character))
            {
                hasAsciiLetter = true;
            }
        }

        return hasAsciiLetter;
    }

    private static string ExtractRelativeLeafLabel(string appRootDirectory, string leafPath) =>
        leafPath.Length > appRootDirectory.Length + 1
            ? leafPath[(appRootDirectory.Length + 1)..]
            : Path.GetFileName(leafPath);

    private static string AllocateUniqueItemId(string rootTag, string relativeFromScanRoot, HashSet<string> usedIds)
    {
        string baseId = $"heuristic-{rootTag}-{SanitizeIdToken(relativeFromScanRoot)}";
        if (usedIds.Add(baseId))
        {
            return baseId;
        }

        int suffix = 2;
        while (!usedIds.Add($"{baseId}-{suffix}"))
        {
            suffix++;
        }

        return $"{baseId}-{suffix}";
    }

    private static string SanitizeIdToken(string rawText)
    {
        char[] buffer = new char[rawText.Length];
        for (int index = 0; index < rawText.Length; index++)
        {
            char character = rawText[index];
            buffer[index] = char.IsAsciiLetterOrDigit(character)
                ? char.ToLowerInvariant(character)
                : '-';
        }

        return new string(buffer).Trim('-');
    }

    private static string StripExeSuffix(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

    private static string NormalizeAlphanumeric(string text)
    {
        char[] buffer = new char[text.Length];
        int writeIndex = 0;

        foreach (char character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                buffer[writeIndex++] = char.ToLowerInvariant(character);
            }
        }

        return new string(buffer, 0, writeIndex);
    }

    private enum LeafDecision
    {
        Descend,
        MatchHigh,
        MatchMedium
    }

    private sealed record ScanRootSpec(string Tag, string Path);

    private sealed record RunningProcessSnapshot(
        Dictionary<string, string> NormalizedNamesToDisplay,
        IReadOnlyList<string> ExecutablePaths);

    private sealed class DiscoveryContext
    {
        public required string TargetDrive { get; init; }
        public required string MachineName { get; init; }
        public required string UserProfilePath { get; init; }
        public required string LocalAppDataPath { get; init; }
        public required SafetyPolicy WalkPolicy { get; init; }
        public required IReadOnlyList<string> ExcludedRoots { get; init; }
        public required RunningProcessSnapshot RunningProcesses { get; init; }
    }

    private sealed class DiscoveryWalkState(DiscoveryContext context, CancellationToken cancellationToken)
    {
        public DiscoveryContext Context { get; } = context;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public HashSet<string> UsedIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<PortableDiscoveredSubItem> DiscoveredItems { get; } = [];
    }

    private sealed class WalkNode
    {
        public required string RootTag { get; init; }
        public required string FullPath { get; init; }
        public required string AppRootDirectory { get; init; }
        public required string TopLevelSegment { get; init; }
        public required string CurrentName { get; init; }
        public required string RelativeFromScanRoot { get; init; }
        public required int Depth { get; init; }
    }

    private sealed record ChildDirectoryStep(
        WalkNode ParentNode,
        DirectoryEntrySnapshot ChildEntry,
        string RelativeFromScanRoot,
        int ChildDepth);

    private sealed class MatchedLeafCandidate
    {
        public required string RootTag { get; init; }
        public required string AppRootDirectory { get; init; }
        public required string TopLevelSegment { get; init; }
        public required string LeafPath { get; init; }
        public required string RelativeFromScanRoot { get; init; }
        public required HeuristicConfidence Confidence { get; init; }
    }

    private sealed record LeafSubtreeAudit(
        long TotalBytes,
        long FileCount,
        IReadOnlyList<string> SampleFiles);

    private sealed class LeafAuditAccumulator
    {
        private readonly List<string> _sampleFiles = new(MaxRestartManagerSampleFiles);
        private long _totalBytes;
        private long _fileCount;

        public void RecordFile(DirectoryEntrySnapshot fileEntry)
        {
            _totalBytes += fileEntry.Length;
            _fileCount++;
            if (_sampleFiles.Count < MaxRestartManagerSampleFiles)
            {
                _sampleFiles.Add(fileEntry.FullPath);
            }
        }

        public LeafSubtreeAudit BuildAuditSnapshot() =>
            new(_totalBytes, _fileCount, _sampleFiles);
    }

    private sealed record SubItemAssemblyInput(
        string ItemId,
        string AppName,
        MatchedLeafCandidate Candidate,
        LeafSubtreeAudit Audit,
        IReadOnlyList<string> BlockingProcesses,
        CleanupPlan Plan,
        ResolvedConfig TrustedConfig);
}
