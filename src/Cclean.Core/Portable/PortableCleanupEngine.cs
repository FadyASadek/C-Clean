using System.ComponentModel;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed class PortableCleanupEngine : IPortableCleanupEngine
{
    private const int SupportedAuditSchemaVersion = 1;
    private const int DefaultPortableScanDepth = 3;

    private readonly PortableEngineBoundaries _boundaries;
    private readonly PortableStorageManager _storageManager;
    private readonly TimeProvider _timeProvider;
    private readonly PortableCatalogBuilder _catalogBuilder;
    private readonly ScopedRecycleBinCleaner _recycleBinCleaner;
    private readonly PlanGenerator _planGenerator;
    private readonly PlanExecutor _planExecutor;

    public PortableCleanupEngine(
        PortableEngineBoundaries boundaries,
        PortableStorageManager storageManager,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(boundaries.FileSystem);
        ArgumentNullException.ThrowIfNull(boundaries.ProcessInspector);
        ArgumentNullException.ThrowIfNull(boundaries.RecycleBin);
        ArgumentNullException.ThrowIfNull(boundaries.SystemEnvironment);
        ArgumentNullException.ThrowIfNull(storageManager);

        _boundaries = boundaries;
        _storageManager = storageManager;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _catalogBuilder = new PortableCatalogBuilder(boundaries.FileSystem, boundaries.SystemEnvironment);
        _recycleBinCleaner = new ScopedRecycleBinCleaner(boundaries.RecycleBin);
        _planGenerator = new PlanGenerator(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            new WslAdvisor(boundaries.FileSystem, boundaries.ProcessInspector),
            _timeProvider);
        _planExecutor = new PlanExecutor(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            new NoOpToolCommandRunner(),
            _timeProvider);
    }

    public bool IsElevated => _boundaries.SystemEnvironment.IsElevated();

    public bool IsReadOnlyUsbFallback => _storageManager.IsReadOnlyFallback;

    public string TargetDrive => PathNormalization.NormalizeDriveRoot(_boundaries.SystemEnvironment.GetSystemDriveRoot());

    public string MachineName => _boundaries.SystemEnvironment.GetMachineName();

    public DriveSpaceSnapshot GetCurrentDriveSpace() =>
        _boundaries.SystemEnvironment.GetDriveSpace(TargetDrive);

    public Task<PortableScanResult> ScanAsync(
        IProgress<PortableScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => ExecuteScan(progress, cancellationToken), cancellationToken);

    public Task<PortableCleanResult> CleanAsync(
        PortableScanResult scanResult,
        IReadOnlySet<string> selectedCategoryIds,
        IProgress<PortableCleanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scanResult);
        ArgumentNullException.ThrowIfNull(selectedCategoryIds);

        return Task.Run(
            () => ExecuteClean(scanResult, selectedCategoryIds, progress, cancellationToken),
            cancellationToken);
    }

    private PortableScanResult ExecuteScan(
        IProgress<PortableScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        ScanContext context = CaptureScanContext();
        IReadOnlyList<PortableCategoryDefinition> visibleDefinitions = _catalogBuilder
            .BuildCatalog(context.TargetDrive, context.IsElevated)
            .Where(category => !category.HideWhenAbsent || category.DetectedOnMachine)
            .ToList();

        IReadOnlyList<PortableCategoryScanItem> scannedItems = ScanVisibleCategories(
            visibleDefinitions,
            context,
            progress,
            cancellationToken);

        return BuildScanResult(context, scannedItems);
    }

    private IReadOnlyList<PortableCategoryScanItem> ScanVisibleCategories(
        IReadOnlyList<PortableCategoryDefinition> visibleDefinitions,
        ScanContext context,
        IProgress<PortableScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        List<PortableCategoryScanItem> scannedItems = new(visibleDefinitions.Count);
        long discoveredBytesSoFar = 0;

        for (int index = 0; index < visibleDefinitions.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PortableCategoryDefinition category = visibleDefinitions[index];
            progress?.Report(new PortableScanProgress(
                index,
                visibleDefinitions.Count,
                category.TitleKey,
                discoveredBytesSoFar));

            PortableCategoryScanItem scanItem = ScanCategory(category, context);
            scannedItems.Add(scanItem);
            discoveredBytesSoFar += scanItem.ReclaimableBytes;
        }

        progress?.Report(new PortableScanProgress(
            visibleDefinitions.Count,
            visibleDefinitions.Count,
            string.Empty,
            discoveredBytesSoFar));

        return scannedItems;
    }

    private ScanContext CaptureScanContext()
    {
        string targetDrive = TargetDrive;
        return new ScanContext
        {
            ScannedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = MachineName,
            TargetDrive = targetDrive,
            IsElevated = _boundaries.SystemEnvironment.IsElevated(),
            IsWindowsUpdateActive = _boundaries.SystemEnvironment.IsWindowsUpdateActive(),
            DriveSpace = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive),
            RunningProcesses = CaptureRunningProcessSet(),
            UserProfilePath = _boundaries.SystemEnvironment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty,
            LocalAppDataPath = _boundaries.SystemEnvironment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty
        };
    }

    private PortableCategoryScanItem ScanCategory(PortableCategoryDefinition category, ScanContext context) =>
        category.Kind == PortableCategoryKind.RecycleBin
            ? ScanRecycleBinCategory(category, context.TargetDrive)
            : ScanFileRulesCategory(category, context);

    private PortableCategoryScanItem ScanRecycleBinCategory(
        PortableCategoryDefinition category,
        string targetDrive)
    {
        RecycleBinInfo binInfo = QueryRecycleBinSafely(targetDrive);
        long reclaimableBytes = Math.Max(0L, binInfo.SizeBytes);
        long itemCount = Math.Max(0L, binInfo.ItemCount);

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = category.Kind,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = category.CheckedByDefault,
            IsVisible = true,
            IsSelectable = reclaimableBytes > 0 || itemCount > 0,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null
        };
    }

    private RecycleBinInfo QueryRecycleBinSafely(string targetDrive)
    {
        if (!string.Equals(targetDrive, ScopedRecycleBinCleaner.RequiredSystemDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return new RecycleBinInfo(0, 0);
        }

        try
        {
            return _recycleBinCleaner.QuerySystemDrive(targetDrive);
        }
        catch (Win32Exception)
        {
            return new RecycleBinInfo(0, 0);
        }
    }

    private PortableCategoryScanItem ScanFileRulesCategory(
        PortableCategoryDefinition category,
        ScanContext context)
    {
        if (category.RequiresElevation && !context.IsElevated)
        {
            return CreateBlockedScanItem(category, PortableCategoryBlockReason.RequiresElevation, []);
        }

        if (category.RequiresWindowsUpdateIdle && context.IsWindowsUpdateActive)
        {
            return CreateBlockedScanItem(category, PortableCategoryBlockReason.WindowsUpdateActive, []);
        }

        CategoryRuleEvaluation evaluation = PrepareRuleEvaluation(category, context.RunningProcesses);
        if (evaluation.ActiveRules.Count == 0)
        {
            return CreateBlockedScanItem(category, evaluation.BlockReason, evaluation.ActiveBlockers);
        }

        return EvaluateFileRulesPlan(category, context, evaluation);
    }

    private static CategoryRuleEvaluation PrepareRuleEvaluation(
        PortableCategoryDefinition category,
        HashSet<string> runningProcesses)
    {
        IReadOnlyList<string> activeBlockers = FindMatchingProcesses(category.BlockingProcessNames, runningProcesses);
        PortableCategoryBlockReason blockReason = activeBlockers.Count > 0
            ? PortableCategoryBlockReason.BrowserRunning
            : PortableCategoryBlockReason.None;
        List<PortableCategoryRuleGroup> activeGroups = FilterActiveRuleGroups(category.RuleGroups, runningProcesses);
        List<ResolvedAgeDeleteRule> activeRules = activeGroups.SelectMany(group => group.Rules).ToList();

        return new CategoryRuleEvaluation(blockReason, activeBlockers, activeGroups, activeRules);
    }

    private PortableCategoryScanItem EvaluateFileRulesPlan(
        PortableCategoryDefinition category,
        ScanContext context,
        CategoryRuleEvaluation evaluation)
    {
        ResolvedConfig categoryConfig = BuildCategoryConfig(context, evaluation.ActiveRules);
        CleanupPlan plan = _planGenerator.Generate(categoryConfig, PlanTier.Safe);

        long reclaimableBytes = plan.AgeDeleteItems.Sum(deleteItem => deleteItem.SizeBytes);
        long itemCount = plan.AgeDeleteItems.Sum(deleteItem => (long)Math.Max(1, deleteItem.FileCount));
        int lockedSkippedCount = plan.SkippedCandidates.Count(candidate =>
            string.Equals(candidate.ReasonCode, nameof(PathGuardStatus.SkippedLocked), StringComparison.Ordinal));
        IReadOnlyList<string> requiredClosedProcesses = CollectRequiredClosedProcesses(
            category,
            evaluation.ActiveGroups,
            plan);

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = category.Kind,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = category.CheckedByDefault,
            IsVisible = true,
            IsSelectable = evaluation.BlockReason == PortableCategoryBlockReason.None
                && (reclaimableBytes > 0 || itemCount > 0),
            BlockReason = evaluation.BlockReason,
            ActiveBlockingProcesses = evaluation.ActiveBlockers,
            RequiredClosedProcesses = requiredClosedProcesses,
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = lockedSkippedCount,
            Plan = plan,
            TrustedConfig = categoryConfig
        };
    }

    private PortableCleanResult ExecuteClean(
        PortableScanResult scanResult,
        IReadOnlySet<string> selectedCategoryIds,
        IProgress<PortableCleanProgress>? progress,
        CancellationToken cancellationToken)
    {
        CleanContext context = CaptureCleanContext(scanResult.TargetDrive, selectedCategoryIds);
        IReadOnlyList<PortableCategoryAuditEntry> outcomes = CleanCategories(
            scanResult,
            context,
            progress,
            cancellationToken);
        DriveSpaceSnapshot updatedDriveSpace = _boundaries.SystemEnvironment.GetDriveSpace(scanResult.TargetDrive);

        return BuildAndPersistCleanResult(scanResult, context, updatedDriveSpace, outcomes);
    }

    private IReadOnlyList<PortableCategoryAuditEntry> CleanCategories(
        PortableScanResult scanResult,
        CleanContext context,
        IProgress<PortableCleanProgress>? progress,
        CancellationToken cancellationToken)
    {
        int totalSelected = scanResult.Categories.Count(category => context.SelectedCategoryIds.Contains(category.Id));
        List<PortableCategoryAuditEntry> outcomes = new(scanResult.Categories.Count);
        int completedSelected = 0;
        long bytesFreedSoFar = 0;

        foreach (PortableCategoryScanItem category in scanResult.Categories)
        {
            if (!context.SelectedCategoryIds.Contains(category.Id))
            {
                outcomes.Add(CreateSkippedAuditEntry(
                    category.Id,
                    PortableCategoryCleanStatus.SkippedUnselected,
                    "Category was not selected."));
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new PortableCleanProgress(completedSelected, totalSelected, category.TitleKey, bytesFreedSoFar));

            PortableCategoryAuditEntry outcome = CleanCategory(category, scanResult.TargetDrive, context);
            outcomes.Add(outcome);
            completedSelected++;
            bytesFreedSoFar += outcome.BytesFreed;
        }

        progress?.Report(new PortableCleanProgress(completedSelected, totalSelected, string.Empty, bytesFreedSoFar));
        return outcomes;
    }

    private CleanContext CaptureCleanContext(
        string targetDrive,
        IReadOnlySet<string> selectedCategoryIds) =>
        new()
        {
            DriveSpaceBefore = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive),
            IsElevated = _boundaries.SystemEnvironment.IsElevated(),
            IsWindowsUpdateActive = _boundaries.SystemEnvironment.IsWindowsUpdateActive(),
            RunningProcesses = CaptureRunningProcessSet(),
            SelectedCategoryIds = new HashSet<string>(selectedCategoryIds, StringComparer.OrdinalIgnoreCase)
        };

    private PortableCategoryAuditEntry CleanCategory(
        PortableCategoryScanItem category,
        string targetDrive,
        CleanContext context) =>
        category.Kind == PortableCategoryKind.RecycleBin
            ? CleanRecycleBinCategory(category.Id, targetDrive)
            : CleanFileRulesCategory(category, context);

    private PortableCategoryAuditEntry CleanRecycleBinCategory(string categoryId, string targetDrive)
    {
        try
        {
            RecycleBinInfo emptied = _recycleBinCleaner.EmptySystemDrive(targetDrive);
            return BuildRecycleBinOutcome(categoryId, emptied);
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException)
        {
            return CreateSkippedAuditEntry(
                categoryId,
                PortableCategoryCleanStatus.Failed,
                $"Recycle Bin cleanup failed: {ex.Message}");
        }
    }

    private static PortableCategoryAuditEntry BuildRecycleBinOutcome(string categoryId, RecycleBinInfo emptied)
    {
        if (emptied.SizeBytes <= 0 && emptied.ItemCount <= 0)
        {
            return CreateSkippedAuditEntry(
                categoryId,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "C:\\ Recycle Bin is already empty.");
        }

        int deletedCount = emptied.ItemCount > int.MaxValue
            ? int.MaxValue
            : (int)Math.Max(0L, emptied.ItemCount);

        return new PortableCategoryAuditEntry
        {
            CategoryId = categoryId,
            Status = PortableCategoryCleanStatus.Cleaned,
            BytesFreed = Math.Max(0L, emptied.SizeBytes),
            DeletedCount = deletedCount,
            LockedSkippedCount = 0,
            GuardrailRejectedCount = 0,
            Details = $"Emptied {ScopedRecycleBinCleaner.RequiredSystemDriveRoot} Recycle Bin ({deletedCount} item(s))."
        };
    }

    private PortableCategoryAuditEntry CleanFileRulesCategory(
        PortableCategoryScanItem category,
        CleanContext context)
    {
        PortableCategoryAuditEntry? liveGuardSkip = CheckLiveCleanPreconditions(category, context);
        if (liveGuardSkip is not null)
        {
            return liveGuardSkip;
        }

        if (category.Plan is null || category.TrustedConfig is null || category.Plan.AgeDeleteItems.Count == 0)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "No cleanable items in category.");
        }

        string virtualPlanPath = Path.Combine(_storageManager.DataDirectory, $"portable-{category.Id}.plan.json");
        ApplyAuditReport audit = _planExecutor.Execute(category.Plan, category.TrustedConfig, virtualPlanPath);
        return MapApplyAuditToCategoryEntry(category.Id, audit);
    }

    private static PortableCategoryAuditEntry? CheckLiveCleanPreconditions(
        PortableCategoryScanItem category,
        CleanContext context)
    {
        if (CategoryRequiresElevation(category) && !context.IsElevated)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedRequiresElevation,
                "Category requires Administrator privileges.");
        }

        if (CategoryRequiresWindowsUpdateIdle(category) && context.IsWindowsUpdateActive)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedWindowsUpdateActive,
                "Windows Update is active; skipped safely.");
        }

        IReadOnlyList<string> activeProcesses = FindMatchingProcesses(
            category.RequiredClosedProcesses,
            context.RunningProcesses);
        if (activeProcesses.Count > 0)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedBlockedByProcess,
                $"Blocked by live running process(es): {string.Join(", ", activeProcesses)}.");
        }

        return null;
    }

    private PortableCleanResult BuildAndPersistCleanResult(
        PortableScanResult scanResult,
        CleanContext context,
        DriveSpaceSnapshot updatedDriveSpace,
        IReadOnlyList<PortableCategoryAuditEntry> outcomes)
    {
        PortableCleanAuditReport auditReport = new()
        {
            SchemaVersion = SupportedAuditSchemaVersion,
            CleanedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = scanResult.MachineName,
            TargetDrive = scanResult.TargetDrive,
            WasElevated = context.IsElevated,
            TotalBytesFreed = outcomes.Sum(entry => entry.BytesFreed),
            FreeSpaceBeforeBytes = context.DriveSpaceBefore.FreeBytes,
            FreeSpaceAfterBytes = updatedDriveSpace.FreeBytes,
            TotalDeletedCount = outcomes.Sum(entry => entry.DeletedCount),
            TotalLockedSkippedCount = outcomes.Sum(entry => entry.LockedSkippedCount),
            TotalGuardrailRejectedCount = outcomes.Sum(entry => entry.GuardrailRejectedCount),
            CategoryOutcomes = outcomes
        };

        string? auditLogPath = _storageManager.TrySaveAuditReport(auditReport);

        return new PortableCleanResult
        {
            AuditReport = auditReport,
            UpdatedDriveSpace = updatedDriveSpace,
            AuditLogPath = auditLogPath,
            SavedAuditToUsb = auditLogPath is not null,
            IsReadOnlyFallback = _storageManager.IsReadOnlyFallback
        };
    }

    private HashSet<string> CaptureRunningProcessSet() =>
        new(_boundaries.ProcessInspector.GetRunningProcessNames(), StringComparer.OrdinalIgnoreCase);

    private static PortableScanResult BuildScanResult(
        ScanContext context,
        IReadOnlyList<PortableCategoryScanItem> scannedItems) =>
        new()
        {
            ScannedAtUtc = context.ScannedAtUtc,
            MachineName = context.MachineName,
            TargetDrive = context.TargetDrive,
            IsElevated = context.IsElevated,
            IsWindowsUpdateActive = context.IsWindowsUpdateActive,
            DriveSpace = context.DriveSpace,
            Categories = scannedItems,
            TotalReclaimableBytes = scannedItems.Sum(category => category.ReclaimableBytes),
            SafeDefaultReclaimableBytes = scannedItems
                .Where(category => category.IsSelectable && category.CheckedByDefault)
                .Sum(category => category.ReclaimableBytes)
        };

    private static ResolvedConfig BuildCategoryConfig(
        ScanContext context,
        IReadOnlyList<ResolvedAgeDeleteRule> activeRules) =>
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
            AgeDeleteRules = activeRules,
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

    private static PortableCategoryScanItem CreateBlockedScanItem(
        PortableCategoryDefinition category,
        PortableCategoryBlockReason blockReason,
        IReadOnlyList<string> activeBlockers) =>
        new()
        {
            Id = category.Id,
            Kind = category.Kind,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = category.CheckedByDefault,
            IsVisible = true,
            IsSelectable = false,
            BlockReason = blockReason,
            ActiveBlockingProcesses = activeBlockers,
            RequiredClosedProcesses = category.BlockingProcessNames,
            ReclaimableBytes = 0,
            ItemCount = 0,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null
        };

    private static List<PortableCategoryRuleGroup> FilterActiveRuleGroups(
        IReadOnlyList<PortableCategoryRuleGroup> ruleGroups,
        HashSet<string> runningProcesses)
    {
        List<PortableCategoryRuleGroup> activeGroups = new(ruleGroups.Count);
        foreach (PortableCategoryRuleGroup group in ruleGroups)
        {
            if (!group.RequiredClosedProcesses.Any(runningProcesses.Contains))
            {
                activeGroups.Add(group);
            }
        }

        return activeGroups;
    }

    private static IReadOnlyList<string> FindMatchingProcesses(
        IReadOnlyList<string> targetProcesses,
        HashSet<string> runningProcesses) =>
        targetProcesses
            .Where(runningProcesses.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IReadOnlyList<string> CollectRequiredClosedProcesses(
        PortableCategoryDefinition category,
        IReadOnlyList<PortableCategoryRuleGroup> activeGroups,
        CleanupPlan plan)
    {
        HashSet<string> requiredProcesses = new(category.BlockingProcessNames, StringComparer.OrdinalIgnoreCase);
        if (plan.AgeDeleteItems.Count == 0)
        {
            return requiredProcesses.ToList();
        }

        HashSet<string> plannedRuleIds = new(
            plan.AgeDeleteItems.Select(deleteItem => deleteItem.RuleId),
            StringComparer.OrdinalIgnoreCase);

        foreach (PortableCategoryRuleGroup group in activeGroups)
        {
            if (group.RequiredClosedProcesses.Count > 0
                && group.Rules.Any(rule => plannedRuleIds.Contains(rule.Id)))
            {
                requiredProcesses.UnionWith(group.RequiredClosedProcesses);
            }
        }

        return requiredProcesses.ToList();
    }

    private static PortableCategoryAuditEntry MapApplyAuditToCategoryEntry(
        string categoryId,
        ApplyAuditReport audit)
    {
        PortableCategoryCleanStatus status = DetermineFileCategoryCleanStatus(audit);
        string details =
            $"Deleted {audit.DeletedCount} item(s), skipped {audit.LockedEntriesCount} locked, rejected {audit.RejectedCount} by guardrails.";

        return new PortableCategoryAuditEntry
        {
            CategoryId = categoryId,
            Status = status,
            BytesFreed = audit.BytesFreed,
            DeletedCount = audit.DeletedCount,
            LockedSkippedCount = audit.LockedEntriesCount,
            GuardrailRejectedCount = audit.RejectedCount,
            Details = details
        };
    }

    private static PortableCategoryCleanStatus DetermineFileCategoryCleanStatus(ApplyAuditReport audit)
    {
        if (audit.LockedEntriesCount > 0)
        {
            return PortableCategoryCleanStatus.CleanedWithLockedSkips;
        }

        if (audit.DeletedCount > 0 || audit.BytesFreed > 0)
        {
            return PortableCategoryCleanStatus.Cleaned;
        }

        if (audit.RejectedCount > 0)
        {
            return PortableCategoryCleanStatus.Failed;
        }

        return PortableCategoryCleanStatus.SkippedNothingToClean;
    }

    private static PortableCategoryAuditEntry CreateSkippedAuditEntry(
        string categoryId,
        PortableCategoryCleanStatus status,
        string details) =>
        new()
        {
            CategoryId = categoryId,
            Status = status,
            BytesFreed = 0,
            DeletedCount = 0,
            LockedSkippedCount = 0,
            GuardrailRejectedCount = 0,
            Details = details
        };

    private static bool CategoryRequiresElevation(PortableCategoryScanItem category) =>
        string.Equals(category.Id, PortableCategoryIds.WindowsUpdateCache, StringComparison.OrdinalIgnoreCase)
        || category.BlockReason == PortableCategoryBlockReason.RequiresElevation;

    private static bool CategoryRequiresWindowsUpdateIdle(PortableCategoryScanItem category) =>
        string.Equals(category.Id, PortableCategoryIds.WindowsUpdateCache, StringComparison.OrdinalIgnoreCase)
        || category.BlockReason == PortableCategoryBlockReason.WindowsUpdateActive;

    private sealed record CategoryRuleEvaluation(
        PortableCategoryBlockReason BlockReason,
        IReadOnlyList<string> ActiveBlockers,
        IReadOnlyList<PortableCategoryRuleGroup> ActiveGroups,
        IReadOnlyList<ResolvedAgeDeleteRule> ActiveRules);

    private sealed class ScanContext
    {
        public required DateTime ScannedAtUtc { get; init; }
        public required string MachineName { get; init; }
        public required string TargetDrive { get; init; }
        public required bool IsElevated { get; init; }
        public required bool IsWindowsUpdateActive { get; init; }
        public required DriveSpaceSnapshot DriveSpace { get; init; }
        public required HashSet<string> RunningProcesses { get; init; }
        public required string UserProfilePath { get; init; }
        public required string LocalAppDataPath { get; init; }
    }

    private sealed class CleanContext
    {
        public required DriveSpaceSnapshot DriveSpaceBefore { get; init; }
        public required bool IsElevated { get; init; }
        public required bool IsWindowsUpdateActive { get; init; }
        public required HashSet<string> RunningProcesses { get; init; }
        public required HashSet<string> SelectedCategoryIds { get; init; }
    }

    private sealed class NoOpToolCommandRunner : IToolCommandRunner
    {
        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments) =>
            new(
                ExitCode: -1,
                StandardOutput: string.Empty,
                StandardError: "External tool commands are disabled in portable cleanup mode.",
                FailedToStart: true,
                ErrorMessage: "External tool commands are disabled in portable cleanup mode.");
    }
}
