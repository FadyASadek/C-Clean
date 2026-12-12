using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Safety;

namespace Cclean.Planning;

public sealed class PlanGenerator
{
    public const int SupportedPlanSchemaVersion = 1;
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);

    private readonly IFileSystemBoundary _fileSystem;
    private readonly IProcessInspector _processInspector;
    private readonly WslAdvisor _wslAdvisor;
    private readonly TimeProvider _timeProvider;

    public PlanGenerator(
        IFileSystemBoundary fileSystem,
        IProcessInspector processInspector,
        WslAdvisor wslAdvisor,
        TimeProvider? timeProvider = null)
    {
        _fileSystem = fileSystem;
        _processInspector = processInspector;
        _wslAdvisor = wslAdvisor;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public CleanupPlan Generate(ResolvedConfig config, PlanTier tier)
    {
        DateTime generatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;

        if (tier == PlanTier.Wsl)
        {
            return BuildWslAdvisoryPlan(config, generatedAtUtc);
        }

        SafetyPolicy policy = SafetyPolicy.FromConfig(config);
        PathGuard pathGuard = new(_fileSystem, policy);
        PlanEvaluationState state = new(pathGuard, generatedAtUtc);

        EvaluateAgeDeleteRules(config, tier, state);
        List<ReportOnlyItem> reportOnlyItems = BuildReportOnlyItems(config);
        List<ToolCommandItem> toolCommandItems = tier == PlanTier.Dev
            ? EvaluateToolCommandRules(config)
            : [];

        return new CleanupPlan
        {
            SchemaVersion = SupportedPlanSchemaVersion,
            GeneratedAtUtc = generatedAtUtc,
            MachineName = config.Machine.MachineName,
            ProfileName = config.Machine.ProfileName,
            DevCacheRoot = config.Machine.DevCacheRoot,
            TargetDrive = config.TargetDrive,
            Tier = tier,
            AgeDeleteItems = state.AgeDeleteItems,
            ToolCommandItems = toolCommandItems,
            ReportOnlyItems = reportOnlyItems,
            WslManualSteps = [],
            SkippedCandidates = state.SkippedCandidates
        };
    }

    private CleanupPlan BuildWslAdvisoryPlan(ResolvedConfig config, DateTime generatedAtUtc) =>
        new()
        {
            SchemaVersion = SupportedPlanSchemaVersion,
            GeneratedAtUtc = generatedAtUtc,
            MachineName = config.Machine.MachineName,
            ProfileName = config.Machine.ProfileName,
            DevCacheRoot = config.Machine.DevCacheRoot,
            TargetDrive = config.TargetDrive,
            Tier = PlanTier.Wsl,
            AgeDeleteItems = [],
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = _wslAdvisor.BuildManualSteps(config),
            SkippedCandidates = []
        };

    private void EvaluateAgeDeleteRules(ResolvedConfig config, PlanTier tier, PlanEvaluationState state)
    {
        foreach (ResolvedAgeDeleteRule deleteRule in config.AgeDeleteRules)
        {
            if (!IsRuleIncludedInTier(deleteRule.Tier, tier))
            {
                continue;
            }

            EvaluateSingleAgeDeleteRule(deleteRule, state);
        }
    }

    private void EvaluateSingleAgeDeleteRule(ResolvedAgeDeleteRule deleteRule, PlanEvaluationState state)
    {
        if (!ValidateRuleRootDirectory(deleteRule, state))
        {
            return;
        }

        IReadOnlyList<DirectoryEntrySnapshot> directEntries;
        try
        {
            directEntries = _fileSystem.EnumerateAllEntriesForAudit(deleteRule.ResolvedRoot).ToList();
        }
        catch (UnauthorizedAccessException exception)
        {
            state.SkippedCandidates.Add(new SkippedCandidateItem
            {
                RuleId = deleteRule.Id,
                Path = deleteRule.ResolvedRoot,
                ReasonCode = nameof(PathGuardStatus.SkippedLocked),
                Details = $"Unable to enumerate rule root: {exception.Message}"
            });
            return;
        }
        catch (IOException exception)
        {
            state.SkippedCandidates.Add(new SkippedCandidateItem
            {
                RuleId = deleteRule.Id,
                Path = deleteRule.ResolvedRoot,
                ReasonCode = nameof(PathGuardStatus.SkippedLocked),
                Details = $"I/O error enumerating rule root: {exception.Message}"
            });
            return;
        }

        foreach (DirectoryEntrySnapshot entry in directEntries)
        {
            EvaluateRuleCandidateEntry(deleteRule, entry, state);
        }
    }

    private bool ValidateRuleRootDirectory(ResolvedAgeDeleteRule deleteRule, PlanEvaluationState state)
    {
        if (!PathNormalization.HasValidDriveRootPrefix(deleteRule.ResolvedRoot))
        {
            return false;
        }

        if (!_fileSystem.TryGetRawAttributes(deleteRule.ResolvedRoot, out int rootAttributes))
        {
            return false;
        }

        if (!FileAttributeFlags.IsDirectory(rootAttributes))
        {
            return false;
        }

        if (FileAttributeFlags.IsCloudPlaceholder(rootAttributes))
        {
            state.SkippedCandidates.Add(new SkippedCandidateItem
            {
                RuleId = deleteRule.Id,
                Path = deleteRule.ResolvedRoot,
                ReasonCode = nameof(PathGuardStatus.RejectedCloudPlaceholder),
                Details = "Rule root has cloud placeholder attributes."
            });
            return false;
        }

        if (FileAttributeFlags.IsReparsePoint(rootAttributes) || HasReparseAncestor(deleteRule.ResolvedRoot))
        {
            state.SkippedCandidates.Add(new SkippedCandidateItem
            {
                RuleId = deleteRule.Id,
                Path = deleteRule.ResolvedRoot,
                ReasonCode = nameof(PathGuardStatus.RejectedReparsePoint),
                Details = "Rule root or an ancestor is a reparse point."
            });
            return false;
        }

        return true;
    }

    private bool HasReparseAncestor(string path)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(path))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && FileAttributeFlags.IsReparsePoint(ancestorAttributes))
            {
                return true;
            }
        }

        return false;
    }

    private void EvaluateRuleCandidateEntry(
        ResolvedAgeDeleteRule deleteRule,
        DirectoryEntrySnapshot entry,
        PlanEvaluationState state)
    {
        if (!MatchesEntryKindAndNamePredicates(deleteRule, entry) || state.ClaimedPaths.Contains(entry.FullPath))
        {
            return;
        }

        // Skip young normal files using metadata alone so we never call CreateFileW on live active temp files.
        bool hasSuspiciousAttributes = FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes);
        if (deleteRule.TargetKind == TargetEntryKind.File
            && !hasSuspiciousAttributes
            && !MeetsAgeThreshold(entry.LastWriteTimeUtc, state.GeneratedAtUtc, deleteRule.MinAgeHours))
        {
            return;
        }

        PathValidationOutcome validation = state.PathGuard.ValidatePath(entry.FullPath);
        if (!validation.IsAllowed)
        {
            RecordSkippedCandidateIfRelevant(deleteRule.Id, entry.FullPath, validation, state);
            return;
        }

        if (state.ClaimedPaths.Contains(validation.CanonicalPath))
        {
            return;
        }

        if (deleteRule.TargetKind == TargetEntryKind.File)
        {
            TryPlanFileCandidate(deleteRule, entry, validation.CanonicalPath, state);
            return;
        }

        TryPlanDirectoryCandidate(deleteRule, entry, validation.CanonicalPath, state);
    }

    private static void RecordSkippedCandidateIfRelevant(
        string ruleId,
        string candidatePath,
        PathValidationOutcome validation,
        PlanEvaluationState state)
    {
        if (validation.Status == PathGuardStatus.SkippedNotFound)
        {
            return;
        }

        state.SkippedCandidates.Add(new SkippedCandidateItem
        {
            RuleId = ruleId,
            Path = candidatePath,
            ReasonCode = validation.Status.ToString(),
            Details = validation.Reason
        });
    }

    private void TryPlanFileCandidate(
        ResolvedAgeDeleteRule deleteRule,
        DirectoryEntrySnapshot entry,
        string canonicalPath,
        PlanEvaluationState state)
    {
        if (!MeetsAgeThreshold(entry.LastWriteTimeUtc, state.GeneratedAtUtc, deleteRule.MinAgeHours))
        {
            return;
        }

        if (!_fileSystem.TryGetFileMetadata(canonicalPath, out long fileSize, out DateTime fileWriteUtc))
        {
            return;
        }

        if (!MeetsAgeThreshold(fileWriteUtc, state.GeneratedAtUtc, deleteRule.MinAgeHours))
        {
            return;
        }

        state.ClaimedPaths.Add(canonicalPath);
        state.AgeDeleteItems.Add(new AgeDeleteItem
        {
            RuleId = deleteRule.Id,
            Path = canonicalPath,
            EntryKind = TargetEntryKind.File,
            SizeBytes = fileSize,
            FileCount = 1,
            LastWriteTimeUtc = fileWriteUtc,
            MaxDescendantWriteTimeUtc = fileWriteUtc,
            NestedReparsePointsVerified = 0
        });
    }

    private void TryPlanDirectoryCandidate(
        ResolvedAgeDeleteRule deleteRule,
        DirectoryEntrySnapshot entry,
        string canonicalPath,
        PlanEvaluationState state)
    {
        if (!MatchesRequiredChildFile(deleteRule, canonicalPath))
        {
            return;
        }

        if (deleteRule.EmptyOnly && !IsConfirmedEmptyDirectory(canonicalPath))
        {
            return;
        }

        DirectoryTreeInspection inspection = state.PathGuard.InspectDirectoryTree(canonicalPath);
        if (!inspection.IsSafe)
        {
            state.SkippedCandidates.Add(new SkippedCandidateItem
            {
                RuleId = deleteRule.Id,
                Path = canonicalPath,
                ReasonCode = inspection.UnsafeStatus.ToString(),
                Details = inspection.UnsafeReason ?? "Directory tree failed safety inspection."
            });
            return;
        }

        if (deleteRule.EmptyOnly && (inspection.FileCount > 0 || inspection.DirectoryCount > 0))
        {
            return;
        }

        DateTime directoryWriteUtc = _fileSystem.TryGetDirectoryWriteTimeUtc(canonicalPath, out DateTime liveDirWriteUtc)
            ? liveDirWriteUtc
            : entry.LastWriteTimeUtc;

        DateTime newestActivityUtc = inspection.MaxDescendantWriteTimeUtc > directoryWriteUtc
            ? inspection.MaxDescendantWriteTimeUtc
            : directoryWriteUtc;

        if (!MeetsAgeThreshold(newestActivityUtc, state.GeneratedAtUtc, deleteRule.MinAgeHours))
        {
            return;
        }

        state.ClaimedPaths.Add(canonicalPath);
        state.AgeDeleteItems.Add(new AgeDeleteItem
        {
            RuleId = deleteRule.Id,
            Path = canonicalPath,
            EntryKind = TargetEntryKind.Directory,
            SizeBytes = inspection.TotalBytes,
            FileCount = inspection.FileCount,
            LastWriteTimeUtc = directoryWriteUtc,
            MaxDescendantWriteTimeUtc = newestActivityUtc,
            NestedReparsePointsVerified = 0
        });
    }

    private bool IsConfirmedEmptyDirectory(string canonicalDirectoryPath)
    {
        try
        {
            using IEnumerator<DirectoryEntrySnapshot> enumerator = _fileSystem
                .EnumerateAllEntriesForAudit(canonicalDirectoryPath)
                .GetEnumerator();
            return !enumerator.MoveNext();
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private bool MatchesRequiredChildFile(ResolvedAgeDeleteRule deleteRule, string canonicalDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(deleteRule.RequiredChildFile))
        {
            return true;
        }

        string requiredFilePath = Path.Combine(canonicalDirectoryPath, deleteRule.RequiredChildFile);
        return _fileSystem.TryGetRawAttributes(requiredFilePath, out int childAttributes)
            && !FileAttributeFlags.IsDirectory(childAttributes)
            && !FileAttributeFlags.IsReparsePoint(childAttributes)
            && !FileAttributeFlags.IsCloudPlaceholder(childAttributes);
    }

    private static bool MatchesEntryKindAndNamePredicates(
        ResolvedAgeDeleteRule deleteRule,
        DirectoryEntrySnapshot entry)
    {
        bool expectsDirectory = deleteRule.TargetKind == TargetEntryKind.Directory;
        if (entry.IsDirectory != expectsDirectory)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(deleteRule.NameRegex)
            && !Regex.IsMatch(entry.Name, deleteRule.NameRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexMatchTimeout))
        {
            return false;
        }

        if (deleteRule.GlobPatterns.Count > 0)
        {
            bool matchedAnyGlob = false;
            foreach (string globPattern in deleteRule.GlobPatterns)
            {
                if (FileSystemName.MatchesSimpleExpression(globPattern, entry.Name, ignoreCase: true))
                {
                    matchedAnyGlob = true;
                    break;
                }
            }

            if (!matchedAnyGlob)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MeetsAgeThreshold(DateTime entryWriteUtc, DateTime nowUtc, double minAgeHours) =>
        (nowUtc - entryWriteUtc) >= TimeSpan.FromHours(minAgeHours);

    private static bool IsRuleIncludedInTier(RuleTier ruleTier, PlanTier requestedTier) =>
        requestedTier == PlanTier.Dev || ruleTier == RuleTier.Safe;

    private List<ReportOnlyItem> BuildReportOnlyItems(ResolvedConfig config)
    {
        List<ReportOnlyItem> reportItems = [];
        HashSet<string> recordedPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (ResolvedReportOnlyRule reportRule in config.ReportOnlyRules)
        {
            bool exists = PathNormalization.HasValidDriveRootPrefix(reportRule.ResolvedPath)
                && _fileSystem.TryGetRawAttributes(reportRule.ResolvedPath, out _);

            recordedPaths.Add(reportRule.ResolvedPath);
            reportItems.Add(new ReportOnlyItem
            {
                RuleId = reportRule.Id,
                Path = reportRule.ResolvedPath,
                Reason = reportRule.Reason,
                Exists = exists
            });
        }

        AppendUnknownTargetDriveRootDirectories(config.TargetDrive, recordedPaths, reportItems);
        return reportItems;
    }

    private void AppendUnknownTargetDriveRootDirectories(
        string targetDrive,
        HashSet<string> recordedPaths,
        List<ReportOnlyItem> reportItems)
    {
        if (!_fileSystem.TryGetRawAttributes(targetDrive, out _))
        {
            return;
        }

        try
        {
            foreach (DirectoryEntrySnapshot entry in _fileSystem.EnumerateEntriesSkippingReparse(targetDrive))
            {
                if (!entry.IsDirectory
                    || HardProtectedPaths.StandardWindowsRootDirectoryNames.Contains(entry.Name)
                    || !recordedPaths.Add(entry.FullPath))
                {
                    continue;
                }

                reportItems.Add(new ReportOnlyItem
                {
                    RuleId = "unknown-root-dir",
                    Path = entry.FullPath,
                    Reason = "Non-standard root directory on target drive; review manually.",
                    Exists = true
                });
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Target drive root cannot be enumerated; skip unknown-root advisory scan.
        }
        catch (IOException)
        {
            // Transient error enumerating target drive root; skip unknown-root advisory scan.
        }
    }

    private List<ToolCommandItem> EvaluateToolCommandRules(ResolvedConfig config)
    {
        IReadOnlyCollection<string> runningProcesses = _processInspector.GetRunningProcessNames();
        HashSet<string> runningSet = new(runningProcesses, StringComparer.OrdinalIgnoreCase);

        List<ToolCommandItem> commandItems = [];
        foreach (ResolvedToolCommandRule commandRule in config.ToolCommandRules)
        {
            List<string> blockingProcesses = commandRule.BlockedByProcesses
                .Where(runningSet.Contains)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            commandItems.Add(new ToolCommandItem
            {
                RuleId = commandRule.Id,
                Executable = commandRule.Executable,
                Arguments = commandRule.Arguments,
                Status = blockingProcesses.Count > 0 ? ToolCommandStatus.Blocked : ToolCommandStatus.Ready,
                BlockingProcesses = blockingProcesses,
                CoveredPaths = commandRule.ResolvedCoveredPaths
            });
        }

        return commandItems;
    }

    private sealed class PlanEvaluationState(PathGuard pathGuard, DateTime generatedAtUtc)
    {
        public PathGuard PathGuard { get; } = pathGuard;
        public DateTime GeneratedAtUtc { get; } = generatedAtUtc;
        public HashSet<string> ClaimedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<AgeDeleteItem> AgeDeleteItems { get; } = [];
        public List<SkippedCandidateItem> SkippedCandidates { get; } = [];
    }
}
