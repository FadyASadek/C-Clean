using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Planning;
using Cclean.Safety;

namespace Cclean.Execution;

public sealed class PlanExecutor
{
    public const int SupportedAuditSchemaVersion = 1;
    private static readonly long TimestampToleranceTicks = TimeSpan.TicksPerMillisecond;

    private readonly IFileSystemBoundary _fileSystem;
    private readonly IProcessInspector _processInspector;
    private readonly IToolCommandRunner _toolCommandRunner;
    private readonly TimeProvider _timeProvider;

    public PlanExecutor(
        IFileSystemBoundary fileSystem,
        IProcessInspector processInspector,
        IToolCommandRunner toolCommandRunner,
        TimeProvider? timeProvider = null)
    {
        _fileSystem = fileSystem;
        _processInspector = processInspector;
        _toolCommandRunner = toolCommandRunner;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ApplyAuditReport Execute(CleanupPlan plan, ResolvedConfig trustedConfig, string planPath)
    {
        ValidatePlanStructure(plan);

        // Policy is built exclusively from trusted local config, never from untrusted plan.json.
        SafetyPolicy trustedPolicy = SafetyPolicy.FromConfig(trustedConfig);
        PathGuard pathGuard = new(_fileSystem, trustedPolicy);

        List<AgeDeleteAuditOutcome> deleteOutcomes = ExecuteAgeDeleteItems(plan, pathGuard);
        List<ToolCommandAuditOutcome> commandOutcomes = ExecuteToolCommandItems(plan, trustedConfig);
        ExecutionTargetContext executionTarget = new(plan, trustedConfig, planPath);

        return BuildAuditReport(executionTarget, deleteOutcomes, commandOutcomes);
    }

    private static void ValidatePlanStructure(CleanupPlan plan)
    {
        if (plan.SchemaVersion != PlanGenerator.SupportedPlanSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported plan schemaVersion {plan.SchemaVersion}; expected {PlanGenerator.SupportedPlanSchemaVersion}.");
        }

        if (!Enum.IsDefined(plan.Tier))
        {
            throw new InvalidDataException($"Invalid plan tier '{plan.Tier}'.");
        }

        if (plan.AgeDeleteItems is null
            || plan.ToolCommandItems is null
            || plan.ReportOnlyItems is null
            || plan.WslManualSteps is null
            || plan.SkippedCandidates is null)
        {
            throw new InvalidDataException("Plan JSON is missing one or more required action collections.");
        }

        foreach (AgeDeleteItem deleteItem in plan.AgeDeleteItems)
        {
            if (deleteItem is null || !Enum.IsDefined(deleteItem.EntryKind))
            {
                throw new InvalidDataException("Plan JSON contains an invalid ageDeleteItems entry.");
            }
        }

        foreach (ToolCommandItem commandItem in plan.ToolCommandItems)
        {
            if (commandItem is null || !Enum.IsDefined(commandItem.Status))
            {
                throw new InvalidDataException("Plan JSON contains an invalid toolCommandItems entry.");
            }
        }
    }

    private List<AgeDeleteAuditOutcome> ExecuteAgeDeleteItems(
        CleanupPlan plan,
        PathGuard pathGuard)
    {
        List<AgeDeleteAuditOutcome> outcomes = new(plan.AgeDeleteItems.Count);
        foreach (AgeDeleteItem deleteItem in plan.AgeDeleteItems)
        {
            if (plan.Tier == PlanTier.Wsl)
            {
                outcomes.Add(CreateDeleteOutcome(
                    deleteItem,
                    AuditActionStatus.RejectedByGuardrail,
                    DeleteOutcomeMetrics.None,
                    "WSL plans are advisory-only; automated deletions are forbidden."));
                continue;
            }

            outcomes.Add(ExecuteSingleAgeDeleteItem(deleteItem, pathGuard));
        }

        return outcomes;
    }

    private AgeDeleteAuditOutcome ExecuteSingleAgeDeleteItem(AgeDeleteItem deleteItem, PathGuard pathGuard)
    {
        PathValidationOutcome validation = pathGuard.ValidatePath(deleteItem.Path);
        if (!validation.IsAllowed)
        {
            return MapValidationFailureToAuditOutcome(deleteItem, validation);
        }

        bool isDirectoryOnDisk = FileAttributeFlags.IsDirectory(validation.RawAttributes);
        bool expectsDirectory = deleteItem.EntryKind == TargetEntryKind.Directory;
        if (isDirectoryOnDisk != expectsDirectory)
        {
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.SkippedModified,
                DeleteOutcomeMetrics.None,
                "Entry kind on disk changed since plan generation.");
        }

        return expectsDirectory
            ? VerifyAndDeleteDirectory(deleteItem, validation.CanonicalPath, pathGuard)
            : VerifyAndDeleteFile(deleteItem, validation.CanonicalPath, pathGuard);
    }

    private AgeDeleteAuditOutcome VerifyAndDeleteFile(AgeDeleteItem deleteItem, string canonicalPath, PathGuard pathGuard)
    {
        if (!_fileSystem.TryGetFileMetadata(canonicalPath, out long currentSize, out DateTime currentWriteUtc))
        {
            return CreateDeleteOutcome(deleteItem, AuditActionStatus.SkippedNotFound, DeleteOutcomeMetrics.None, "File no longer exists.");
        }

        if (currentSize != deleteItem.SizeBytes || !TimestampsMatch(currentWriteUtc, deleteItem.LastWriteTimeUtc))
        {
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.SkippedModified,
                DeleteOutcomeMetrics.None,
                $"File metadata changed (planned {deleteItem.SizeBytes}B @ {deleteItem.LastWriteTimeUtc:O}, live {currentSize}B @ {currentWriteUtc:O}).");
        }

        // Re-validate ancestors, canonical path, and attributes right before delete to narrow the TOCTOU window.
        MutationSafetyCheck preDeleteCheck = CheckPathSafeBeforeMutation(canonicalPath, pathGuard);
        if (!preDeleteCheck.CanProceed)
        {
            return CreateDeleteOutcome(deleteItem, AuditActionStatus.RejectedByGuardrail, DeleteOutcomeMetrics.None, preDeleteCheck.UnsafeReason);
        }

        if (preDeleteCheck.Vanished)
        {
            return CreateDeleteOutcome(deleteItem, AuditActionStatus.SkippedNotFound, DeleteOutcomeMetrics.None, "Target disappeared before delete.");
        }

        try
        {
            _fileSystem.DeleteFile(canonicalPath);
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.Deleted,
                new DeleteOutcomeMetrics(deleteItem.SizeBytes, LockedEntriesCount: 0),
                "Deleted file.");
        }
        catch (IOException exception)
        {
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.SkippedLocked,
                new DeleteOutcomeMetrics(BytesFreed: 0, LockedEntriesCount: 1),
                $"File locked: {exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.SkippedLocked,
                new DeleteOutcomeMetrics(BytesFreed: 0, LockedEntriesCount: 1),
                $"Access denied: {exception.Message}");
        }
    }

    private AgeDeleteAuditOutcome VerifyAndDeleteDirectory(
        AgeDeleteItem deleteItem,
        string canonicalPath,
        PathGuard pathGuard)
    {
        DirectoryTreeInspection inspection = pathGuard.InspectDirectoryTree(canonicalPath);
        if (!inspection.IsSafe)
        {
            AuditActionStatus status = inspection.UnsafeStatus == PathGuardStatus.SkippedNotFound
                ? AuditActionStatus.SkippedNotFound
                : AuditActionStatus.RejectedByGuardrail;

            return CreateDeleteOutcome(
                deleteItem,
                status,
                DeleteOutcomeMetrics.None,
                inspection.UnsafeReason ?? "Directory failed pre-delete safety inspection.");
        }

        if (!DirectoryMatchesPlanSnapshot(deleteItem, canonicalPath, inspection, out string mismatchReason))
        {
            return CreateDeleteOutcome(deleteItem, AuditActionStatus.SkippedModified, DeleteOutcomeMetrics.None, mismatchReason);
        }

        return DeleteDirectoryBottomUpSafely(deleteItem, canonicalPath, pathGuard);
    }

    private bool DirectoryMatchesPlanSnapshot(
        AgeDeleteItem deleteItem,
        string canonicalPath,
        DirectoryTreeInspection inspection,
        out string mismatchReason)
    {
        if (!_fileSystem.TryGetDirectoryWriteTimeUtc(canonicalPath, out DateTime liveDirWriteUtc))
        {
            mismatchReason = "Directory write timestamp could not be verified.";
            return false;
        }

        DateTime liveMaxWriteUtc = inspection.MaxDescendantWriteTimeUtc > liveDirWriteUtc
            ? inspection.MaxDescendantWriteTimeUtc
            : liveDirWriteUtc;

        if (inspection.TotalBytes != deleteItem.SizeBytes
            || inspection.FileCount != deleteItem.FileCount
            || !TimestampsMatch(liveDirWriteUtc, deleteItem.LastWriteTimeUtc)
            || !TimestampsMatch(liveMaxWriteUtc, deleteItem.MaxDescendantWriteTimeUtc))
        {
            mismatchReason =
                $"Directory state changed since planning (planned {deleteItem.FileCount} files/{deleteItem.SizeBytes}B, live {inspection.FileCount} files/{inspection.TotalBytes}B).";
            return false;
        }

        mismatchReason = string.Empty;
        return true;
    }

    private AgeDeleteAuditOutcome DeleteDirectoryBottomUpSafely(
        AgeDeleteItem deleteItem,
        string rootDirectory,
        PathGuard pathGuard)
    {
        DirectoryDeletionProgress progress = new();
        Stack<DirectoryDeleteFrame> frames = new();
        frames.Push(new DirectoryDeleteFrame(rootDirectory, parent: null));

        while (frames.Count > 0)
        {
            DirectoryDeleteFrame currentFrame = frames.Peek();
            bool safeToContinue = currentFrame.ChildrenEnumerated
                ? TryRemoveCompletedDirectoryFrame(frames.Pop(), pathGuard, progress)
                : ExpandAndDeleteFilesInFrame(currentFrame, frames, pathGuard, progress);

            if (!safeToContinue)
            {
                return BuildDirectoryDeletionAuditOutcome(deleteItem, progress);
            }
        }

        return BuildDirectoryDeletionAuditOutcome(deleteItem, progress);
    }

    private static AgeDeleteAuditOutcome BuildDirectoryDeletionAuditOutcome(
        AgeDeleteItem deleteItem,
        DirectoryDeletionProgress progress)
    {
        DeleteOutcomeMetrics metrics = new(progress.BytesFreed, progress.LockedEntriesCount);

        if (!string.IsNullOrEmpty(progress.RejectionReason))
        {
            return CreateDeleteOutcome(deleteItem, AuditActionStatus.RejectedByGuardrail, metrics, progress.RejectionReason);
        }

        if (progress.LockedEntriesCount > 0)
        {
            return CreateDeleteOutcome(
                deleteItem,
                AuditActionStatus.SkippedLocked,
                metrics,
                $"Partially cleaned directory: deleted {progress.DeletedFilesCount} file(s), skipped {progress.LockedEntriesCount} locked entry(ies).");
        }

        return CreateDeleteOutcome(
            deleteItem,
            AuditActionStatus.Deleted,
            metrics,
            $"Deleted directory ({progress.DeletedFilesCount} file(s)).");
    }

    private bool ExpandAndDeleteFilesInFrame(
        DirectoryDeleteFrame frame,
        Stack<DirectoryDeleteFrame> frames,
        PathGuard pathGuard,
        DirectoryDeletionProgress progress)
    {
        frame.ChildrenEnumerated = true;
        MutationSafetyCheck frameCheck = CheckPathSafeBeforeMutation(frame.Path, pathGuard);
        if (!frameCheck.CanProceed)
        {
            progress.RejectionReason = frameCheck.UnsafeReason;
            return false;
        }

        if (frameCheck.Vanished)
        {
            return true;
        }

        IReadOnlyList<DirectoryEntrySnapshot> entries;
        try
        {
            entries = _fileSystem.EnumerateAllEntriesForAudit(frame.Path).ToList();
        }
        catch (IOException)
        {
            MarkFrameLocked(frame, progress);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            MarkFrameLocked(frame, progress);
            return true;
        }

        foreach (DirectoryEntrySnapshot entry in entries)
        {
            if (FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes)
                || FileAttributeFlags.IsReparsePoint(entry.RawAttributes))
            {
                progress.RejectionReason = $"Late-detected reparse point or cloud placeholder aborted deletion: {entry.FullPath}";
                return false;
            }

            if (entry.IsDirectory)
            {
                frames.Push(new DirectoryDeleteFrame(entry.FullPath, frame));
            }
            else if (!TryDeleteNestedFile(entry, frame, pathGuard, progress))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryDeleteNestedFile(
        DirectoryEntrySnapshot fileEntry,
        DirectoryDeleteFrame parentFrame,
        PathGuard pathGuard,
        DirectoryDeletionProgress progress)
    {
        MutationSafetyCheck fileCheck = CheckPathSafeBeforeMutation(fileEntry.FullPath, pathGuard);
        if (!fileCheck.CanProceed)
        {
            progress.RejectionReason = fileCheck.UnsafeReason;
            return false;
        }

        if (fileCheck.Vanished)
        {
            return true;
        }

        try
        {
            _fileSystem.DeleteFile(fileEntry.FullPath);
            progress.BytesFreed += fileEntry.Length;
            progress.DeletedFilesCount++;
        }
        catch (FileNotFoundException)
        {
            // File vanished between audit and delete; not a locked-file failure.
        }
        catch (IOException)
        {
            MarkFrameLocked(parentFrame, progress);
        }
        catch (UnauthorizedAccessException)
        {
            MarkFrameLocked(parentFrame, progress);
        }

        return true;
    }

    private bool TryRemoveCompletedDirectoryFrame(
        DirectoryDeleteFrame frame,
        PathGuard pathGuard,
        DirectoryDeletionProgress progress)
    {
        if (frame.HadLockedChild)
        {
            if (frame.Parent is not null)
            {
                frame.Parent.HadLockedChild = true;
            }

            return true;
        }

        MutationSafetyCheck dirCheck = CheckPathSafeBeforeMutation(frame.Path, pathGuard);
        if (!dirCheck.CanProceed)
        {
            progress.RejectionReason = dirCheck.UnsafeReason;
            return false;
        }

        if (dirCheck.Vanished)
        {
            return true;
        }

        try
        {
            _fileSystem.DeleteEmptyDirectory(frame.Path);
        }
        catch (DirectoryNotFoundException)
        {
            // Directory vanished between audit and delete; not a locked-file failure.
        }
        catch (IOException)
        {
            MarkFrameLocked(frame, progress);
        }
        catch (UnauthorizedAccessException)
        {
            MarkFrameLocked(frame, progress);
        }

        return true;
    }

    private static MutationSafetyCheck CheckPathSafeBeforeMutation(string path, PathGuard pathGuard)
    {
        // Re-running full ValidatePath catches mid-delete ancestor junction swaps, nested protected paths, and cloud swaps.
        PathValidationOutcome validation = pathGuard.ValidatePath(path);
        if (validation.IsAllowed || validation.Status == PathGuardStatus.SkippedLocked)
        {
            return new MutationSafetyCheck(CanProceed: true, Vanished: false, string.Empty);
        }

        if (validation.Status == PathGuardStatus.SkippedNotFound)
        {
            return new MutationSafetyCheck(CanProceed: true, Vanished: true, string.Empty);
        }

        return new MutationSafetyCheck(CanProceed: false, Vanished: false, $"[{validation.Status}] {validation.Reason}");
    }

    private List<ToolCommandAuditOutcome> ExecuteToolCommandItems(
        CleanupPlan plan,
        ResolvedConfig trustedConfig)
    {
        Dictionary<string, ResolvedToolCommandRule> trustedRuleMap = trustedConfig.ToolCommandRules.ToDictionary(
            rule => rule.Id,
            StringComparer.OrdinalIgnoreCase);

        HashSet<string> executedRuleIds = new(StringComparer.OrdinalIgnoreCase);
        List<ToolCommandAuditOutcome> outcomes = new(plan.ToolCommandItems.Count);
        foreach (ToolCommandItem commandItem in plan.ToolCommandItems)
        {
            if (plan.Tier != PlanTier.Dev)
            {
                outcomes.Add(CreateCommandOutcome(
                    commandItem,
                    AuditActionStatus.RejectedTamperedCommand,
                    exitCode: null,
                    details: $"Tool commands are forbidden in '{plan.Tier}' tier plans."));
                continue;
            }

            if (!executedRuleIds.Add(commandItem.RuleId))
            {
                outcomes.Add(CreateCommandOutcome(
                    commandItem,
                    AuditActionStatus.RejectedTamperedCommand,
                    exitCode: null,
                    details: $"Duplicate tool command ruleId '{commandItem.RuleId}' rejected."));
                continue;
            }

            outcomes.Add(ExecuteSingleToolCommand(commandItem, trustedRuleMap));
        }

        return outcomes;
    }

    private ToolCommandAuditOutcome ExecuteSingleToolCommand(
        ToolCommandItem commandItem,
        Dictionary<string, ResolvedToolCommandRule> trustedRuleMap)
    {
        if (commandItem.Status == ToolCommandStatus.Blocked)
        {
            return CreateCommandOutcome(
                commandItem,
                AuditActionStatus.SkippedBlockedInPlan,
                exitCode: null,
                details: $"Marked Blocked in plan ({string.Join(", ", commandItem.BlockingProcesses)}).");
        }

        if (!TryMatchTrustedCommandRule(commandItem, trustedRuleMap, out ResolvedToolCommandRule? trustedRule))
        {
            return CreateCommandOutcome(
                commandItem,
                AuditActionStatus.RejectedTamperedCommand,
                exitCode: null,
                details: "Tool command does not exactly match trusted configuration allowlist.");
        }

        List<string> activeBlockers = FindActiveBlockingProcesses(trustedRule!);
        if (activeBlockers.Count > 0)
        {
            return CreateCommandOutcome(
                commandItem,
                AuditActionStatus.SkippedBlockedByProcess,
                exitCode: null,
                details: $"Blocked by live running process(es): {string.Join(", ", activeBlockers)}.");
        }

        return RunTrustedToolCommand(commandItem, trustedRule!);
    }

    private static bool TryMatchTrustedCommandRule(
        ToolCommandItem commandItem,
        Dictionary<string, ResolvedToolCommandRule> trustedRuleMap,
        out ResolvedToolCommandRule? trustedRule)
    {
        return trustedRuleMap.TryGetValue(commandItem.RuleId, out trustedRule)
            && string.Equals(trustedRule.Executable, commandItem.Executable, StringComparison.Ordinal)
            && string.Equals(trustedRule.Arguments, commandItem.Arguments, StringComparison.Ordinal);
    }

    private List<string> FindActiveBlockingProcesses(ResolvedToolCommandRule trustedRule)
    {
        HashSet<string> liveProcessSet = new(_processInspector.GetRunningProcessNames(), StringComparer.OrdinalIgnoreCase);
        return trustedRule.BlockedByProcesses
            .Where(liveProcessSet.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private ToolCommandAuditOutcome RunTrustedToolCommand(
        ToolCommandItem commandItem,
        ResolvedToolCommandRule trustedRule)
    {
        ToolCommandExecutionOutcome execution = _toolCommandRunner.RunCommand(trustedRule.Executable, trustedRule.Arguments);
        if (!execution.FailedToStart && execution.ExitCode == 0)
        {
            return CreateCommandOutcome(commandItem, AuditActionStatus.Executed, execution.ExitCode, "Command succeeded.");
        }

        string failureDetails = !string.IsNullOrWhiteSpace(execution.ErrorMessage)
            ? execution.ErrorMessage
            : !string.IsNullOrWhiteSpace(execution.StandardError)
                ? execution.StandardError.Trim()
                : $"Exited with code {execution.ExitCode}.";

        return CreateCommandOutcome(commandItem, AuditActionStatus.CommandFailed, execution.ExitCode, failureDetails);
    }

    private ApplyAuditReport BuildAuditReport(
        ExecutionTargetContext target,
        List<AgeDeleteAuditOutcome> deleteOutcomes,
        List<ToolCommandAuditOutcome> commandOutcomes)
    {
        int rejectedCount = deleteOutcomes.Count(outcome => outcome.Status == AuditActionStatus.RejectedByGuardrail)
            + commandOutcomes.Count(outcome => outcome.Status == AuditActionStatus.RejectedTamperedCommand);

        int skippedCount = deleteOutcomes.Count(outcome => outcome.Status is
                AuditActionStatus.SkippedNotFound or AuditActionStatus.SkippedLocked or AuditActionStatus.SkippedModified)
            + commandOutcomes.Count(outcome => outcome.Status is
                AuditActionStatus.SkippedBlockedInPlan or AuditActionStatus.SkippedBlockedByProcess);

        return new ApplyAuditReport
        {
            SchemaVersion = SupportedAuditSchemaVersion,
            AppliedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            PlanPath = Path.GetFullPath(target.PlanPath),
            MachineName = target.TrustedConfig.Machine.MachineName,
            Tier = target.Plan.Tier,
            HasHardRejections = rejectedCount > 0,
            DeletedCount = deleteOutcomes.Count(outcome => outcome.Status == AuditActionStatus.Deleted),
            BytesFreed = deleteOutcomes.Sum(outcome => outcome.BytesFreed),
            LockedEntriesCount = deleteOutcomes.Sum(outcome => outcome.LockedEntriesCount),
            SkippedCount = skippedCount,
            RejectedCount = rejectedCount,
            CommandsExecutedCount = commandOutcomes.Count(outcome => outcome.Status == AuditActionStatus.Executed),
            CommandsFailedCount = commandOutcomes.Count(outcome => outcome.Status == AuditActionStatus.CommandFailed),
            ReportOnlySkippedCount = target.Plan.ReportOnlyItems.Count,
            WslManualStepsSkippedCount = target.Plan.WslManualSteps.Count,
            AgeDeleteOutcomes = deleteOutcomes,
            ToolCommandOutcomes = commandOutcomes
        };
    }

    private static AgeDeleteAuditOutcome MapValidationFailureToAuditOutcome(
        AgeDeleteItem deleteItem,
        PathValidationOutcome validation)
    {
        AuditActionStatus status = validation.Status switch
        {
            PathGuardStatus.SkippedNotFound => AuditActionStatus.SkippedNotFound,
            PathGuardStatus.SkippedLocked => AuditActionStatus.SkippedLocked,
            _ => AuditActionStatus.RejectedByGuardrail
        };

        DeleteOutcomeMetrics metrics = status == AuditActionStatus.SkippedLocked
            ? new DeleteOutcomeMetrics(BytesFreed: 0, LockedEntriesCount: 1)
            : DeleteOutcomeMetrics.None;

        return CreateDeleteOutcome(deleteItem, status, metrics, $"[{validation.Status}] {validation.Reason}");
    }

    private static void MarkFrameLocked(DirectoryDeleteFrame frame, DirectoryDeletionProgress progress)
    {
        progress.LockedEntriesCount++;
        frame.HadLockedChild = true;
        if (frame.Parent is not null)
        {
            frame.Parent.HadLockedChild = true;
        }
    }

    private static bool TimestampsMatch(DateTime firstUtc, DateTime secondUtc) =>
        Math.Abs(firstUtc.ToUniversalTime().Ticks - secondUtc.ToUniversalTime().Ticks) <= TimestampToleranceTicks;

    private static AgeDeleteAuditOutcome CreateDeleteOutcome(
        AgeDeleteItem deleteItem,
        AuditActionStatus status,
        DeleteOutcomeMetrics metrics,
        string details) =>
        new()
        {
            RuleId = deleteItem.RuleId,
            Path = deleteItem.Path,
            EntryKind = deleteItem.EntryKind,
            Status = status,
            BytesFreed = metrics.BytesFreed,
            LockedEntriesCount = metrics.LockedEntriesCount,
            Details = details
        };

    private static ToolCommandAuditOutcome CreateCommandOutcome(
        ToolCommandItem commandItem,
        AuditActionStatus status,
        int? exitCode,
        string details) =>
        new()
        {
            RuleId = commandItem.RuleId,
            Executable = commandItem.Executable,
            Arguments = commandItem.Arguments,
            Status = status,
            ExitCode = exitCode,
            Details = details
        };

    private readonly record struct MutationSafetyCheck(bool CanProceed, bool Vanished, string UnsafeReason);

    private readonly record struct DeleteOutcomeMetrics(long BytesFreed, int LockedEntriesCount)
    {
        public static DeleteOutcomeMetrics None => new(0, 0);
    }

    private sealed record ExecutionTargetContext(
        CleanupPlan Plan,
        ResolvedConfig TrustedConfig,
        string PlanPath);

    private sealed class DirectoryDeleteFrame(string path, DirectoryDeleteFrame? parent)
    {
        public string Path { get; } = path;
        public DirectoryDeleteFrame? Parent { get; } = parent;
        public bool ChildrenEnumerated { get; set; }
        public bool HadLockedChild { get; set; }
    }

    private sealed class DirectoryDeletionProgress
    {
        public long BytesFreed { get; set; }
        public int DeletedFilesCount { get; set; }
        public int LockedEntriesCount { get; set; }
        public string? RejectionReason { get; set; }
    }
}
