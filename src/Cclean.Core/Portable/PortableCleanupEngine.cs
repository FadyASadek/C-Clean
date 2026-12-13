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
    private const int MaxWindowsOldMeasuredEntries = 500_000;
    private const int MaxLiveLockSampleFiles = 32;
    private const int MaxLiveLockVisitedDirectories = 500;
    private const int V3IntelligenceStageCount = 5;
    private const string WindowsOldFolderName = "Windows.old";
    private const string HibernationFileName = "hiberfil.sys";
    private const string WindowsOldRegistryKey =
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations";

    private static readonly TimeSpan LiveLockInspectionTimeout =
        WindowsRestartManagerBoundary.DefaultRestartManagerTimeout;
    private static readonly TimeSpan AgedRecycleBinMinAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan RegAddCommandTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NativeCleanupCommandTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PowerCfgCommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly RecycleBinAgedScanSnapshot EmptyRecycleBinAgedSnapshot = new(0L, 0L, [], []);

    private static readonly HashSet<string> AdditionalProtectedRootOrphanNames = new(StringComparer.OrdinalIgnoreCase)
    {
        WindowsOldFolderName,
        "NVIDIA",
        "AMD",
        "$WINDOWS.~BT",
        "$WINDOWS.~WS",
        "$WinREAgent",
        "MSOCache",
        "Intel",
        "inetpub"
    };

    private static readonly HashSet<string> PriorityLockSampleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".dll",
        ".msi",
        ".cab",
        ".log"
    };

    private readonly PortableEngineBoundaries _boundaries;
    private readonly PortableEngineV3Boundaries _v3Boundaries;
    private readonly PortableStorageManager _storageManager;
    private readonly TimeProvider _timeProvider;
    private readonly PortableCatalogBuilder _catalogBuilder;
    private readonly ScopedRecycleBinCleaner _recycleBinCleaner;
    private readonly IRecycleBinAgedInspector _recycleBinAgedInspector;
    private readonly PlanGenerator _planGenerator;
    private readonly PlanExecutor _planExecutor;
    private readonly HeuristicCacheDiscovery _heuristicDiscovery;
    private readonly TempClusterLeakDetector _tempClusterDetector;
    private readonly SmartSpaceInspector _spaceInspector;
    private readonly RootCauseDoctor _rootCauseDoctor;
    private readonly DevCacheRelocator _devCacheRelocator;

    public PortableCleanupEngine(
        PortableEngineBoundaries boundaries,
        PortableStorageManager storageManager,
        TimeProvider? timeProvider = null,
        PortableEngineV3Boundaries? v3Boundaries = null)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        ArgumentNullException.ThrowIfNull(boundaries.FileSystem);
        ArgumentNullException.ThrowIfNull(boundaries.ProcessInspector);
        ArgumentNullException.ThrowIfNull(boundaries.RecycleBin);
        ArgumentNullException.ThrowIfNull(boundaries.SystemEnvironment);
        ArgumentNullException.ThrowIfNull(storageManager);

        PortableEngineV3Boundaries resolvedV3 = v3Boundaries ?? PortableEngineV3Boundaries.CreatePassiveNoOp();
        ValidateV3Boundaries(resolvedV3);

        _boundaries = boundaries;
        _v3Boundaries = resolvedV3;
        _storageManager = storageManager;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _catalogBuilder = new PortableCatalogBuilder(boundaries.FileSystem, boundaries.SystemEnvironment);
        _recycleBinCleaner = new ScopedRecycleBinCleaner(boundaries.RecycleBin);
        _recycleBinAgedInspector = resolvedV3.RecycleBinAgedInspector
            ?? PortableEngineV3Boundaries.CreatePassiveRecycleBinAgedInspector();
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

        HeuristicDiscoveryBoundaries heuristicBoundaries = new(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            resolvedV3.ProcessExecutableInspector,
            resolvedV3.FileLockInspector,
            boundaries.SystemEnvironment);
        DevRelocatorBoundaries devRelocatorBoundaries = new(
            boundaries.FileSystem,
            boundaries.ProcessInspector,
            boundaries.SystemEnvironment,
            resolvedV3.StorageDriveInspector,
            resolvedV3.UserEnvironment,
            resolvedV3.ActionRunner);

        _heuristicDiscovery = new HeuristicCacheDiscovery(heuristicBoundaries, _timeProvider);
        _tempClusterDetector = new TempClusterLeakDetector(heuristicBoundaries, _timeProvider);
        _spaceInspector = new SmartSpaceInspector(boundaries.FileSystem, boundaries.SystemEnvironment);
        _rootCauseDoctor = new RootCauseDoctor(
            boundaries.FileSystem,
            boundaries.SystemEnvironment,
            resolvedV3.FileVersionInspector,
            resolvedV3.ActionRunner);
        _devCacheRelocator = new DevCacheRelocator(devRelocatorBoundaries, storageManager.PortableRootDirectory);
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
        CancellationToken cancellationToken = default) =>
        CleanAsync(scanResult, selectedCategoryIds, selectedSubItemIds: null, progress, cancellationToken);

    public Task<PortableCleanResult> CleanAsync(
        PortableScanResult scanResult,
        IReadOnlySet<string> selectedCategoryIds,
        IReadOnlySet<string>? selectedSubItemIds,
        IProgress<PortableCleanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scanResult);
        ArgumentNullException.ThrowIfNull(selectedCategoryIds);

        CleanExecutionRequest request = new(scanResult, selectedCategoryIds, selectedSubItemIds);
        return Task.Run(
            () => ExecuteClean(request, progress, cancellationToken),
            cancellationToken);
    }

    public bool TryOpenFolder(string folderPath) =>
        !string.IsNullOrWhiteSpace(folderPath) && _v3Boundaries.ActionRunner.TryOpenFolder(folderPath);

    public bool TryOpenRecycleBin() => _v3Boundaries.ActionRunner.TryOpenRecycleBin();

    public Task<HibernationDisableResult> DisableHibernationAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ExecuteDisableHibernation(cancellationToken), cancellationToken);

    public Task<HibernationDisableResult> EnableHibernationAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ExecuteEnableHibernation(cancellationToken), cancellationToken);

    public Task<PortableCategoryAuditEntry> EmptyRecycleBinFullAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => ExecuteEmptyRecycleBinFull(cancellationToken), cancellationToken);

    public Task<DevRelocationResult> RelocateDevCachesAsync(
        string destinationDriveRoot,
        CancellationToken cancellationToken = default) =>
        _devCacheRelocator.RelocateAsync(TargetDrive, destinationDriveRoot, cancellationToken);

    private PortableScanResult ExecuteScan(
        IProgress<PortableScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ScanContext context = CaptureScanContext();
        IReadOnlyList<PortableCategoryDefinition> allDefinitions = _catalogBuilder
            .BuildCatalog(context.TargetDrive, context.IsElevated);
        IReadOnlyList<PortableCategoryDefinition> visibleDefinitions = allDefinitions
            .Where(category => !category.HideWhenAbsent || category.DetectedOnMachine)
            .ToList();
        HashSet<string> excludedHeuristicRoots = PortableCatalogBuilder.CollectAllBuiltInRuleRoots(allDefinitions);

        ScanExecutionState state = new(
            context,
            new List<PortableCategoryScanItem>(visibleDefinitions.Count + 2),
            new ScanProgressTracker(visibleDefinitions.Count + V3IntelligenceStageCount, progress),
            cancellationToken);

        ScanCatalogCategories(visibleDefinitions, state);
        ScanIntelligenceResult intelligence = RunV3IntelligenceStages(state, excludedHeuristicRoots);
        state.Tracker.ReportCompletion();

        return BuildScanResult(context, state.ScannedItems, intelligence);
    }

    private void ScanCatalogCategories(
        IReadOnlyList<PortableCategoryDefinition> visibleDefinitions,
        ScanExecutionState state)
    {
        foreach (PortableCategoryDefinition category in visibleDefinitions)
        {
            RunTrackedCategoryStage(
                category.TitleKey,
                state,
                () => ScanCategory(category, state.Context, state.CancellationToken));
        }
    }

    private ScanIntelligenceResult RunV3IntelligenceStages(
        ScanExecutionState state,
        IReadOnlySet<string> excludedHeuristicRoots)
    {
        HashSet<string> tempFilesPlannedPaths = CollectTempFilesPlannedPaths(state.ScannedItems);

        RunTrackedCategoryStage(
            PortableTextKeys.CatTempClusterLeaksTitle,
            state,
            () => ScanTempClusterLeaksCategory(state.Context, tempFilesPlannedPaths, state.CancellationToken));

        RunTrackedCategoryStage(
            PortableTextKeys.CatSmartDiscoveredTitle,
            state,
            () => ScanSmartDiscoveredAppCachesCategory(state.Context, excludedHeuristicRoots, state.CancellationToken));

        IReadOnlyList<SpaceInsightItem> spaceInsights = RunTrackedStage(
            PortableTextKeys.TabSpaceInsights,
            state,
            () => _spaceInspector.Inspect(state.Context.TargetDrive, state.CancellationToken));

        IReadOnlyList<HealthDiagnosticItem> healthDiagnostics = RunTrackedStage(
            PortableTextKeys.DoctorSectionTitle,
            state,
            () => _rootCauseDoctor.Diagnose(state.Context.TargetDrive, state.CancellationToken));

        DevRelocationOpportunity? devRelocation = RunTrackedStage(
            PortableTextKeys.TabDevRelocator,
            state,
            () =>
            {
                DevRelocationOpportunity opportunity = _devCacheRelocator.DetectOpportunity(state.Context.TargetDrive);
                return opportunity.IsAvailable ? opportunity : null;
            });

        return new ScanIntelligenceResult(spaceInsights, healthDiagnostics, devRelocation);
    }

    private static void RunTrackedCategoryStage(
        string titleKey,
        ScanExecutionState state,
        Func<PortableCategoryScanItem?> scanStage)
    {
        PortableCategoryScanItem? scanItem = RunTrackedStage(titleKey, state, scanStage);
        if (scanItem is not null)
        {
            state.ScannedItems.Add(scanItem);
            state.Tracker.SetDiscoveredBytes(ComputeTotalReclaimableBytes(state.ScannedItems));
        }
    }

    private static TResult RunTrackedStage<TResult>(
        string titleKey,
        ScanExecutionState state,
        Func<TResult> stageAction)
    {
        state.CancellationToken.ThrowIfCancellationRequested();
        state.Tracker.ReportStepStart(titleKey);
        TResult outcome = stageAction();
        state.Tracker.CompleteStep();
        return outcome;
    }

    private ScanContext CaptureScanContext()
    {
        string targetDrive = TargetDrive;
        string? systemVolumeRoot = PortableCatalogBuilder.TryResolveSystemVolumeRoot(
            _boundaries.FileSystem,
            _boundaries.SystemEnvironment,
            targetDrive);
        RecycleBinInfo recycleBinInfo = QueryRecycleBinSafely(targetDrive);
        RecycleBinAgedScanSnapshot recycleBinAged = InspectRecycleBinAgedSafely(targetDrive);
        long hibernationFileBytes = MeasureHibernationFileBytesForVolume(systemVolumeRoot);

        return new ScanContext
        {
            ScannedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = MachineName,
            TargetDrive = targetDrive,
            SystemVolumeRoot = systemVolumeRoot,
            IsElevated = _boundaries.SystemEnvironment.IsElevated(),
            IsWindowsUpdateActive = _boundaries.SystemEnvironment.IsWindowsUpdateActive(),
            DriveSpace = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive),
            RunningProcesses = CaptureRunningProcessSet(),
            UserProfilePath = _boundaries.SystemEnvironment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty,
            LocalAppDataPath = _boundaries.SystemEnvironment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty,
            RecycleBinInfo = recycleBinInfo,
            RecycleBinAged = recycleBinAged,
            HibernationFileBytes = hibernationFileBytes
        };
    }

    private PortableCategoryScanItem? ScanCategory(
        PortableCategoryDefinition category,
        ScanContext context,
        CancellationToken cancellationToken) =>
        category.Kind switch
        {
            PortableCategoryKind.RecycleBinAged => ScanRecycleBinAgedCategory(category, context.RecycleBinAged),
            PortableCategoryKind.RecycleBin => ScanRecycleBinCategory(category, context.RecycleBinInfo),
            PortableCategoryKind.WindowsOldCleanup => ScanWindowsOldCategory(category, context, cancellationToken),
            PortableCategoryKind.DismComponentCleanup => ScanDismComponentCategory(category, context),
            PortableCategoryKind.EmptyRootOrphans => ScanEmptyRootOrphansCategory(category, context, cancellationToken),
            _ => ScanFileRulesCategory(category, context)
        };

    private PortableCategoryScanItem? ScanWindowsOldCategory(
        PortableCategoryDefinition category,
        ScanContext context,
        CancellationToken cancellationToken)
    {
        if (context.SystemVolumeRoot is null)
        {
            return null;
        }

        string? windowsOldPath = _catalogBuilder.TryNormalizeExistingSafeDirectory(
            Path.Combine(context.SystemVolumeRoot, WindowsOldFolderName),
            context.TargetDrive);
        if (windowsOldPath is null)
        {
            return null;
        }

        DirectoryMeasurement measurement = MeasureDirectoryReadOnly(windowsOldPath, cancellationToken);
        long itemCount = measurement.FileCount > 0 ? measurement.FileCount : measurement.DirectoryCount;
        PortableCategoryBlockReason blockReason = context.IsElevated
            ? PortableCategoryBlockReason.None
            : PortableCategoryBlockReason.RequiresElevation;

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = PortableCategoryKind.WindowsOldCleanup,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = context.IsElevated && (measurement.TotalBytes > 0 || itemCount > 0),
            BlockReason = blockReason,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = measurement.TotalBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            TargetPaths = [windowsOldPath],
            WarningNoteKey = PortableTextKeys.CatWindowsOldWarning,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, PortableCategoryKind.WindowsOldCleanup)
        };
    }

    private static PortableCategoryScanItem ScanDismComponentCategory(
        PortableCategoryDefinition category,
        ScanContext context)
    {
        if (!context.IsElevated)
        {
            return CreateBlockedScanItem(category, PortableCategoryBlockReason.RequiresElevation, []);
        }

        if (context.IsWindowsUpdateActive)
        {
            return CreateBlockedScanItem(category, PortableCategoryBlockReason.WindowsUpdateActive, []);
        }

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = PortableCategoryKind.DismComponentCleanup,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = 0,
            ItemCount = 1,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, PortableCategoryKind.DismComponentCleanup)
        };
    }

    private PortableCategoryScanItem? ScanEmptyRootOrphansCategory(
        PortableCategoryDefinition category,
        ScanContext context,
        CancellationToken cancellationToken)
    {
        if (context.SystemVolumeRoot is null)
        {
            return null;
        }

        List<string> emptyOrphans = DiscoverConfirmedEmptyRootOrphans(context.SystemVolumeRoot, cancellationToken);
        if (emptyOrphans.Count == 0)
        {
            return null;
        }

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = PortableCategoryKind.EmptyRootOrphans,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = 0,
            ItemCount = emptyOrphans.Count,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            TargetPaths = emptyOrphans,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, PortableCategoryKind.EmptyRootOrphans)
        };
    }

    private PortableCategoryScanItem? ScanTempClusterLeaksCategory(
        ScanContext context,
        IReadOnlySet<string> tempFilesPlannedPaths,
        CancellationToken cancellationToken)
    {
        TempClusterDetectionResult detection = _tempClusterDetector.Detect(context.TargetDrive, cancellationToken);
        IReadOnlyList<AgeDeleteItem> filteredItems = tempFilesPlannedPaths.Count == 0
            ? detection.SafeClusterItems
            : detection.SafeClusterItems
                .Where(item => !tempFilesPlannedPaths.Contains(NormalizePathForComparison(item.Path)))
                .ToList();
        if (filteredItems.Count == 0)
        {
            return null;
        }

        long reclaimableBytes = filteredItems.Sum(item => item.SizeBytes);
        ResolvedConfig trustedConfig = BuildCategoryConfig(
            context,
            BuildTempClusterAllowRules(detection.AllowedDeleteRoots));
        CleanupPlan plan = CreateTempClusterPlan(context, filteredItems);

        return new PortableCategoryScanItem
        {
            Id = PortableCategoryIds.TempClusterLeaks,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatTempClusterLeaksTitle,
            DescriptionKey = PortableTextKeys.CatTempClusterLeaksDesc,
            CheckedByDefault = true,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = filteredItems.Count,
            LockedSkippedDuringScan = 0,
            Plan = plan,
            TrustedConfig = trustedConfig,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(
                PortableCategoryIds.TempClusterLeaks,
                PortableCategoryKind.FileRules)
        };
    }

    private static CleanupPlan CreateTempClusterPlan(
        ScanContext context,
        IReadOnlyList<AgeDeleteItem> items) =>
        new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = context.ScannedAtUtc,
            MachineName = context.MachineName,
            ProfileName = "Portable",
            DevCacheRoot = string.Empty,
            TargetDrive = context.TargetDrive,
            Tier = PlanTier.Safe,
            AgeDeleteItems = items,
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

    private PortableCategoryScanItem? ScanSmartDiscoveredAppCachesCategory(
        ScanContext context,
        IReadOnlySet<string> excludedHeuristicRoots,
        CancellationToken cancellationToken)
    {
        List<PortableDiscoveredSubItem> subItems = _heuristicDiscovery
            .Discover(context.TargetDrive, excludedHeuristicRoots, cancellationToken)
            .Where(subItem => subItem.Confidence == HeuristicConfidence.High)
            .ToList();
        if (subItems.Count == 0)
        {
            return null;
        }

        bool isSelectable = subItems.Any(subItem => subItem.IsSelectable);
        bool checkedByDefault = subItems.Any(subItem => subItem.IsSelectable && subItem.CheckedByDefault);

        return new PortableCategoryScanItem
        {
            Id = PortableCategoryIds.SmartDiscoveredAppCaches,
            Kind = PortableCategoryKind.HeuristicAppCaches,
            TitleKey = PortableTextKeys.CatSmartDiscoveredTitle,
            DescriptionKey = PortableTextKeys.CatSmartDiscoveredDesc,
            CheckedByDefault = checkedByDefault,
            IsVisible = true,
            IsSelectable = isSelectable,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = subItems.Sum(subItem => subItem.ReclaimableBytes),
            ItemCount = subItems.Sum(subItem => subItem.ItemCount),
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            SubItems = subItems,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(
                PortableCategoryIds.SmartDiscoveredAppCaches,
                PortableCategoryKind.HeuristicAppCaches)
        };
    }

    private static PortableCategoryScanItem ScanRecycleBinAgedCategory(
        PortableCategoryDefinition category,
        RecycleBinAgedScanSnapshot agedSnapshot)
    {
        long reclaimableBytes = Math.Max(0L, agedSnapshot.AgedSizeBytes);
        long itemCount = Math.Max(0L, agedSnapshot.AgedItemCount);

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = category.Kind,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = reclaimableBytes > 0 || itemCount > 0,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, category.Kind)
        };
    }

    private static PortableCategoryScanItem ScanRecycleBinCategory(
        PortableCategoryDefinition category,
        RecycleBinInfo binInfo)
    {
        long reclaimableBytes = Math.Max(0L, binInfo.SizeBytes);
        long itemCount = Math.Max(0L, binInfo.ItemCount);

        return new PortableCategoryScanItem
        {
            Id = category.Id,
            Kind = category.Kind,
            TitleKey = category.TitleKey,
            DescriptionKey = category.DescriptionKey,
            CheckedByDefault = false,
            IsVisible = false,
            IsSelectable = reclaimableBytes > 0 || itemCount > 0,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, category.Kind)
        };
    }

    private RecycleBinAgedScanSnapshot InspectRecycleBinAgedSafely(string targetDrive)
    {
        if (!string.Equals(targetDrive, ScopedRecycleBinCleaner.RequiredSystemDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return EmptyRecycleBinAgedSnapshot;
        }

        try
        {
            return _recycleBinAgedInspector.InspectSystemDrive(targetDrive, AgedRecycleBinMinAge);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return EmptyRecycleBinAgedSnapshot;
        }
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
            TrustedConfig = categoryConfig,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, category.Kind)
        };
    }

    private PortableCleanResult ExecuteClean(
        CleanExecutionRequest request,
        IProgress<PortableCleanProgress>? progress,
        CancellationToken cancellationToken)
    {
        CleanContext context = CaptureCleanContext(
            request.ScanResult.TargetDrive,
            request.SelectedCategoryIds,
            request.SelectedSubItemIds);
        IReadOnlyList<PortableCategoryAuditEntry> outcomes = CleanCategories(
            request.ScanResult,
            context,
            progress,
            cancellationToken);
        DriveSpaceSnapshot updatedDriveSpace = _boundaries.SystemEnvironment.GetDriveSpace(request.ScanResult.TargetDrive);

        return BuildAndPersistCleanResult(request.ScanResult, context, updatedDriveSpace, outcomes);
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

            PortableCategoryAuditEntry outcome = CleanCategory(category, scanResult.TargetDrive, context, cancellationToken);
            outcomes.Add(outcome);
            completedSelected++;
            bytesFreedSoFar += outcome.BytesFreed;
        }

        progress?.Report(new PortableCleanProgress(completedSelected, totalSelected, string.Empty, bytesFreedSoFar));
        return outcomes;
    }

    private CleanContext CaptureCleanContext(
        string targetDrive,
        IReadOnlySet<string> selectedCategoryIds,
        IReadOnlySet<string>? selectedSubItemIds) =>
        new()
        {
            DriveSpaceBefore = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive),
            SystemVolumeRoot = PortableCatalogBuilder.TryResolveSystemVolumeRoot(
                _boundaries.FileSystem,
                _boundaries.SystemEnvironment,
                targetDrive),
            IsElevated = _boundaries.SystemEnvironment.IsElevated(),
            IsWindowsUpdateActive = _boundaries.SystemEnvironment.IsWindowsUpdateActive(),
            RunningProcesses = CaptureRunningProcessSet(),
            RunningExecutablePaths = CaptureNormalizedRunningExecutables(),
            SelectedCategoryIds = new HashSet<string>(selectedCategoryIds, StringComparer.OrdinalIgnoreCase),
            SelectedSubItemIds = selectedSubItemIds is null
                ? null
                : new HashSet<string>(selectedSubItemIds, StringComparer.OrdinalIgnoreCase)
        };

    private PortableCategoryAuditEntry CleanCategory(
        PortableCategoryScanItem category,
        string targetDrive,
        CleanContext context,
        CancellationToken cancellationToken) =>
        category.Kind switch
        {
            PortableCategoryKind.RecycleBin => CleanRecycleBinCategory(category.Id, targetDrive),
            PortableCategoryKind.RecycleBinAged => CleanRecycleBinAgedCategory(category.Id, targetDrive, cancellationToken),
            PortableCategoryKind.HeuristicAppCaches => CleanHeuristicAppCachesCategory(category, context, cancellationToken),
            PortableCategoryKind.WindowsOldCleanup => CleanWindowsOldCategory(category, targetDrive, context, cancellationToken),
            PortableCategoryKind.DismComponentCleanup => CleanDismComponentCategory(category, targetDrive, context, cancellationToken),
            PortableCategoryKind.EmptyRootOrphans => CleanEmptyRootOrphansCategory(category, targetDrive, context, cancellationToken),
            _ => CleanFileRulesCategory(category, context, cancellationToken)
        };

    private PortableCategoryAuditEntry CleanRecycleBinAgedCategory(
        string categoryId,
        string targetDrive,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(targetDrive, ScopedRecycleBinCleaner.RequiredSystemDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return CreateRecycleBinAgedFailure(
                categoryId,
                guardrailRejectedCount: 1,
                $"Aged Recycle Bin cleanup is restricted strictly to {ScopedRecycleBinCleaner.RequiredSystemDriveRoot}.");
        }

        try
        {
            RecycleBinAgedCleanOutcome outcome = _recycleBinAgedInspector.CleanAgedSystemDrive(
                targetDrive,
                AgedRecycleBinMinAge,
                cancellationToken);
            return BuildRecycleBinAgedOutcome(categoryId, outcome);
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException)
        {
            return CreateRecycleBinAgedFailure(
                categoryId,
                guardrailRejectedCount: ex is ArgumentException ? 1 : 0,
                $"Aged Recycle Bin cleanup failed: {ex.Message}");
        }
    }

    private static PortableCategoryAuditEntry CreateRecycleBinAgedFailure(
        string categoryId,
        int guardrailRejectedCount,
        string details) =>
        new()
        {
            CategoryId = categoryId,
            Status = PortableCategoryCleanStatus.Failed,
            BytesFreed = 0,
            DeletedCount = 0,
            LockedSkippedCount = 0,
            GuardrailRejectedCount = guardrailRejectedCount,
            Details = details
        };

    private static PortableCategoryAuditEntry BuildRecycleBinAgedOutcome(
        string categoryId,
        RecycleBinAgedCleanOutcome outcome)
    {
        long bytesFreed = Math.Max(0L, outcome.BytesFreed);
        int deletedCount = Math.Max(0, outcome.DeletedCount);
        int lockedSkippedCount = Math.Max(0, outcome.LockedSkippedCount);
        int guardrailRejectedCount = Math.Max(0, outcome.GuardrailRejectedCount);
        PortableCategoryCleanStatus status = DetermineCategoryCleanStatus(
            deletedCount,
            bytesFreed,
            lockedSkippedCount,
            guardrailRejectedCount);
        string details = status == PortableCategoryCleanStatus.SkippedNothingToClean
            ? $"No items older than {(int)AgedRecycleBinMinAge.TotalDays} days in {ScopedRecycleBinCleaner.RequiredSystemDriveRoot} Recycle Bin."
            : $"Cleaned {deletedCount} aged Recycle Bin item(s), skipped {lockedSkippedCount} locked, rejected {guardrailRejectedCount} by guardrails.";

        return new PortableCategoryAuditEntry
        {
            CategoryId = categoryId,
            Status = status,
            BytesFreed = bytesFreed,
            DeletedCount = deletedCount,
            LockedSkippedCount = lockedSkippedCount,
            GuardrailRejectedCount = guardrailRejectedCount,
            Details = details
        };
    }

    private PortableCategoryAuditEntry ExecuteEmptyRecycleBinFull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string targetDrive = TargetDrive;
        DriveSpaceSnapshot driveSpaceBefore = GetCurrentDriveSpace();
        PortableCategoryAuditEntry outcome = CleanRecycleBinCategory(PortableCategoryIds.RecycleBin, targetDrive);
        DriveSpaceSnapshot driveSpaceAfter = GetCurrentDriveSpace();

        PortableCleanAuditReport auditReport = BuildAuditReport(
            new AuditReportContext(
                MachineName,
                targetDrive,
                IsElevated,
                driveSpaceBefore.FreeBytes,
                driveSpaceAfter.FreeBytes),
            [outcome]);
        _ = _storageManager.TrySaveAuditReport(auditReport);

        return outcome;
    }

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
        CleanContext context,
        CancellationToken cancellationToken)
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

        if (string.Equals(category.Id, PortableCategoryIds.TempClusterLeaks, StringComparison.OrdinalIgnoreCase))
        {
            return CleanTempClusterLeaksCategory(category, context, cancellationToken);
        }

        string virtualPlanPath = Path.Combine(_storageManager.DataDirectory, $"portable-{category.Id}.plan.json");
        ApplyAuditReport audit = _planExecutor.Execute(category.Plan, category.TrustedConfig, virtualPlanPath);
        return MapApplyAuditToCategoryEntry(category.Id, audit);
    }

    private PortableCategoryAuditEntry CleanTempClusterLeaksCategory(
        PortableCategoryScanItem category,
        CleanContext context,
        CancellationToken cancellationToken)
    {
        TempClusterLiveFilterResult liveFilter = FilterLiveUnlockedTempClusterItems(
            category.Plan!.AgeDeleteItems,
            context.RunningExecutablePaths,
            cancellationToken);

        if (liveFilter.EligibleItems.Count == 0)
        {
            return BuildEmptyTempClusterAuditEntry(category.Id, liveFilter.LiveLockedSkippedCount);
        }

        return ExecuteFilteredTempClusterPlan(category, liveFilter);
    }

    private TempClusterLiveFilterResult FilterLiveUnlockedTempClusterItems(
        IReadOnlyList<AgeDeleteItem> plannedItems,
        IReadOnlyList<string> runningExecutablePaths,
        CancellationToken cancellationToken)
    {
        List<AgeDeleteItem> eligibleItems = new(plannedItems.Count);
        int liveLockedSkippedCount = 0;

        foreach (AgeDeleteItem deleteItem in plannedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDirectoryBlockedByRunningProcessOrLock(deleteItem.Path, runningExecutablePaths, cancellationToken))
            {
                liveLockedSkippedCount++;
                continue;
            }

            eligibleItems.Add(deleteItem);
        }

        return new TempClusterLiveFilterResult(eligibleItems, liveLockedSkippedCount);
    }

    private static PortableCategoryAuditEntry BuildEmptyTempClusterAuditEntry(
        string categoryId,
        int liveLockedSkippedCount) =>
        liveLockedSkippedCount > 0
            ? new PortableCategoryAuditEntry
            {
                CategoryId = categoryId,
                Status = PortableCategoryCleanStatus.CleanedWithLockedSkips,
                BytesFreed = 0,
                DeletedCount = 0,
                LockedSkippedCount = liveLockedSkippedCount,
                GuardrailRejectedCount = 0,
                Details = $"Skipped {liveLockedSkippedCount} active or locked temp cluster folder(s)."
            }
            : CreateSkippedAuditEntry(
                categoryId,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "No cleanable items in category.");

    private PortableCategoryAuditEntry ExecuteFilteredTempClusterPlan(
        PortableCategoryScanItem category,
        TempClusterLiveFilterResult liveFilter)
    {
        CleanupPlan filteredPlan = ClonePlanWithAgeDeleteItems(category.Plan!, liveFilter.EligibleItems);
        string virtualPlanPath = Path.Combine(_storageManager.DataDirectory, $"portable-{category.Id}.plan.json");
        ApplyAuditReport audit = _planExecutor.Execute(filteredPlan, category.TrustedConfig!, virtualPlanPath);
        int totalLockedSkipped = audit.LockedEntriesCount + liveFilter.LiveLockedSkippedCount;

        return new PortableCategoryAuditEntry
        {
            CategoryId = category.Id,
            Status = DetermineCategoryCleanStatus(audit.DeletedCount, audit.BytesFreed, totalLockedSkipped, audit.RejectedCount),
            BytesFreed = audit.BytesFreed,
            DeletedCount = audit.DeletedCount,
            LockedSkippedCount = totalLockedSkipped,
            GuardrailRejectedCount = audit.RejectedCount,
            Details = $"Deleted {audit.DeletedCount} item(s), skipped {totalLockedSkipped} locked, rejected {audit.RejectedCount} by guardrails."
        };
    }

    private PortableCategoryAuditEntry CleanHeuristicAppCachesCategory(
        PortableCategoryScanItem category,
        CleanContext context,
        CancellationToken cancellationToken)
    {
        List<PortableDiscoveredSubItem> chosenSubItems = SelectHeuristicSubItemsToClean(category, context);
        if (chosenSubItems.Count == 0)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "No discovered app caches selected to clean.");
        }

        HeuristicCleanAccumulator totals = new();
        foreach (PortableDiscoveredSubItem subItem in chosenSubItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CleanSingleHeuristicSubItem(subItem, context, totals, cancellationToken);
        }

        return BuildHeuristicCleanAuditEntry(category.Id, totals);
    }

    private static List<PortableDiscoveredSubItem> SelectHeuristicSubItemsToClean(
        PortableCategoryScanItem category,
        CleanContext context) =>
        context.SelectedSubItemIds is not null
            ? category.SubItems
                .Where(subItem => context.SelectedSubItemIds.Contains(subItem.Id))
                .ToList()
            : category.SubItems
                .Where(subItem => subItem.Confidence == HeuristicConfidence.High
                    && subItem.IsSelectable
                    && subItem.CheckedByDefault)
                .ToList();

    private void CleanSingleHeuristicSubItem(
        PortableDiscoveredSubItem subItem,
        CleanContext context,
        HeuristicCleanAccumulator totals,
        CancellationToken cancellationToken)
    {
        if (subItem.Confidence != HeuristicConfidence.High)
        {
            totals.GuardrailRejectedCount++;
            return;
        }

        if (subItem.Plan is null || subItem.TrustedConfig is null || subItem.Plan.AgeDeleteItems.Count == 0)
        {
            return;
        }

        if (FindMatchingProcesses(subItem.RequiredClosedProcesses, context.RunningProcesses).Count > 0
            || HasRunningExecutableInside(subItem.FullPath, context.RunningExecutablePaths))
        {
            totals.BlockedByProcessSubItems++;
            totals.LockedSkippedCount++;
            return;
        }

        IReadOnlyList<string> sampleFiles = CollectLiveLockSampleFiles(subItem.FullPath, cancellationToken);
        if (sampleFiles.Count > 0
            && _v3Boundaries.FileLockInspector
                .InspectFiles(sampleFiles, LiveLockInspectionTimeout)
                .IsLockedByActiveProcess)
        {
            totals.FileLockedSubItems++;
            totals.LockedSkippedCount++;
            return;
        }

        string virtualPlanPath = Path.Combine(_storageManager.DataDirectory, $"portable-{subItem.Id}.plan.json");
        ApplyAuditReport audit = _planExecutor.Execute(subItem.Plan, subItem.TrustedConfig, virtualPlanPath);
        totals.RecordAudit(audit);
    }

    private static PortableCategoryAuditEntry BuildHeuristicCleanAuditEntry(
        string categoryId,
        HeuristicCleanAccumulator totals) =>
        new()
        {
            CategoryId = categoryId,
            Status = ResolveHeuristicCleanStatus(totals),
            BytesFreed = totals.BytesFreed,
            DeletedCount = totals.DeletedCount,
            LockedSkippedCount = totals.LockedSkippedCount,
            GuardrailRejectedCount = totals.GuardrailRejectedCount,
            Details = $"Deleted {totals.DeletedCount} item(s), skipped {totals.LockedSkippedCount} locked/active, rejected {totals.GuardrailRejectedCount} by guardrails."
        };

    private static PortableCategoryCleanStatus ResolveHeuristicCleanStatus(HeuristicCleanAccumulator totals)
    {
        if (totals.DeletedCount > 0 || totals.BytesFreed > 0)
        {
            return totals.LockedSkippedCount > 0
                ? PortableCategoryCleanStatus.CleanedWithLockedSkips
                : PortableCategoryCleanStatus.Cleaned;
        }

        if (totals.BlockedByProcessSubItems > 0 && totals.FileLockedSubItems == 0)
        {
            return PortableCategoryCleanStatus.SkippedBlockedByProcess;
        }

        if (totals.LockedSkippedCount > 0)
        {
            return PortableCategoryCleanStatus.CleanedWithLockedSkips;
        }

        return totals.GuardrailRejectedCount > 0
            ? PortableCategoryCleanStatus.Failed
            : PortableCategoryCleanStatus.SkippedNothingToClean;
    }

    private PortableCategoryAuditEntry CleanWindowsOldCategory(
        PortableCategoryScanItem category,
        string targetDrive,
        CleanContext context,
        CancellationToken cancellationToken)
    {
        if (!context.IsElevated)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedRequiresElevation,
                "Removing Windows.old requires Administrator privileges.");
        }

        string? rawTargetPath = category.TargetPaths.Count > 0
            ? category.TargetPaths[0]
            : CombineIfBasePresent(context.SystemVolumeRoot, WindowsOldFolderName);

        WindowsOldVerification verification = VerifyWindowsOldTarget(rawTargetPath, targetDrive, context.SystemVolumeRoot);
        if (verification.Status == WindowsOldTargetStatus.Missing)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "Windows.old does not exist.");
        }

        if (verification.Status != WindowsOldTargetStatus.Valid || verification.CanonicalPath is null)
        {
            return new PortableCategoryAuditEntry
            {
                CategoryId = category.Id,
                Status = PortableCategoryCleanStatus.Failed,
                BytesFreed = 0,
                DeletedCount = 0,
                LockedSkippedCount = 0,
                GuardrailRejectedCount = 1,
                Details = verification.RejectionReason
            };
        }

        return ExecuteNativeWindowsOldCleanup(category, targetDrive, verification.CanonicalPath, cancellationToken);
    }

    private PortableCategoryAuditEntry ExecuteNativeWindowsOldCleanup(
        PortableCategoryScanItem category,
        string targetDrive,
        string verifiedWindowsOldPath,
        CancellationToken cancellationToken)
    {
        long freeBefore = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive).FreeBytes;

        PortableCategoryAuditEntry? regFailure = RunNativeCommandOrFailureEntry(
            category.Id,
            new NativeCommandStepSpec(
                "reg.exe",
                $"add \"{WindowsOldRegistryKey}\" /v StateFlags0099 /t REG_DWORD /d 2 /f",
                RegAddCommandTimeout,
                "Failed to configure native Windows.old cleanup"),
            cancellationToken);
        if (regFailure is not null)
        {
            return regFailure;
        }

        try
        {
            PortableCategoryAuditEntry? cleanMgrFailure = RunNativeCommandOrFailureEntry(
                category.Id,
                new NativeCommandStepSpec(
                    "cleanmgr.exe",
                    "/sagerun:99",
                    NativeCleanupCommandTimeout,
                    "Native Windows Disk Cleanup failed for Windows.old"),
                cancellationToken);
            if (cleanMgrFailure is not null)
            {
                return cleanMgrFailure;
            }
        }
        finally
        {
            CleanupWindowsOldRegistryStateFlag();
        }

        long bytesFreed = ComputeWindowsOldBytesFreed(targetDrive, freeBefore, verifiedWindowsOldPath, category.ReclaimableBytes);
        return CreateNativeCommandSuccessEntry(category.Id, bytesFreed, "Executed native Windows Disk Cleanup for Windows.old.");
    }

    private void CleanupWindowsOldRegistryStateFlag()
    {
        try
        {
            // Best-effort registry rollback inside finally must not throw and mask cleanup results or cancellation.
            _ = _v3Boundaries.ActionRunner.RunCommand(
                "reg.exe",
                $"delete \"{WindowsOldRegistryKey}\" /v StateFlags0099 /f",
                RegAddCommandTimeout,
                CancellationToken.None);
        }
        catch (Exception)
        {
        }
    }

    private PortableCategoryAuditEntry? RunNativeCommandOrFailureEntry(
        string categoryId,
        NativeCommandStepSpec stepSpec,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ToolCommandExecutionOutcome outcome = _v3Boundaries.ActionRunner.RunCommand(
            stepSpec.Executable,
            stepSpec.Arguments,
            stepSpec.Timeout,
            cancellationToken);
        return outcome.FailedToStart || outcome.ExitCode != 0
            ? CreateSkippedAuditEntry(
                categoryId,
                PortableCategoryCleanStatus.Failed,
                $"{stepSpec.FailurePrefix}: {FormatCommandFailure(outcome)}")
            : null;
    }

    private long ComputeWindowsOldBytesFreed(
        string targetDrive,
        long freeBefore,
        string verifiedWindowsOldPath,
        long fallbackReclaimableBytes)
    {
        long freeAfter = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive).FreeBytes;
        if (freeAfter > freeBefore)
        {
            return freeAfter - freeBefore;
        }

        return !_boundaries.FileSystem.TryGetRawAttributes(verifiedWindowsOldPath, out _)
            ? Math.Max(0L, fallbackReclaimableBytes)
            : 0L;
    }

    private static PortableCategoryAuditEntry CreateNativeCommandSuccessEntry(
        string categoryId,
        long bytesFreed,
        string details) =>
        new()
        {
            CategoryId = categoryId,
            Status = PortableCategoryCleanStatus.Cleaned,
            BytesFreed = bytesFreed,
            DeletedCount = 1,
            LockedSkippedCount = 0,
            GuardrailRejectedCount = 0,
            Details = details
        };

    private PortableCategoryAuditEntry CleanDismComponentCategory(
        PortableCategoryScanItem category,
        string targetDrive,
        CleanContext context,
        CancellationToken cancellationToken)
    {
        if (!context.IsElevated)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedRequiresElevation,
                "DISM component cleanup requires Administrator privileges.");
        }

        if (context.IsWindowsUpdateActive)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedWindowsUpdateActive,
                "Windows Update is active; DISM component cleanup skipped safely.");
        }

        long freeBefore = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive).FreeBytes;
        PortableCategoryAuditEntry? dismFailure = RunNativeCommandOrFailureEntry(
            category.Id,
            new NativeCommandStepSpec(
                "dism.exe",
                "/Online /Cleanup-Image /StartComponentCleanup",
                NativeCleanupCommandTimeout,
                "DISM component cleanup failed"),
            cancellationToken);
        if (dismFailure is not null)
        {
            return dismFailure;
        }

        long freeAfter = _boundaries.SystemEnvironment.GetDriveSpace(targetDrive).FreeBytes;
        long bytesFreed = Math.Max(0L, freeAfter - freeBefore);
        return CreateNativeCommandSuccessEntry(category.Id, bytesFreed, "Executed native DISM /StartComponentCleanup.");
    }

    private PortableCategoryAuditEntry CleanEmptyRootOrphansCategory(
        PortableCategoryScanItem category,
        string targetDrive,
        CleanContext context,
        CancellationToken cancellationToken)
    {
        if (category.TargetPaths.Count == 0)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.SkippedNothingToClean,
                "No empty root orphan folders to clean.");
        }

        if (context.SystemVolumeRoot is null)
        {
            return CreateSkippedAuditEntry(
                category.Id,
                PortableCategoryCleanStatus.Failed,
                "System volume root could not be verified.");
        }

        string normalizedVolumeRoot = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _boundaries.FileSystem.NormalizeLongPath(context.SystemVolumeRoot));
        EmptyRootTargetContext targetContext = new(
            targetDrive,
            normalizedVolumeRoot,
            ResolveCanonicalDirectoryOrFallback(normalizedVolumeRoot));
        EmptyRootCleanCounters counters = ExecuteEmptyRootOrphanDeletions(
            category.TargetPaths,
            targetContext,
            cancellationToken);

        return new PortableCategoryAuditEntry
        {
            CategoryId = category.Id,
            Status = DetermineCategoryCleanStatus(
                counters.DeletedCount,
                bytesFreed: 0L,
                counters.LockedSkippedCount,
                counters.GuardrailRejectedCount),
            BytesFreed = 0,
            DeletedCount = counters.DeletedCount,
            LockedSkippedCount = counters.LockedSkippedCount,
            GuardrailRejectedCount = counters.GuardrailRejectedCount,
            Details = $"Deleted {counters.DeletedCount} empty root folder(s), skipped {counters.LockedSkippedCount} locked, rejected {counters.GuardrailRejectedCount} by guardrails."
        };
    }

    private EmptyRootCleanCounters ExecuteEmptyRootOrphanDeletions(
        IReadOnlyList<string> targetPaths,
        EmptyRootTargetContext targetContext,
        CancellationToken cancellationToken)
    {
        EmptyRootCleanCounters counters = new();
        foreach (string rawTargetPath in targetPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            counters.Record(TryDeleteSingleEmptyRootOrphan(rawTargetPath, targetContext));
        }

        return counters;
    }

    private EmptyRootDeleteOutcome TryDeleteSingleEmptyRootOrphan(
        string rawTargetPath,
        EmptyRootTargetContext targetContext)
    {
        EmptyRootCandidate? candidate = TryParseEmptyRootCandidate(rawTargetPath, targetContext);
        if (candidate is null)
        {
            return EmptyRootDeleteOutcome.RejectedByGuardrail;
        }

        if (!_boundaries.FileSystem.TryGetRawAttributes(candidate.NormalizedPath, out int rawAttributes))
        {
            return EmptyRootDeleteOutcome.Vanished;
        }

        if (!IsDeletableRootOrphanAttributes(rawAttributes)
            || _catalogBuilder.HasReparseOrCloudAncestor(candidate.NormalizedPath))
        {
            return EmptyRootDeleteOutcome.RejectedByGuardrail;
        }

        if (!_boundaries.FileSystem.TryResolveFinalPath(candidate.NormalizedPath, out string rawCanonicalPath, out int win32Error))
        {
            return win32Error is NativePathMethods.ErrorFileNotFound or NativePathMethods.ErrorPathNotFound
                ? EmptyRootDeleteOutcome.Vanished
                : EmptyRootDeleteOutcome.RejectedByGuardrail;
        }

        string canonicalPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rawCanonicalPath);
        if (!IsVerifiedDirectChildOfCanonicalVolumeRoot(canonicalPath, targetContext.CanonicalVolumeRoot, candidate.DirectoryName))
        {
            return EmptyRootDeleteOutcome.RejectedByGuardrail;
        }

        return VerifyEmptyAndRemoveDirectory(canonicalPath);
    }

    private EmptyRootDeleteOutcome VerifyEmptyAndRemoveDirectory(string canonicalPath)
    {
        try
        {
            using IEnumerator<DirectoryEntrySnapshot> enumerator = _boundaries.FileSystem
                .EnumerateAllEntriesForAudit(canonicalPath)
                .GetEnumerator();
            if (enumerator.MoveNext())
            {
                return EmptyRootDeleteOutcome.RejectedByGuardrail;
            }
        }
        catch (DirectoryNotFoundException)
        {
            return EmptyRootDeleteOutcome.Vanished;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return EmptyRootDeleteOutcome.Locked;
        }

        try
        {
            // Non-recursive Win32 RemoveDirectory atomically fails if a file raced in after the audit check.
            _boundaries.FileSystem.DeleteEmptyDirectory(canonicalPath);
            return EmptyRootDeleteOutcome.Deleted;
        }
        catch (DirectoryNotFoundException)
        {
            return EmptyRootDeleteOutcome.Vanished;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return EmptyRootDeleteOutcome.Locked;
        }
    }

    private HibernationDisableResult ExecuteDisableHibernation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_boundaries.SystemEnvironment.IsElevated())
        {
            return CreateHibernationFailure("Administrator mode is required to disable hibernation.");
        }

        long measuredBytes = MeasureHibernationFileBytes(TargetDrive);
        cancellationToken.ThrowIfCancellationRequested();
        ToolCommandExecutionOutcome outcome = _v3Boundaries.ActionRunner.RunCommand(
            "powercfg.exe",
            "-h off",
            PowerCfgCommandTimeout,
            cancellationToken);

        return !outcome.FailedToStart && outcome.ExitCode == 0
            ? CreateHibernationSuccess(measuredBytes, "Windows hibernation was disabled via powercfg.exe -h off.")
            : CreateHibernationFailure($"Failed to disable Windows hibernation: {FormatCommandFailure(outcome)}");
    }

    private HibernationDisableResult ExecuteEnableHibernation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_boundaries.SystemEnvironment.IsElevated())
        {
            return CreateHibernationFailure("Administrator mode is required to enable hibernation.");
        }

        ToolCommandExecutionOutcome outcome = _v3Boundaries.ActionRunner.RunCommand(
            "powercfg.exe",
            "-h on",
            PowerCfgCommandTimeout,
            cancellationToken);

        return !outcome.FailedToStart && outcome.ExitCode == 0
            ? CreateHibernationSuccess(0L, "Windows hibernation was re-enabled via powercfg.exe -h on.")
            : CreateHibernationFailure($"Failed to enable Windows hibernation: {FormatCommandFailure(outcome)}");
    }

    private HibernationDisableResult CreateHibernationSuccess(long estimatedBytesFreed, string details) =>
        new()
        {
            Succeeded = true,
            EstimatedBytesFreed = estimatedBytesFreed,
            UpdatedDriveSpace = GetCurrentDriveSpace(),
            Details = details
        };

    private HibernationDisableResult CreateHibernationFailure(string details) =>
        new()
        {
            Succeeded = false,
            EstimatedBytesFreed = 0L,
            UpdatedDriveSpace = GetCurrentDriveSpace(),
            Details = details
        };

    private long MeasureHibernationFileBytes(string targetDrive) =>
        MeasureHibernationFileBytesForVolume(PortableCatalogBuilder.TryResolveSystemVolumeRoot(
            _boundaries.FileSystem,
            _boundaries.SystemEnvironment,
            targetDrive));

    private long MeasureHibernationFileBytesForVolume(string? systemVolumeRoot)
    {
        if (systemVolumeRoot is null)
        {
            return 0L;
        }

        string hiberfilPath = Path.Combine(systemVolumeRoot, HibernationFileName);
        if (_boundaries.FileSystem.TryGetRawAttributes(hiberfilPath, out int rawAttributes)
            && (FileAttributeFlags.IsDirectory(rawAttributes)
                || FileAttributeFlags.IsReparsePoint(rawAttributes)
                || FileAttributeFlags.IsCloudPlaceholder(rawAttributes)))
        {
            return 0L;
        }

        return _boundaries.FileSystem.TryGetFileMetadata(hiberfilPath, out long sizeBytes, out _)
            ? Math.Max(0L, sizeBytes)
            : 0L;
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
        PortableCleanAuditReport auditReport = BuildAuditReport(
            new AuditReportContext(
                scanResult.MachineName,
                scanResult.TargetDrive,
                context.IsElevated,
                context.DriveSpaceBefore.FreeBytes,
                updatedDriveSpace.FreeBytes),
            outcomes);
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

    private PortableCleanAuditReport BuildAuditReport(
        AuditReportContext auditContext,
        IReadOnlyList<PortableCategoryAuditEntry> outcomes) =>
        new()
        {
            SchemaVersion = SupportedAuditSchemaVersion,
            CleanedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = auditContext.MachineName,
            TargetDrive = auditContext.TargetDrive,
            WasElevated = auditContext.WasElevated,
            TotalBytesFreed = outcomes.Sum(entry => entry.BytesFreed),
            FreeSpaceBeforeBytes = auditContext.FreeSpaceBeforeBytes,
            FreeSpaceAfterBytes = auditContext.FreeSpaceAfterBytes,
            TotalDeletedCount = outcomes.Sum(entry => entry.DeletedCount),
            TotalLockedSkippedCount = outcomes.Sum(entry => entry.LockedSkippedCount),
            TotalGuardrailRejectedCount = outcomes.Sum(entry => entry.GuardrailRejectedCount),
            CategoryOutcomes = outcomes
        };

    private HashSet<string> CaptureRunningProcessSet()
    {
        HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);
        foreach (string rawName in _boundaries.ProcessInspector.GetRunningProcessNames())
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            string trimmed = rawName.Trim();
            running.Add(trimmed);
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
            {
                running.Add(trimmed[..^4]);
            }
        }

        return running;
    }

    private IReadOnlyList<string> CaptureNormalizedRunningExecutables()
    {
        List<string> normalizedPaths = [];
        foreach (string rawExePath in _v3Boundaries.ProcessExecutableInspector.GetRunningProcessExecutablePaths())
        {
            if (PathNormalization.HasValidDriveRootPrefix(rawExePath))
            {
                string longPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                    _boundaries.FileSystem.NormalizeLongPath(rawExePath));
                normalizedPaths.Add(longPath);
            }
        }

        return normalizedPaths;
    }

    private static PortableScanResult BuildScanResult(
        ScanContext context,
        IReadOnlyList<PortableCategoryScanItem> scannedItems,
        ScanIntelligenceResult intelligence) =>
        new()
        {
            ScannedAtUtc = context.ScannedAtUtc,
            MachineName = context.MachineName,
            TargetDrive = context.TargetDrive,
            IsElevated = context.IsElevated,
            IsWindowsUpdateActive = context.IsWindowsUpdateActive,
            DriveSpace = context.DriveSpace,
            Categories = scannedItems,
            TotalReclaimableBytes = ComputeTotalReclaimableBytes(scannedItems),
            SafeDefaultReclaimableBytes = ComputeSafeDefaultReclaimableBytes(scannedItems),
            SpaceInsights = intelligence.SpaceInsights,
            HealthDiagnostics = intelligence.HealthDiagnostics,
            DevRelocation = intelligence.DevRelocation,
            RecycleBinDetails = BuildRecycleBinDetails(context.RecycleBinInfo, context.RecycleBinAged),
            IsHibernationEnabled = context.HibernationFileBytes > 0,
            HibernationFileBytes = context.HibernationFileBytes
        };

    private static RecycleBinDetailsSnapshot BuildRecycleBinDetails(
        RecycleBinInfo binInfo,
        RecycleBinAgedScanSnapshot agedSnapshot) =>
        new()
        {
            TotalSizeBytes = Math.Max(0L, binInfo.SizeBytes),
            TotalItemCount = Math.Max(0L, binInfo.ItemCount),
            AgedSizeBytes = Math.Max(0L, agedSnapshot.AgedSizeBytes),
            AgedItemCount = Math.Max(0L, agedSnapshot.AgedItemCount),
            RecentOriginalFileNames = agedSnapshot.RecentOriginalFileNames
        };

    private static long ComputeTotalReclaimableBytes(IReadOnlyList<PortableCategoryScanItem> scannedItems)
    {
        long nonRecycleBinTotal = 0;
        long maxRecycleBinBytes = 0;

        foreach (PortableCategoryScanItem category in scannedItems)
        {
            if (category.Kind is PortableCategoryKind.RecycleBin or PortableCategoryKind.RecycleBinAged)
            {
                maxRecycleBinBytes = Math.Max(maxRecycleBinBytes, category.ReclaimableBytes);
            }
            else
            {
                nonRecycleBinTotal += category.ReclaimableBytes;
            }
        }

        return nonRecycleBinTotal + maxRecycleBinBytes;
    }

    private static long ComputeSafeDefaultReclaimableBytes(IReadOnlyList<PortableCategoryScanItem> scannedItems)
    {
        long total = 0;
        foreach (PortableCategoryScanItem category in scannedItems)
        {
            if (category.Kind == PortableCategoryKind.HeuristicAppCaches)
            {
                total += category.SubItems
                    .Where(subItem => subItem.Confidence == HeuristicConfidence.High
                        && subItem.IsSelectable
                        && subItem.CheckedByDefault)
                    .Sum(subItem => subItem.ReclaimableBytes);
            }
            else if (category.IsSelectable && category.CheckedByDefault)
            {
                total += category.ReclaimableBytes;
            }
        }

        return total;
    }

    private static bool IsSmartCleanSafeCategory(string categoryId, PortableCategoryKind kind) =>
        kind switch
        {
            PortableCategoryKind.HeuristicAppCaches => true,
            PortableCategoryKind.FileRules => !string.Equals(
                categoryId,
                PortableCategoryIds.DevCaches,
                StringComparison.OrdinalIgnoreCase),
            _ => false
        };

    private HashSet<string> CollectTempFilesPlannedPaths(IReadOnlyList<PortableCategoryScanItem> scannedItems)
    {
        HashSet<string> plannedPaths = new(StringComparer.OrdinalIgnoreCase);
        PortableCategoryScanItem? tempFilesCategory = scannedItems.FirstOrDefault(category =>
            string.Equals(category.Id, PortableCategoryIds.TempFiles, StringComparison.OrdinalIgnoreCase));
        if (tempFilesCategory?.Plan is null)
        {
            return plannedPaths;
        }

        foreach (AgeDeleteItem deleteItem in tempFilesCategory.Plan.AgeDeleteItems)
        {
            if (!string.IsNullOrWhiteSpace(deleteItem.Path))
            {
                plannedPaths.Add(NormalizePathForComparison(deleteItem.Path));
            }
        }

        return plannedPaths;
    }

    private string NormalizePathForComparison(string path) =>
        PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(_boundaries.FileSystem.NormalizeLongPath(path));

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
            TrustedConfig = null,
            IsSmartCleanSafe = IsSmartCleanSafeCategory(category.Id, category.Kind)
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

    private static PortableCategoryCleanStatus DetermineFileCategoryCleanStatus(ApplyAuditReport audit) =>
        DetermineCategoryCleanStatus(audit.DeletedCount, audit.BytesFreed, audit.LockedEntriesCount, audit.RejectedCount);

    private static PortableCategoryCleanStatus DetermineCategoryCleanStatus(
        int deletedCount,
        long bytesFreed,
        int lockedSkippedCount,
        int guardrailRejectedCount)
    {
        if (lockedSkippedCount > 0)
        {
            return PortableCategoryCleanStatus.CleanedWithLockedSkips;
        }

        if (deletedCount > 0 || bytesFreed > 0)
        {
            return PortableCategoryCleanStatus.Cleaned;
        }

        if (guardrailRejectedCount > 0)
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
        || string.Equals(category.Id, PortableCategoryIds.WindowsOld, StringComparison.OrdinalIgnoreCase)
        || string.Equals(category.Id, PortableCategoryIds.DismWinSxS, StringComparison.OrdinalIgnoreCase)
        || category.BlockReason == PortableCategoryBlockReason.RequiresElevation;

    private static bool CategoryRequiresWindowsUpdateIdle(PortableCategoryScanItem category) =>
        string.Equals(category.Id, PortableCategoryIds.WindowsUpdateCache, StringComparison.OrdinalIgnoreCase)
        || string.Equals(category.Id, PortableCategoryIds.DismWinSxS, StringComparison.OrdinalIgnoreCase)
        || category.BlockReason == PortableCategoryBlockReason.WindowsUpdateActive;

    private static void ValidateV3Boundaries(PortableEngineV3Boundaries boundaries)
    {
        ArgumentNullException.ThrowIfNull(boundaries.FileLockInspector);
        ArgumentNullException.ThrowIfNull(boundaries.ProcessExecutableInspector);
        ArgumentNullException.ThrowIfNull(boundaries.StorageDriveInspector);
        ArgumentNullException.ThrowIfNull(boundaries.UserEnvironment);
        ArgumentNullException.ThrowIfNull(boundaries.ActionRunner);
        ArgumentNullException.ThrowIfNull(boundaries.FileVersionInspector);
    }

    private DirectoryMeasurement MeasureDirectoryReadOnly(
        string rootDirectory,
        CancellationToken cancellationToken)
    {
        DirectoryMeasurementAccumulator accumulator = new();
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0 && accumulator.VisitedEntries < MaxWindowsOldMeasuredEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AccumulateMeasuredDirectoryEntries(pendingDirectories.Pop(), pendingDirectories, accumulator);
        }

        return accumulator.ToMeasurement();
    }

    private void AccumulateMeasuredDirectoryEntries(
        string currentDirectory,
        Stack<string> pendingDirectories,
        DirectoryMeasurementAccumulator accumulator)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _boundaries.FileSystem.EnumerateEntriesSkippingReparse(currentDirectory))
            {
                if (accumulator.VisitedEntries >= MaxWindowsOldMeasuredEntries)
                {
                    break;
                }

                accumulator.RecordEntry(entry, pendingDirectories);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Read-only measurement skips inaccessible subdirectories without aborting the scan.
        }
    }

    private List<string> DiscoverConfirmedEmptyRootOrphans(
        string systemVolumeRoot,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<DirectoryEntrySnapshot> rootEntries;
        try
        {
            rootEntries = _boundaries.FileSystem
                .EnumerateEntriesSkippingReparse(systemVolumeRoot)
                .OrderBy(entry => entry.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }

        List<string> emptyDirs = [];
        foreach (DirectoryEntrySnapshot entry in rootEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.IsDirectory
                || !IsDeletableRootOrphanAttributes(entry.RawAttributes)
                || IsProtectedRootOrphanName(entry.Name))
            {
                continue;
            }

            if (IsConfirmedEmptyDirectory(entry.FullPath))
            {
                emptyDirs.Add(PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(entry.FullPath));
            }
        }

        return emptyDirs;
    }

    private bool IsConfirmedEmptyDirectory(string directoryPath)
    {
        try
        {
            using IEnumerator<DirectoryEntrySnapshot> enumerator = _boundaries.FileSystem
                .EnumerateAllEntriesForAudit(directoryPath)
                .GetEnumerator();
            return !enumerator.MoveNext();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private bool IsDirectoryBlockedByRunningProcessOrLock(
        string directoryPath,
        IReadOnlyList<string> runningExecutablePaths,
        CancellationToken cancellationToken)
    {
        if (HasRunningExecutableInside(directoryPath, runningExecutablePaths))
        {
            return true;
        }

        IReadOnlyList<string> sampleFiles = CollectLiveLockSampleFiles(directoryPath, cancellationToken);
        return sampleFiles.Count > 0
            && _v3Boundaries.FileLockInspector
                .InspectFiles(sampleFiles, LiveLockInspectionTimeout)
                .IsLockedByActiveProcess;
    }

    private IReadOnlyList<string> CollectLiveLockSampleFiles(
        string rootDirectory,
        CancellationToken cancellationToken)
    {
        LiveLockSampleCollector collector = new();
        Queue<string> pendingDirectories = new();
        pendingDirectories.Enqueue(rootDirectory);

        int visitedDirectories = 0;
        while (pendingDirectories.Count > 0
            && !collector.IsPriorityBatchFull
            && visitedDirectories < MaxLiveLockVisitedDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            visitedDirectories++;
            CollectDirectoryLockSamples(pendingDirectories.Dequeue(), pendingDirectories, collector);
        }

        return collector.BuildMergedSamples();
    }

    private void CollectDirectoryLockSamples(
        string directoryPath,
        Queue<string> pendingDirectories,
        LiveLockSampleCollector collector)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _boundaries.FileSystem.EnumerateAllEntriesForAudit(directoryPath))
            {
                collector.RecordEntry(entry, pendingDirectories);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Let PlanExecutor handle inaccessible or vanished targets directly during execution.
        }
    }

    private WindowsOldVerification VerifyWindowsOldTarget(
        string? rawTargetPath,
        string targetDrive,
        string? systemVolumeRoot)
    {
        WindowsOldSyntaxValidation syntax = ValidateWindowsOldPathSyntax(rawTargetPath, targetDrive, systemVolumeRoot);
        return syntax.Failure ?? VerifyWindowsOldLiveTarget(syntax.NormalizedPath!);
    }

    private WindowsOldSyntaxValidation ValidateWindowsOldPathSyntax(
        string? rawTargetPath,
        string targetDrive,
        string? systemVolumeRoot)
    {
        string? normalizedPath = _catalogBuilder.TryNormalizeTargetDriveSubpath(rawTargetPath, targetDrive);
        if (normalizedPath is null)
        {
            return new WindowsOldSyntaxValidation(
                null,
                new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, "Windows.old target path is invalid or outside target drive."));
        }

        string folderName = Path.GetFileName(normalizedPath).TrimEnd('.', ' ');
        if (!string.Equals(folderName, WindowsOldFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return new WindowsOldSyntaxValidation(
                null,
                new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, "Target path is not Windows.old."));
        }

        if (systemVolumeRoot is not null && !IsDirectChildOfDirectory(normalizedPath, systemVolumeRoot))
        {
            return new WindowsOldSyntaxValidation(
                null,
                new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, "Windows.old is not directly under system volume root."));
        }

        return new WindowsOldSyntaxValidation(normalizedPath, null);
    }

    private WindowsOldVerification VerifyWindowsOldLiveTarget(string normalizedPath)
    {
        if (!_boundaries.FileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes))
        {
            return new WindowsOldVerification(WindowsOldTargetStatus.Missing, null, string.Empty);
        }

        if (!IsSafeDirectoryAttributes(rawAttributes) || _catalogBuilder.HasReparseOrCloudAncestor(normalizedPath))
        {
            return new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, "Windows.old failed reparse/cloud safety verification.");
        }

        if (!_boundaries.FileSystem.TryResolveFinalPath(normalizedPath, out string rawCanonicalPath, out int win32Error))
        {
            return win32Error is NativePathMethods.ErrorFileNotFound or NativePathMethods.ErrorPathNotFound
                ? new WindowsOldVerification(WindowsOldTargetStatus.Missing, null, string.Empty)
                : new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, $"Windows.old failed canonical verification (Win32 error {win32Error}).");
        }

        string canonicalPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rawCanonicalPath);
        return string.Equals(canonicalPath, normalizedPath, StringComparison.OrdinalIgnoreCase)
            ? new WindowsOldVerification(WindowsOldTargetStatus.Valid, canonicalPath, string.Empty)
            : new WindowsOldVerification(WindowsOldTargetStatus.Invalid, null, "Windows.old canonical path diverged.");
    }

    private bool IsDirectChildOfDirectory(string normalizedPath, string rawParentDirectory)
    {
        string normalizedParent = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _boundaries.FileSystem.NormalizeLongPath(rawParentDirectory));
        string? actualParent = Path.GetDirectoryName(normalizedPath);
        return !string.IsNullOrWhiteSpace(actualParent)
            && string.Equals(
                PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(actualParent),
                normalizedParent,
                StringComparison.OrdinalIgnoreCase);
    }

    private EmptyRootCandidate? TryParseEmptyRootCandidate(
        string rawTargetPath,
        EmptyRootTargetContext targetContext)
    {
        string? candidate = _catalogBuilder.TryNormalizeTargetDriveSubpath(rawTargetPath, targetContext.TargetDrive);
        if (candidate is null)
        {
            return null;
        }

        string? parentPath = Path.GetDirectoryName(candidate);
        string trimmedName = Path.GetFileName(candidate).TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(parentPath)
            || !string.Equals(
                PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(parentPath),
                targetContext.NormalizedVolumeRoot,
                StringComparison.OrdinalIgnoreCase)
            || trimmedName.Length == 0
            || IsProtectedRootOrphanName(trimmedName))
        {
            return null;
        }

        return new EmptyRootCandidate(candidate, trimmedName);
    }

    private static bool IsVerifiedDirectChildOfCanonicalVolumeRoot(
        string canonicalPath,
        string canonicalVolumeRoot,
        string expectedDirectoryName)
    {
        string? canonicalParent = Path.GetDirectoryName(canonicalPath);
        if (string.IsNullOrWhiteSpace(canonicalParent)
            || !string.Equals(
                PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(canonicalParent),
                canonicalVolumeRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string canonicalName = Path.GetFileName(canonicalPath).TrimEnd('.', ' ');
        return canonicalName.Length > 0
            && !IsProtectedRootOrphanName(canonicalName)
            && string.Equals(canonicalName, expectedDirectoryName, StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveCanonicalDirectoryOrFallback(string normalizedDirectory) =>
        _boundaries.FileSystem.TryResolveFinalPath(normalizedDirectory, out string finalPath, out _)
            ? PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(finalPath)
            : normalizedDirectory;

    private static List<ResolvedAgeDeleteRule> BuildTempClusterAllowRules(IReadOnlyList<string> allowedRoots)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<ResolvedAgeDeleteRule> rules = new(allowedRoots.Count);
        foreach (string root in allowedRoots)
        {
            if (!string.IsNullOrWhiteSpace(root) && seenRoots.Add(root))
            {
                rules.Add(new ResolvedAgeDeleteRule
                {
                    Id = $"temp-cluster-root-{seenRoots.Count}",
                    Tier = RuleTier.Safe,
                    ResolvedRoot = root,
                    TargetKind = TargetEntryKind.Directory,
                    EmptyOnly = false,
                    GlobPatterns = [],
                    MinAgeHours = TempClusterLeakDetector.DefaultClusterMinAgeHours
                });
            }
        }

        return rules;
    }

    private static CleanupPlan ClonePlanWithAgeDeleteItems(
        CleanupPlan sourcePlan,
        IReadOnlyList<AgeDeleteItem> items) =>
        new()
        {
            SchemaVersion = sourcePlan.SchemaVersion,
            GeneratedAtUtc = sourcePlan.GeneratedAtUtc,
            MachineName = sourcePlan.MachineName,
            ProfileName = sourcePlan.ProfileName,
            DevCacheRoot = sourcePlan.DevCacheRoot,
            TargetDrive = sourcePlan.TargetDrive,
            Tier = sourcePlan.Tier,
            AgeDeleteItems = items,
            ToolCommandItems = sourcePlan.ToolCommandItems,
            ReportOnlyItems = sourcePlan.ReportOnlyItems,
            WslManualSteps = sourcePlan.WslManualSteps,
            SkippedCandidates = sourcePlan.SkippedCandidates
        };

    private static bool HasRunningExecutableInside(string directoryPath, IReadOnlyList<string> runningExecutablePaths)
    {
        foreach (string executablePath in runningExecutablePaths)
        {
            if (PathNormalization.IsEqualOrDescendantOf(executablePath, directoryPath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedRootOrphanName(string directoryName)
    {
        string normalizedName = directoryName.TrimEnd('.', ' ');
        return HardProtectedPaths.StandardWindowsRootDirectoryNames.Contains(normalizedName)
            || AdditionalProtectedRootOrphanNames.Contains(normalizedName);
    }

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool IsDeletableRootOrphanAttributes(int rawAttributes) =>
        IsSafeDirectoryAttributes(rawAttributes)
        && (rawAttributes & (int)FileAttributes.System) == 0;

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

    private static string FormatCommandFailure(ToolCommandExecutionOutcome outcome)
    {
        if (!string.IsNullOrWhiteSpace(outcome.ErrorMessage))
        {
            return outcome.ErrorMessage.Trim();
        }

        if (!string.IsNullOrWhiteSpace(outcome.StandardError))
        {
            return outcome.StandardError.Trim();
        }

        return $"Exited with code {outcome.ExitCode}.";
    }

    private enum WindowsOldTargetStatus
    {
        Valid,
        Missing,
        Invalid
    }

    private enum EmptyRootDeleteOutcome
    {
        Deleted,
        Vanished,
        Locked,
        RejectedByGuardrail
    }

    private readonly record struct DirectoryMeasurement(long TotalBytes, long FileCount, long DirectoryCount);

    private sealed record CleanExecutionRequest(
        PortableScanResult ScanResult,
        IReadOnlySet<string> SelectedCategoryIds,
        IReadOnlySet<string>? SelectedSubItemIds);

    private sealed record AuditReportContext(
        string MachineName,
        string TargetDrive,
        bool WasElevated,
        long FreeSpaceBeforeBytes,
        long FreeSpaceAfterBytes);

    private sealed record ScanExecutionState(
        ScanContext Context,
        List<PortableCategoryScanItem> ScannedItems,
        ScanProgressTracker Tracker,
        CancellationToken CancellationToken);

    private sealed record TempClusterLiveFilterResult(
        List<AgeDeleteItem> EligibleItems,
        int LiveLockedSkippedCount);

    private sealed record NativeCommandStepSpec(
        string Executable,
        string Arguments,
        TimeSpan Timeout,
        string FailurePrefix);

    private sealed record WindowsOldSyntaxValidation(
        string? NormalizedPath,
        WindowsOldVerification? Failure);

    private sealed record EmptyRootTargetContext(
        string TargetDrive,
        string NormalizedVolumeRoot,
        string CanonicalVolumeRoot);

    private sealed record EmptyRootCandidate(string NormalizedPath, string DirectoryName);

    private sealed record WindowsOldVerification(
        WindowsOldTargetStatus Status,
        string? CanonicalPath,
        string RejectionReason);

    private sealed record ScanIntelligenceResult(
        IReadOnlyList<SpaceInsightItem> SpaceInsights,
        IReadOnlyList<HealthDiagnosticItem> HealthDiagnostics,
        DevRelocationOpportunity? DevRelocation);

    private sealed class DirectoryMeasurementAccumulator
    {
        private long _totalBytes;
        private long _fileCount;
        private long _directoryCount;

        public int VisitedEntries { get; private set; }

        public void RecordEntry(DirectoryEntrySnapshot entry, Stack<string> pendingDirectories)
        {
            VisitedEntries++;
            if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
                || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
            {
                return;
            }

            if (entry.IsDirectory)
            {
                _directoryCount++;
                pendingDirectories.Push(entry.FullPath);
            }
            else
            {
                _fileCount++;
                _totalBytes += Math.Max(0L, entry.Length);
            }
        }

        public DirectoryMeasurement ToMeasurement() => new(_totalBytes, _fileCount, _directoryCount);
    }

    private sealed class LiveLockSampleCollector
    {
        private readonly List<string> _prioritySamples = new(MaxLiveLockSampleFiles);
        private readonly List<string> _fallbackSamples = new(MaxLiveLockSampleFiles);

        public bool IsPriorityBatchFull => _prioritySamples.Count >= MaxLiveLockSampleFiles;

        public void RecordEntry(DirectoryEntrySnapshot entry, Queue<string> pendingDirectories)
        {
            if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes)
                || FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
            {
                return;
            }

            if (entry.IsDirectory)
            {
                pendingDirectories.Enqueue(entry.FullPath);
                return;
            }

            List<string> bucket = PriorityLockSampleExtensions.Contains(Path.GetExtension(entry.Name))
                ? _prioritySamples
                : _fallbackSamples;
            if (bucket.Count < MaxLiveLockSampleFiles)
            {
                bucket.Add(entry.FullPath);
            }
        }

        public IReadOnlyList<string> BuildMergedSamples()
        {
            int remainingSlots = MaxLiveLockSampleFiles - _prioritySamples.Count;
            int copyCount = Math.Min(Math.Max(0, remainingSlots), _fallbackSamples.Count);
            for (int index = 0; index < copyCount; index++)
            {
                _prioritySamples.Add(_fallbackSamples[index]);
            }

            return _prioritySamples;
        }
    }

    private sealed class EmptyRootCleanCounters
    {
        public int DeletedCount { get; private set; }
        public int LockedSkippedCount { get; private set; }
        public int GuardrailRejectedCount { get; private set; }

        public void Record(EmptyRootDeleteOutcome outcome)
        {
            switch (outcome)
            {
                case EmptyRootDeleteOutcome.Deleted:
                    DeletedCount++;
                    break;
                case EmptyRootDeleteOutcome.Locked:
                    LockedSkippedCount++;
                    break;
                case EmptyRootDeleteOutcome.RejectedByGuardrail:
                    GuardrailRejectedCount++;
                    break;
            }
        }
    }

    private sealed class ScanProgressTracker(int totalSteps, IProgress<PortableScanProgress>? progress)
    {
        private int _completedSteps;
        private long _discoveredBytesSoFar;

        public void ReportStepStart(string titleKey) =>
            progress?.Report(new PortableScanProgress(_completedSteps, totalSteps, titleKey, _discoveredBytesSoFar));

        public void SetDiscoveredBytes(long bytes) =>
            _discoveredBytesSoFar = Math.Max(0L, bytes);

        public void CompleteStep() => _completedSteps++;

        public void ReportCompletion() =>
            progress?.Report(new PortableScanProgress(totalSteps, totalSteps, string.Empty, _discoveredBytesSoFar));
    }

    private sealed class HeuristicCleanAccumulator
    {
        public long BytesFreed { get; set; }
        public int DeletedCount { get; set; }
        public int LockedSkippedCount { get; set; }
        public int GuardrailRejectedCount { get; set; }
        public int BlockedByProcessSubItems { get; set; }
        public int FileLockedSubItems { get; set; }

        public void RecordAudit(ApplyAuditReport audit)
        {
            BytesFreed += audit.BytesFreed;
            DeletedCount += audit.DeletedCount;
            LockedSkippedCount += audit.LockedEntriesCount;
            GuardrailRejectedCount += audit.RejectedCount;
        }
    }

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
        public string? SystemVolumeRoot { get; init; }
        public required bool IsElevated { get; init; }
        public required bool IsWindowsUpdateActive { get; init; }
        public required DriveSpaceSnapshot DriveSpace { get; init; }
        public required HashSet<string> RunningProcesses { get; init; }
        public required string UserProfilePath { get; init; }
        public required string LocalAppDataPath { get; init; }
        public required RecycleBinInfo RecycleBinInfo { get; init; }
        public required RecycleBinAgedScanSnapshot RecycleBinAged { get; init; }
        public required long HibernationFileBytes { get; init; }
    }

    private sealed class CleanContext
    {
        public required DriveSpaceSnapshot DriveSpaceBefore { get; init; }
        public string? SystemVolumeRoot { get; init; }
        public required bool IsElevated { get; init; }
        public required bool IsWindowsUpdateActive { get; init; }
        public required HashSet<string> RunningProcesses { get; init; }
        public required IReadOnlyList<string> RunningExecutablePaths { get; init; }
        public required HashSet<string> SelectedCategoryIds { get; init; }
        public HashSet<string>? SelectedSubItemIds { get; init; }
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
