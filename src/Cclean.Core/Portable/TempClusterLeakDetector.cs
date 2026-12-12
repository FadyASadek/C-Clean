using System.Text.RegularExpressions;
using Cclean.Config;
using Cclean.Planning;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed class TempClusterDetectionResult
{
    public required IReadOnlyList<AgeDeleteItem> SafeClusterItems { get; init; }
    public required IReadOnlyList<string> AllowedDeleteRoots { get; init; }
    public required int ProtectedActiveInstallerCount { get; init; }
    public required int EmptyOrphanFloodCount { get; init; }
    public required int RepeatedClusterFolderCount { get; init; }
    public required long TotalReclaimableBytes { get; init; }
}

public sealed partial class TempClusterLeakDetector
{
    public const double DefaultClusterMinAgeHours = 2.0;
    public const int MinRepeatedSiblingClusterCount = 5;
    public const int MinEmptyOrphanFloodCount = 10;

    private const double EmptyDirOverlapThresholdHours = 24.0;
    private const double VsInstallerOverlapThresholdHours = 6.0;
    private const int MaxRestartManagerSampleFiles = 32;
    private const int MinSiblingPrefixLength = 3;
    private const int RegexTimeoutMs = 250;
    private const string VsInstallerRequiredChildFile = "vs_installer.exe";
    private const string KnownPatternRuleId = "temp-cluster-known-pattern";
    private const string SiblingClusterRuleId = "temp-cluster-sibling-group";
    private const string EmptyFloodRuleId = "temp-cluster-empty-flood";

    private static readonly TimeSpan RestartManagerTimeout = TimeSpan.FromMilliseconds(1500);

    private static readonly HashSet<string> PriorityLockSampleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".dll",
        ".msi",
        ".cab",
        ".log"
    };

    private readonly HeuristicDiscoveryBoundaries _boundaries;
    private readonly TimeProvider _timeProvider;
    private readonly double _minAgeHours;

    public TempClusterLeakDetector(
        HeuristicDiscoveryBoundaries boundaries,
        TimeProvider? timeProvider = null,
        double minAgeHours = DefaultClusterMinAgeHours)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        boundaries.Validate();
        if (double.IsNaN(minAgeHours) || double.IsInfinity(minAgeHours) || minAgeHours < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minAgeHours));
        }

        _boundaries = boundaries;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _minAgeHours = minAgeHours;
    }

    public TempClusterDetectionResult Detect(string targetDrive, CancellationToken cancellationToken = default)
    {
        string normalizedDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        IReadOnlyList<string> tempRoots = ResolveValidatedTempRoots(normalizedDrive);
        if (tempRoots.Count == 0)
        {
            return CreateEmptyDetectionResult();
        }

        DetectionState state = CreateDetectionState(normalizedDrive, tempRoots, cancellationToken);
        foreach (string tempRoot in tempRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InspectTempRoot(tempRoot, state);
        }

        return BuildDetectionResult(tempRoots, state);
    }

    private IReadOnlyList<string> ResolveValidatedTempRoots(string normalizedDrive)
    {
        string? userProfile = _boundaries.ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = _boundaries.ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? HeuristicDiscoveryBoundaries.CombineIfBasePresent(userProfile, "AppData", "Local");
        string? tempEnvPath = _boundaries.ReadTrimmedEnvironmentVariable("TEMP")
            ?? _boundaries.ReadTrimmedEnvironmentVariable("TMP");
        string?[] candidates = [tempEnvPath, HeuristicDiscoveryBoundaries.CombineIfBasePresent(localAppData, "Temp")];

        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<string> validatedRoots = [];
        foreach (string? candidate in candidates)
        {
            string? safeRoot = _boundaries.TryNormalizeExistingSafeDirectory(candidate, normalizedDrive);
            if (safeRoot is not null && seenRoots.Add(safeRoot))
            {
                validatedRoots.Add(safeRoot);
            }
        }

        return validatedRoots;
    }

    private DetectionState CreateDetectionState(
        string normalizedDrive,
        IReadOnlyList<string> tempRoots,
        CancellationToken cancellationToken)
    {
        SafetyPolicy policy = new(normalizedDrive, tempRoots);
        PathGuard pathGuard = new(_boundaries.FileSystem, policy);
        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        IReadOnlyList<string> runningExecutables = _boundaries.CaptureNormalizedRunningExecutables();

        return new DetectionState(pathGuard, nowUtc, runningExecutables, cancellationToken);
    }

    private void InspectTempRoot(string tempRoot, DetectionState state)
    {
        TempRootCandidates candidates = CollectAgedCandidates(tempRoot, state);
        EvaluateNonEmptyClusters(candidates.NonEmptyFolders, state);
        EvaluateEmptyOrphanFlood(candidates.EmptyFolders, state);
    }

    private TempRootCandidates CollectAgedCandidates(string tempRoot, DetectionState state)
    {
        List<InspectedTempFolder> nonEmptyFolders = [];
        List<InspectedTempFolder> emptyFolders = [];

        foreach (DirectoryEntrySnapshot entry in _boundaries.EnumerateSafeSubdirectories(tempRoot))
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            InspectedTempFolder? inspected = InspectDirectChildFolder(entry, state);
            if (inspected is not null)
            {
                ClassifyAgedCandidate(inspected, state.NowUtc, nonEmptyFolders, emptyFolders);
            }
        }

        return new TempRootCandidates(nonEmptyFolders, emptyFolders);
    }

    private InspectedTempFolder? InspectDirectChildFolder(DirectoryEntrySnapshot entry, DetectionState state)
    {
        DateTime directoryWriteUtc = _boundaries.FileSystem.TryGetDirectoryWriteTimeUtc(entry.FullPath, out DateTime liveWriteUtc)
            ? liveWriteUtc
            : entry.LastWriteTimeUtc;
        if (!MeetsMinimumAge(directoryWriteUtc, state.NowUtc, _minAgeHours))
        {
            return null;
        }

        DirectoryTreeInspection inspection = state.PathGuard.InspectDirectoryTree(entry.FullPath);
        if (!inspection.IsSafe)
        {
            return null;
        }

        DateTime newestActivityUtc = inspection.MaxDescendantWriteTimeUtc > directoryWriteUtc
            ? inspection.MaxDescendantWriteTimeUtc
            : directoryWriteUtc;
        return MeetsMinimumAge(newestActivityUtc, state.NowUtc, _minAgeHours)
            ? new InspectedTempFolder(entry.FullPath, entry.Name, directoryWriteUtc, newestActivityUtc, inspection)
            : null;
    }

    private void ClassifyAgedCandidate(
        InspectedTempFolder folder,
        DateTime nowUtc,
        List<InspectedTempFolder> nonEmptyFolders,
        List<InspectedTempFolder> emptyFolders)
    {
        bool isEmptyDirectory = folder.Inspection.FileCount == 0 && folder.Inspection.DirectoryCount == 0;
        if (isEmptyDirectory)
        {
            // Keep strictly below 24h so empty directories already handled by built-in temp-files are never double-counted.
            if (!MeetsMinimumAge(folder.NewestActivityUtc, nowUtc, EmptyDirOverlapThresholdHours))
            {
                emptyFolders.Add(folder);
            }

            return;
        }

        if (!IsCoveredByBuiltInVsInstallerRule(folder, nowUtc))
        {
            nonEmptyFolders.Add(folder);
        }
    }

    private bool IsCoveredByBuiltInVsInstallerRule(InspectedTempFolder folder, DateTime nowUtc)
    {
        if (!EightDotThreeRegex().IsMatch(folder.Name)
            || !MeetsMinimumAge(folder.NewestActivityUtc, nowUtc, VsInstallerOverlapThresholdHours))
        {
            return false;
        }

        string requiredChildPath = Path.Combine(folder.FullPath, VsInstallerRequiredChildFile);
        return _boundaries.FileSystem.TryGetRawAttributes(requiredChildPath, out int childAttributes)
            && !FileAttributeFlags.IsDirectory(childAttributes)
            && !FileAttributeFlags.IsReparsePoint(childAttributes)
            && !FileAttributeFlags.IsCloudPlaceholder(childAttributes);
    }

    private void EvaluateNonEmptyClusters(IReadOnlyList<InspectedTempFolder> nonEmptyFolders, DetectionState state)
    {
        Dictionary<string, int> siblingPrefixCounts = CountSiblingPrefixes(nonEmptyFolders);

        foreach (InspectedTempFolder folder in nonEmptyFolders)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            string? matchedRuleId = ResolveNonEmptyClusterRuleId(folder.Name, siblingPrefixCounts);
            if (matchedRuleId is not null)
            {
                TryEmitProtectedClusterFolder(folder, matchedRuleId, state);
            }
        }
    }

    private static Dictionary<string, int> CountSiblingPrefixes(IReadOnlyList<InspectedTempFolder> folders)
    {
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (InspectedTempFolder folder in folders)
        {
            string? prefix = ExtractSiblingClusterPrefix(folder.Name);
            if (prefix is not null)
            {
                counts[prefix] = counts.GetValueOrDefault(prefix) + 1;
            }
        }

        return counts;
    }

    private static string? ResolveNonEmptyClusterRuleId(
        string directoryName,
        IReadOnlyDictionary<string, int> siblingPrefixCounts)
    {
        if (MatchesKnownTransientPattern(directoryName))
        {
            return KnownPatternRuleId;
        }

        string? siblingPrefix = ExtractSiblingClusterPrefix(directoryName);
        if (siblingPrefix is not null
            && siblingPrefixCounts.TryGetValue(siblingPrefix, out int count)
            && count >= MinRepeatedSiblingClusterCount)
        {
            return SiblingClusterRuleId;
        }

        return null;
    }

    private void TryEmitProtectedClusterFolder(
        InspectedTempFolder folder,
        string ruleId,
        DetectionState state)
    {
        ActiveInstallerCheckOutcome guardOutcome = CheckActiveInstallerGuard(folder.FullPath, state);
        if (guardOutcome == ActiveInstallerCheckOutcome.ActiveInstallerProtected)
        {
            state.ProtectedActiveInstallerCount++;
            return;
        }

        if (guardOutcome != ActiveInstallerCheckOutcome.SafeToValidate)
        {
            return;
        }

        PathValidationOutcome validation = state.PathGuard.ValidatePath(folder.FullPath);
        if (!validation.IsAllowed)
        {
            return;
        }

        state.SafeClusterItems.Add(CreateDirectoryDeleteItem(folder, validation.CanonicalPath, ruleId));
        state.RepeatedClusterFolderCount++;
    }

    private ActiveInstallerCheckOutcome CheckActiveInstallerGuard(string candidateDirectory, DetectionState state)
    {
        if (HasRunningExecutableInside(candidateDirectory, state.RunningExecutables))
        {
            return ActiveInstallerCheckOutcome.ActiveInstallerProtected;
        }

        IReadOnlyList<string>? sampleFiles = CollectPrioritizedSampleFiles(candidateDirectory, state.CancellationToken);
        if (sampleFiles is null)
        {
            return ActiveInstallerCheckOutcome.UnsafeOrInaccessible;
        }

        if (sampleFiles.Count > 0 && IsAnySampleFileLocked(sampleFiles))
        {
            return ActiveInstallerCheckOutcome.ActiveInstallerProtected;
        }

        return ActiveInstallerCheckOutcome.SafeToValidate;
    }

    private bool IsAnySampleFileLocked(IReadOnlyList<string> sampleFiles) =>
        _boundaries.FileLockInspector.InspectFiles(sampleFiles, RestartManagerTimeout).IsLockedByActiveProcess;

    private IReadOnlyList<string>? CollectPrioritizedSampleFiles(
        string rootDirectory,
        CancellationToken cancellationToken)
    {
        SampleFileCollector collector = new();
        Queue<string> pendingDirs = new();
        pendingDirs.Enqueue(rootDirectory);

        while (pendingDirs.Count > 0 && !collector.HasFullPriorityBatch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DirectoryEntrySnapshot>? entries = _boundaries.ReadAuditEntriesOrNull(pendingDirs.Dequeue());
            if (entries is null || !collector.RecordDirectoryEntries(entries, pendingDirs))
            {
                return null;
            }
        }

        return collector.BuildMergedSamples();
    }

    private static void EvaluateEmptyOrphanFlood(
        IReadOnlyList<InspectedTempFolder> emptyFolders,
        DetectionState state)
    {
        if (emptyFolders.Count < MinEmptyOrphanFloodCount)
        {
            return;
        }

        foreach (InspectedTempFolder emptyFolder in emptyFolders)
        {
            state.CancellationToken.ThrowIfCancellationRequested();
            PathValidationOutcome validation = state.PathGuard.ValidatePath(emptyFolder.FullPath);
            if (!validation.IsAllowed)
            {
                continue;
            }

            state.SafeClusterItems.Add(CreateDirectoryDeleteItem(emptyFolder, validation.CanonicalPath, EmptyFloodRuleId));
            state.EmptyOrphanFloodCount++;
        }
    }

    private static AgeDeleteItem CreateDirectoryDeleteItem(
        InspectedTempFolder folder,
        string canonicalPath,
        string ruleId) =>
        new()
        {
            RuleId = ruleId,
            Path = canonicalPath,
            EntryKind = TargetEntryKind.Directory,
            SizeBytes = folder.Inspection.TotalBytes,
            FileCount = folder.Inspection.FileCount,
            LastWriteTimeUtc = folder.DirectoryWriteUtc,
            MaxDescendantWriteTimeUtc = folder.NewestActivityUtc,
            NestedReparsePointsVerified = 0
        };

    private static TempClusterDetectionResult BuildDetectionResult(
        IReadOnlyList<string> tempRoots,
        DetectionState state)
    {
        List<AgeDeleteItem> sortedItems = state.SafeClusterItems
            .OrderByDescending(item => item.SizeBytes)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new TempClusterDetectionResult
        {
            SafeClusterItems = sortedItems,
            AllowedDeleteRoots = tempRoots,
            ProtectedActiveInstallerCount = state.ProtectedActiveInstallerCount,
            EmptyOrphanFloodCount = state.EmptyOrphanFloodCount,
            RepeatedClusterFolderCount = state.RepeatedClusterFolderCount,
            TotalReclaimableBytes = sortedItems.Sum(item => item.SizeBytes)
        };
    }

    private static TempClusterDetectionResult CreateEmptyDetectionResult() =>
        new()
        {
            SafeClusterItems = [],
            AllowedDeleteRoots = [],
            ProtectedActiveInstallerCount = 0,
            EmptyOrphanFloodCount = 0,
            RepeatedClusterFolderCount = 0,
            TotalReclaimableBytes = 0
        };

    private static bool MatchesKnownTransientPattern(string directoryName) =>
        EightDotThreeRegex().IsMatch(directoryName)
        || EightCharAlphaNumRegex().IsMatch(directoryName)
        || NsisUnpackerRegex().IsMatch(directoryName)
        || ChromiumScopedDirRegex().IsMatch(directoryName)
        || TmpHexDirRegex().IsMatch(directoryName)
        || BracedGuidRegex().IsMatch(directoryName);

    private static string? ExtractSiblingClusterPrefix(string directoryName)
    {
        Match separatedHexMatch = SiblingSeparatedHexPrefixRegex().Match(directoryName);
        if (separatedHexMatch.Success)
        {
            return NormalizeSiblingPrefix(separatedHexMatch.Groups[1].Value);
        }

        Match extensionMatch = SiblingExtensionPrefixRegex().Match(directoryName);
        if (extensionMatch.Success)
        {
            string stem = extensionMatch.Groups[1].Value;
            Match innerHexMatch = SiblingSeparatedHexPrefixRegex().Match(stem);
            return NormalizeSiblingPrefix(innerHexMatch.Success ? innerHexMatch.Groups[1].Value : stem);
        }

        return ExtractAttachedSuffixPrefix(directoryName);
    }

    private static string? ExtractAttachedSuffixPrefix(string directoryName)
    {
        Match attachedDigitsMatch = SiblingAttachedDigitsPrefixRegex().Match(directoryName);
        if (attachedDigitsMatch.Success && attachedDigitsMatch.Groups[1].Value.Length >= MinSiblingPrefixLength)
        {
            return NormalizeSiblingPrefix(attachedDigitsMatch.Groups[1].Value);
        }

        Match attachedHexMatch = SiblingAttachedHexPrefixRegex().Match(directoryName);
        if (attachedHexMatch.Success
            && attachedHexMatch.Groups[1].Value.Length >= MinSiblingPrefixLength
            && ContainsAsciiDigit(attachedHexMatch.Groups[2].Value))
        {
            return NormalizeSiblingPrefix(attachedHexMatch.Groups[1].Value);
        }

        return null;
    }

    private static string? NormalizeSiblingPrefix(string rawPrefix)
    {
        string trimmed = rawPrefix.TrimEnd('_', '-', '.').ToLowerInvariant();
        return trimmed.Length >= MinSiblingPrefixLength ? trimmed : null;
    }

    private static bool ContainsAsciiDigit(string text)
    {
        foreach (char character in text)
        {
            if (char.IsAsciiDigit(character))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRunningExecutableInside(string candidateDirectory, IReadOnlyList<string> runningExecutables)
    {
        foreach (string executablePath in runningExecutables)
        {
            if (PathNormalization.IsEqualOrDescendantOf(executablePath, candidateDirectory))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MeetsMinimumAge(DateTime timestampUtc, DateTime nowUtc, double minAgeHours) =>
        (nowUtc - timestampUtc) >= TimeSpan.FromHours(minAgeHours);

    [GeneratedRegex(@"^[a-z0-9]{8}\.[a-z0-9]{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex EightDotThreeRegex();

    [GeneratedRegex(@"^[a-z0-9]{8}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex EightCharAlphaNumRegex();

    [GeneratedRegex(@"^ns[a-z][0-9a-f]{4}\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex NsisUnpackerRegex();

    [GeneratedRegex(@"^scoped_dir\d+_\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex ChromiumScopedDirRegex();

    [GeneratedRegex(@"^tmp[0-9a-f]{4,}\.tmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex TmpHexDirRegex();

    [GeneratedRegex(@"^\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex BracedGuidRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9_-]{2,})[\._-][0-9a-fA-F]{3,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex SiblingSeparatedHexPrefixRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9_-]{2,})\.[a-z0-9]{3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex SiblingExtensionPrefixRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9_-]*[A-Za-z_-])[0-9]{3,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex SiblingAttachedDigitsPrefixRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9_-]*[G-Zg-z])([0-9a-fA-F]{3,})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex SiblingAttachedHexPrefixRegex();

    private enum ActiveInstallerCheckOutcome
    {
        SafeToValidate,
        ActiveInstallerProtected,
        UnsafeOrInaccessible
    }

    private sealed class SampleFileCollector
    {
        private readonly List<string> _priorityFiles = new(MaxRestartManagerSampleFiles);
        private readonly List<string> _otherFiles = new(MaxRestartManagerSampleFiles);

        public bool HasFullPriorityBatch => _priorityFiles.Count >= MaxRestartManagerSampleFiles;

        public bool RecordDirectoryEntries(
            IReadOnlyList<DirectoryEntrySnapshot> entries,
            Queue<string> pendingDirs)
        {
            foreach (DirectoryEntrySnapshot entry in entries)
            {
                if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
                {
                    return false;
                }

                RecordSafeEntry(entry, pendingDirs);
            }

            return true;
        }

        public IReadOnlyList<string> BuildMergedSamples()
        {
            int remainingSlots = MaxRestartManagerSampleFiles - _priorityFiles.Count;
            int takeCount = Math.Min(Math.Max(0, remainingSlots), _otherFiles.Count);
            for (int index = 0; index < takeCount; index++)
            {
                _priorityFiles.Add(_otherFiles[index]);
            }

            return _priorityFiles;
        }

        private void RecordSafeEntry(DirectoryEntrySnapshot entry, Queue<string> pendingDirs)
        {
            if (entry.IsDirectory)
            {
                pendingDirs.Enqueue(entry.FullPath);
                return;
            }

            bool isPriority = PriorityLockSampleExtensions.Contains(Path.GetExtension(entry.Name));
            List<string> bucket = isPriority ? _priorityFiles : _otherFiles;
            if (bucket.Count < MaxRestartManagerSampleFiles)
            {
                bucket.Add(entry.FullPath);
            }
        }
    }

    private sealed record InspectedTempFolder(
        string FullPath,
        string Name,
        DateTime DirectoryWriteUtc,
        DateTime NewestActivityUtc,
        DirectoryTreeInspection Inspection);

    private sealed record TempRootCandidates(
        IReadOnlyList<InspectedTempFolder> NonEmptyFolders,
        IReadOnlyList<InspectedTempFolder> EmptyFolders);

    private sealed class DetectionState(
        PathGuard pathGuard,
        DateTime nowUtc,
        IReadOnlyList<string> runningExecutables,
        CancellationToken cancellationToken)
    {
        public PathGuard PathGuard { get; } = pathGuard;
        public DateTime NowUtc { get; } = nowUtc;
        public IReadOnlyList<string> RunningExecutables { get; } = runningExecutables;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public List<AgeDeleteItem> SafeClusterItems { get; } = [];
        public int ProtectedActiveInstallerCount { get; set; }
        public int EmptyOrphanFloodCount { get; set; }
        public int RepeatedClusterFolderCount { get; set; }
    }
}
