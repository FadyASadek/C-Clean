using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable.Localization;

namespace Cclean.Portable.ViewModels;

public enum PortableWorkflowStep
{
    ReadyToScan,
    Scanning,
    Review,
    Cleaning,
    Summary
}

public enum PortableReviewTab
{
    SafeCleanup,
    SpaceInsights,
    DevRelocator
}

public interface IElevationLauncher
{
    bool TryRestartElevated();
}

public sealed class WindowsElevationLauncher : IElevationLauncher
{
    private const int ErrorCancelled = 1223;
    private static readonly char[] ForbiddenArgumentCharacters = ['"', '\r', '\n', '\0'];

    public static string BuildElevationArguments(string? userProfilePath, string? userSid)
    {
        if (string.IsNullOrWhiteSpace(userProfilePath)
            || userProfilePath.IndexOfAny(ForbiddenArgumentCharacters) >= 0)
        {
            return string.Empty;
        }

        string trimmedPath = userProfilePath.Trim().TrimEnd('\\');
        if (string.IsNullOrEmpty(trimmedPath))
        {
            return string.Empty;
        }

        string profileArg = $"{TargetUserProfileResolver.TargetProfileArgumentName} \"{trimmedPath}\"";
        if (!TargetUserProfileResolver.IsValidUserSid(userSid))
        {
            return profileArg;
        }

        string normalizedSid = userSid.Trim().ToUpperInvariant();
        return $"{profileArg} {TargetUserProfileResolver.TargetSidArgumentName} \"{normalizedSid}\"";
    }

    public bool TryRestartElevated()
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        string elevationArguments = BuildElevationArguments(
            Environment.GetEnvironmentVariable("USERPROFILE"),
            RecycleBinAgedService.TryGetCurrentUserSid());

        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            UseShellExecute = true,
            Verb = "runas"
        };

        if (!string.IsNullOrEmpty(elevationArguments))
        {
            startInfo.Arguments = elevationArguments;
        }

        try
        {
            using Process? elevatedProcess = Process.Start(startInfo);
            return elevatedProcess is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private const int SettingsSchemaVersion = 1;
    private const double AmberUsageThresholdPercent = 80d;
    private const double RoseUsageThresholdPercent = 90d;

    private readonly IPortableCleanupEngine _engine;
    private readonly PortableStorageManager _storageManager;
    private readonly IElevationLauncher _elevationLauncher;
    private readonly IUserConfirmationPrompt _confirmationPrompt;

    private DriveSpaceSnapshot _driveSpace;
    private PortableWorkflowStep _currentStep = PortableWorkflowStep.ReadyToScan;
    private PortableReviewTab _activeReviewTab = PortableReviewTab.SafeCleanup;
    private PortableScanResult? _lastScanResult;
    private PortableCleanResult? _lastCleanResult;
    private CancellationTokenSource? _activeOperationCts;
    private Timer? _elapsedTimer;
    private int _elapsedSeconds;
    private bool _isSmartCleanFlowActive;
    private string? _activeProgressCategoryTitleKey;
    private string? _transientNoticeKey;
    private object[] _transientNoticeArgs = [];
    private IReadOnlyList<string> _transientNoticeTitleKeys = [];
    private bool _isTransientNoticeSuccess;
    private InternalDriveCandidate? _selectedRelocationDrive;
    private string? _relocationStatusKey;
    private object[] _relocationStatusArgs = [];
    private bool _isRelocationStatusSuccess;
    private bool _isRelocatingDevCaches;
    private bool _isDisablingHibernation;
    private bool _isEmptyingRecycleBinFull;
    private double _progressPercent;
    private long _discoveredBytes;
    private long _bytesFreedSoFar;
    private long _selectedBytes;
    private int _selectedCategoryCount;
    private readonly HashSet<string> _cleanedCategoryIds = new(StringComparer.OrdinalIgnoreCase);
    private List<PortableCategoryScanItem> _blockedBrowserCategories = [];
    private bool _hasRecycleBinDetailsSnapshot;
    private long _recycleBinTotalItemCount;
    private long _recycleBinTotalSizeBytes;
    private IReadOnlyList<string> _recycleBinRecentFileNames = [];
    private bool _isHibernationEnabled;
    private long _hibernationFileBytes;

    public MainViewModel(
        IPortableCleanupEngine engine,
        PortableStorageManager storageManager,
        LocalizationService localization,
        IElevationLauncher elevationLauncher,
        IUserConfirmationPrompt? confirmationPrompt = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(storageManager);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(elevationLauncher);

        _engine = engine;
        _storageManager = storageManager;
        Loc = localization;
        _elevationLauncher = elevationLauncher;
        _confirmationPrompt = confirmationPrompt ?? new WpfUserConfirmationPrompt();

        _driveSpace = _engine.GetCurrentDriveSpace();
        Loc.LanguageChanged += OnLanguageChanged;

        ToggleLanguageCommand = new RelayCommand(ToggleLanguage);
        SetArabicCommand = new RelayCommand(() => ApplyLanguage(PortableLanguage.Arabic));
        SetEnglishCommand = new RelayCommand(() => ApplyLanguage(PortableLanguage.English));
        ElevateCommand = new RelayCommand(RestartElevated, () => ShowElevateButton && !IsBusy);
        SmartCleanCommand = new AsyncRelayCommand(RunSmartCleanAsync, () => !IsBusy);
        OpenAdvancedOptionsCommand = new AsyncRelayCommand(RunOpenAdvancedOptionsAsync, () => !IsBusy);
        OpenSpaceInsightsCommand = new AsyncRelayCommand(RunOpenSpaceInsightsAsync, () => !IsBusy);
        BackToSimpleHomeCommand = new RelayCommand(NavigateBackToSimpleHome, () => !IsBusy);
        RetryBlockedBrowsersCommand = new AsyncRelayCommand(
            RunRetryBlockedBrowsersAsync,
            () => HasBlockedBrowsersAfterClean && !IsBusy);
        OpenRecycleBinCommand = new RelayCommand(() => _engine.TryOpenRecycleBin());
        EmptyRecycleBinFullCommand = new AsyncRelayCommand(RunEmptyRecycleBinFullAsync, () => CanEmptyRecycleBinFull);
        ToggleHibernationCommand = new AsyncRelayCommand(RunToggleHibernationAsync, () => CanToggleHibernation);
        ScanCommand = new AsyncRelayCommand(RunScanAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(CancelActiveOperation, () => IsBusy);
        CleanCommand = new AsyncRelayCommand(RunCleanAsync, () => CanCleanNow);
        SelectSafeCleanupTabCommand = new RelayCommand(() => ActiveReviewTab = PortableReviewTab.SafeCleanup);
        SelectSpaceInsightsTabCommand = new RelayCommand(() => ActiveReviewTab = PortableReviewTab.SpaceInsights);
        SelectDevRelocatorTabCommand = new RelayCommand(
            () => ActiveReviewTab = PortableReviewTab.DevRelocator,
            () => HasDevRelocationOpportunity);
        RelocateDevCachesCommand = new AsyncRelayCommand(RunRelocateDevCachesAsync, () => CanRelocateDevCaches);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? RequestShutdown;

    public LocalizationService Loc { get; }

    public ObservableCollection<CategoryCardViewModel> Categories { get; } = [];

    public ObservableCollection<SpaceInsightViewModel> SpaceInsights { get; } = [];

    public ObservableCollection<HealthDiagnosticViewModel> HealthDiagnostics { get; } = [];

    public ObservableCollection<InternalDriveCandidate> EligibleRelocationDrives { get; } = [];

    public RelayCommand ToggleLanguageCommand { get; }

    public RelayCommand SetArabicCommand { get; }

    public RelayCommand SetEnglishCommand { get; }

    public RelayCommand ElevateCommand { get; }

    public AsyncRelayCommand SmartCleanCommand { get; }

    public AsyncRelayCommand OpenAdvancedOptionsCommand { get; }

    public AsyncRelayCommand OpenSpaceInsightsCommand { get; }

    public RelayCommand BackToSimpleHomeCommand { get; }

    public AsyncRelayCommand RetryBlockedBrowsersCommand { get; }

    public RelayCommand OpenRecycleBinCommand { get; }

    public AsyncRelayCommand EmptyRecycleBinFullCommand { get; }

    public AsyncRelayCommand ToggleHibernationCommand { get; }

    public AsyncRelayCommand ScanCommand { get; }

    public RelayCommand CancelCommand { get; }

    public AsyncRelayCommand CleanCommand { get; }

    public RelayCommand SelectSafeCleanupTabCommand { get; }

    public RelayCommand SelectSpaceInsightsTabCommand { get; }

    public RelayCommand SelectDevRelocatorTabCommand { get; }

    public AsyncRelayCommand RelocateDevCachesCommand { get; }

    public string DriveRoot => string.IsNullOrWhiteSpace(_driveSpace.DriveRoot)
        ? _engine.TargetDrive
        : _driveSpace.DriveRoot;

    public double DriveUsedPercent => _driveSpace.TotalBytes <= 0
        ? 0d
        : Math.Clamp((double)_driveSpace.UsedBytes / _driveSpace.TotalBytes * 100d, 0d, 100d);

    public string DriveUsedPercentText => FormatPercent(DriveUsedPercent);

    public string DriveUsageBarColorKind => ResolveDriveUsageColorKind(DriveUsedPercent);

    public string DriveFreeText => DriftAnalyzer.FormatBytes(_driveSpace.FreeBytes);

    public string DriveUsedText => DriftAnalyzer.FormatBytes(_driveSpace.UsedBytes);

    public string DriveTotalText => DriftAnalyzer.FormatBytes(_driveSpace.TotalBytes);

    public bool IsElevated => _engine.IsElevated;

    public bool ShowElevateButton => !IsElevated;

    public string ModeBadgeText => IsElevated
        ? Loc[PortableTextKeys.ModeAdminBadge]
        : Loc[PortableTextKeys.ModeStandardBadge];

    public bool IsInstalledDesktopMode => _storageManager.IsInstalledDesktopMode;

    public bool IsReadOnlyUsbFallback =>
        _storageManager.IsReadOnlyFallback
        || _engine.IsReadOnlyUsbFallback
        || (_lastCleanResult?.IsReadOnlyFallback ?? false);

    public string UsbStorageBadgeText => IsInstalledDesktopMode
        ? Loc[PortableTextKeys.ModeInstalledDesktopBadge]
        : IsReadOnlyUsbFallback
            ? Loc[PortableTextKeys.UsbDataReadOnlyBadge]
            : Loc[PortableTextKeys.UsbDataWritableBadge];

    public PortableWorkflowStep CurrentStep => _currentStep;

    public bool IsReadyToScan => _currentStep == PortableWorkflowStep.ReadyToScan;

    public bool IsScanning => _currentStep == PortableWorkflowStep.Scanning;

    public bool IsReview => _currentStep == PortableWorkflowStep.Review;

    public bool IsCleaning => _currentStep == PortableWorkflowStep.Cleaning;

    public bool IsSummary => _currentStep == PortableWorkflowStep.Summary;

    public bool IsRelocatingDevCaches => _isRelocatingDevCaches;

    public bool IsDisablingHibernation => _isDisablingHibernation;

    public bool IsEmptyingRecycleBinFull => _isEmptyingRecycleBinFull;

    public bool IsSmartCleanFlowActive => _isSmartCleanFlowActive;

    public bool IsBusy =>
        IsScanning
        || IsCleaning
        || _isRelocatingDevCaches
        || _isDisablingHibernation
        || _isEmptyingRecycleBinFull;

    public int ElapsedSeconds => Volatile.Read(ref _elapsedSeconds);

    public string ElapsedTimeFormatted =>
        TimeSpan.FromSeconds(ElapsedSeconds).ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    public string ElapsedTimeText =>
        Loc.Format(PortableTextKeys.ElapsedTimeFormat, ElapsedTimeFormatted);

    public bool ShowElapsedTime => IsBusy;

    public long AdvancedExtraBytes => CalculateAdvancedExtraBytes();

    public bool HasAdvancedExtraBytes => AdvancedExtraBytes > 0;

    public string AdvancedExtraBytesBadgeText => HasAdvancedExtraBytes
        ? Loc.Format(PortableTextKeys.AdvancedOptionsExtraBadgeFormat, DriftAnalyzer.FormatBytes(AdvancedExtraBytes))
        : string.Empty;

    public PortableReviewTab ActiveReviewTab
    {
        get => _activeReviewTab;
        set
        {
            if (_activeReviewTab == value)
            {
                return;
            }

            _activeReviewTab = value;
            OnPropertyChanged(nameof(ActiveReviewTab));
            OnPropertyChanged(nameof(IsSafeCleanupTabActive));
            OnPropertyChanged(nameof(IsSpaceInsightsTabActive));
            OnPropertyChanged(nameof(IsDevRelocatorTabActive));
            OnPropertyChanged(nameof(ShowSafeCleanupActionBar));
        }
    }

    public bool IsSafeCleanupTabActive => _activeReviewTab == PortableReviewTab.SafeCleanup;

    public bool IsSpaceInsightsTabActive => _activeReviewTab == PortableReviewTab.SpaceInsights;

    public bool IsDevRelocatorTabActive => _activeReviewTab == PortableReviewTab.DevRelocator;

    public bool ShowSafeCleanupActionBar => IsReview && IsSafeCleanupTabActive;

    public bool HasHealthDiagnostics => HealthDiagnostics.Count > 0;

    public bool HasSpaceInsights => SpaceInsights.Count > 0;

    public int SpaceInsightsCount => SpaceInsights.Count;

    public bool ShowSpaceInsightsEmptyState => !HasSpaceInsights;

    public bool HasDevRelocationOpportunity =>
        _lastScanResult?.DevRelocation?.IsAvailable == true && EligibleRelocationDrives.Count > 0;

    public InternalDriveCandidate? SelectedRelocationDrive
    {
        get => _selectedRelocationDrive;
        set
        {
            if (EqualityComparer<InternalDriveCandidate?>.Default.Equals(_selectedRelocationDrive, value))
            {
                return;
            }

            _selectedRelocationDrive = value;
            OnPropertyChanged(nameof(SelectedRelocationDrive));
            OnPropertyChanged(nameof(CanRelocateDevCaches));
            RelocateDevCachesCommand.RaiseCanExecuteChanged();
        }
    }

    public string DevRelocationCurrentSizeText =>
        DriftAnalyzer.FormatBytes(Math.Max(0L, _lastScanResult?.DevRelocation?.CurrentSystemDriveCacheBytes ?? 0L));

    public IReadOnlyList<string> DevRelocationDetectedRoots =>
        _lastScanResult?.DevRelocation?.DetectedCacheRoots ?? [];

    public bool HasDevRelocationBlockers =>
        (_lastScanResult?.DevRelocation?.ActiveBlockingProcesses.Count ?? 0) > 0;

    public string DevRelocationBlockedText
    {
        get
        {
            IReadOnlyList<string>? blockers = _lastScanResult?.DevRelocation?.ActiveBlockingProcesses;
            if (blockers is null || blockers.Count == 0)
            {
                return string.Empty;
            }

            return Loc.Format(PortableTextKeys.RelocatorBlockedFormat, string.Join(", ", blockers));
        }
    }

    public bool CanRelocateDevCaches =>
        IsReview
        && HasDevRelocationOpportunity
        && _selectedRelocationDrive is not null
        && !HasDevRelocationBlockers
        && !IsBusy;

    public string RelocationStatusMessage => FormatLocalizedMessage(_relocationStatusKey, _relocationStatusArgs);

    public bool HasRelocationStatus => _relocationStatusKey is not null;

    public bool IsRelocationStatusSuccess => _isRelocationStatusSuccess;

    public string Step1State => _currentStep is PortableWorkflowStep.ReadyToScan or PortableWorkflowStep.Scanning
        ? "Active"
        : "Completed";

    public string Step2State => _currentStep switch
    {
        PortableWorkflowStep.ReadyToScan or PortableWorkflowStep.Scanning => "Pending",
        PortableWorkflowStep.Review => "Active",
        _ => "Completed"
    };

    public string Step3State => _currentStep switch
    {
        PortableWorkflowStep.Cleaning => "Active",
        PortableWorkflowStep.Summary => "Completed",
        _ => "Pending"
    };

    public double ProgressPercent => _progressPercent;

    public string ProgressPercentText => FormatPercent(_progressPercent);

    public string ProgressStatusText => BuildProgressStatusText();

    public string DiscoveredTotalText => DriftAnalyzer.FormatBytes(_discoveredBytes);

    public string CleaningFreedSoFarText => DriftAnalyzer.FormatBytes(_bytesFreedSoFar);

    public string SelectedTotalText => DriftAnalyzer.FormatBytes(_selectedBytes);

    public bool CanCleanNow => IsReview && _selectedCategoryCount > 0 && !IsBusy;

    public bool ShowNothingSelectedHint => IsReview && _selectedCategoryCount == 0;

    public string TransientNoticeText => FormatTransientNoticeText();

    public bool HasTransientNotice => _transientNoticeKey is not null;

    public bool IsTransientNoticeSuccess => _isTransientNoticeSuccess;

    public long SummaryTotalBytesFreed => _lastCleanResult?.AuditReport.TotalBytesFreed ?? 0L;

    public bool ShowSummaryFreedHeadline => _lastCleanResult is not null && SummaryTotalBytesFreed > 0;

    public bool ShowSummaryNothingFoundNote => _lastCleanResult is not null && SummaryTotalBytesFreed <= 0;

    public long FreeSpaceBeforeBytes => _lastCleanResult?.AuditReport.FreeSpaceBeforeBytes ?? 0L;

    public long FreeSpaceAfterBytes => _lastCleanResult?.UpdatedDriveSpace.FreeBytes ?? 0L;

    public string SummaryBeforeAfterText => _lastCleanResult is null
        ? string.Empty
        : Loc.Format(
            PortableTextKeys.SummaryBeforeAfterFormat,
            DriftAnalyzer.FormatBytes(FreeSpaceBeforeBytes),
            DriftAnalyzer.FormatBytes(FreeSpaceAfterBytes));

    public bool ShowSummaryAuditBox =>
        _lastCleanResult is not null
        && (HasAuditPath || IsReadOnlyUsbFallback || SummaryTotalBytesFreed > 0);

    public bool HasBlockedBrowsersAfterClean => _blockedBrowserCategories.Count > 0;

    public long BlockedBrowserEstimatedBytes =>
        _blockedBrowserCategories.Sum(category => Math.Max(0L, category.ReclaimableBytes));

    public string BlockedBrowserNamesText =>
        string.Join(", ", _blockedBrowserCategories.Select(category => Loc[category.TitleKey]));

    public string BrowserRetryBannerText => HasBlockedBrowsersAfterClean
        ? Loc.Format(
            PortableTextKeys.BrowserRetryBannerFormat,
            DriftAnalyzer.FormatBytes(BlockedBrowserEstimatedBytes),
            BlockedBrowserNamesText)
        : string.Empty;

    public bool HasFullRecycleBinSection =>
        _hasRecycleBinDetailsSnapshot || _recycleBinTotalItemCount > 0 || _recycleBinTotalSizeBytes > 0;

    public long RecycleBinTotalItemCount => _recycleBinTotalItemCount;

    public long RecycleBinTotalSizeBytes => _recycleBinTotalSizeBytes;

    public string RecycleBinTotalSizeText => DriftAnalyzer.FormatBytes(_recycleBinTotalSizeBytes);

    public string RecycleBinSummaryText =>
        Loc.Format(PortableTextKeys.RecycleBinItemsFormat, _recycleBinTotalItemCount);

    public IReadOnlyList<string> RecycleBinRecentFileNames => _recycleBinRecentFileNames;

    public bool HasRecycleBinRecentFileNames => _recycleBinRecentFileNames.Count > 0;

    public bool CanEmptyRecycleBinFull =>
        !IsBusy && (_recycleBinTotalItemCount > 0 || _recycleBinTotalSizeBytes > 0);

    public bool IsHibernationEnabled => _isHibernationEnabled;

    public long HibernationFileBytes => _hibernationFileBytes;

    public string HibernationDescriptionText => _isHibernationEnabled
        ? Loc.Format(PortableTextKeys.HibernationEnabledDescFormat, DriftAnalyzer.FormatBytes(_hibernationFileBytes))
        : Loc[PortableTextKeys.HibernationDisabledDesc];

    public string HibernationToggleButtonText => _isHibernationEnabled
        ? Loc[PortableTextKeys.DisableHibernationButton]
        : Loc[PortableTextKeys.EnableHibernationButton];

    public bool CanToggleHibernation => IsElevated && !IsBusy;

    public bool ShowHibernationRequiresAdmin => !IsElevated;

    public string SummaryFreedHeadline => _lastCleanResult is null
        ? string.Empty
        : Loc.Format(
            PortableTextKeys.SummaryFreedFormat,
            DriftAnalyzer.FormatBytes(_lastCleanResult.AuditReport.TotalBytesFreed));

    public string SummaryFreeNowText => _lastCleanResult is null
        ? string.Empty
        : Loc.Format(
            PortableTextKeys.SummaryFreeNowFormat,
            DriftAnalyzer.FormatBytes(_lastCleanResult.UpdatedDriveSpace.FreeBytes));

    public string SummaryDetailsText => _lastCleanResult is null
        ? string.Empty
        : Loc.Format(
            PortableTextKeys.SummaryDetailsFormat,
            _lastCleanResult.AuditReport.TotalDeletedCount,
            _lastCleanResult.AuditReport.TotalLockedSkippedCount);

    public string SummaryAuditPath => _lastCleanResult?.AuditLogPath ?? string.Empty;

    public bool HasAuditPath =>
        _lastCleanResult is not null
        && _lastCleanResult.SavedAuditToUsb
        && !string.IsNullOrWhiteSpace(_lastCleanResult.AuditLogPath);

    public string SummaryAuditStatusText => _lastCleanResult is null
        ? string.Empty
        : HasAuditPath
            ? Loc[PortableTextKeys.SummaryAuditSavedLabel]
            : Loc[PortableTextKeys.SummaryAuditReadOnly];

    public void CancelActiveOperation()
    {
        StopElapsedTimer();
        CancellationTokenSource? activeCts = _activeOperationCts;
        if (activeCts is null || activeCts.IsCancellationRequested)
        {
            return;
        }

        activeCts.Cancel();
    }

    public void RefreshAllLocalizedStrings()
    {
        foreach (CategoryCardViewModel category in Categories)
        {
            category.RefreshLocalization();
        }

        foreach (SpaceInsightViewModel insight in SpaceInsights)
        {
            insight.RefreshLocalization();
        }

        foreach (HealthDiagnosticViewModel diagnostic in HealthDiagnostics)
        {
            diagnostic.RefreshLocalization();
        }

        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(UsbStorageBadgeText));
        OnPropertyChanged(nameof(ProgressStatusText));
        OnPropertyChanged(nameof(ElapsedTimeText));
        OnPropertyChanged(nameof(AdvancedExtraBytesBadgeText));
        OnPropertyChanged(nameof(TransientNoticeText));
        OnPropertyChanged(nameof(DevRelocationBlockedText));
        OnPropertyChanged(nameof(RelocationStatusMessage));
        NotifyBlockedBrowsersChanged();
        NotifyRecycleBinFullPropertiesChanged();
        NotifyHibernationPropertiesChanged();
        NotifySummaryPropertiesChanged();
    }

    private void ToggleLanguage() =>
        ApplyLanguage(Loc.IsArabic ? PortableLanguage.English : PortableLanguage.Arabic);

    private void ApplyLanguage(PortableLanguage targetLanguage)
    {
        if (Loc.CurrentLanguage == targetLanguage)
        {
            return;
        }

        Loc.SetLanguage(targetLanguage);
        PersistLanguagePreference(targetLanguage);
    }

    private void PersistLanguagePreference(PortableLanguage language)
    {
        PortableSettings updatedSettings = new()
        {
            SchemaVersion = SettingsSchemaVersion,
            LanguageCode = PortableLanguageParser.ToCode(language)
        };

        _storageManager.TrySaveSettings(updatedSettings);
        NotifyUsbStorageChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        RefreshAllLocalizedStrings();

    private void RestartElevated()
    {
        ClearTransientNotice();
        if (_elevationLauncher.TryRestartElevated())
        {
            RequestShutdown?.Invoke(this, EventArgs.Empty);
            return;
        }

        SetWarningTransientNotice(PortableTextKeys.ElevateCancelledStatus);
    }

    private void NavigateBackToSimpleHome()
    {
        if (IsBusy)
        {
            return;
        }

        ClearTransientNotice();
        ClearRelocationStatus();
        SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
    }

    private Task RunScanAsync() =>
        RunScanCoreAsync(PortableReviewTab.SafeCleanup);

    private Task RunOpenAdvancedOptionsAsync() =>
        OpenReviewTabAsync(PortableReviewTab.SafeCleanup);

    private Task RunOpenSpaceInsightsAsync() =>
        OpenReviewTabAsync(PortableReviewTab.SpaceInsights);

    private Task OpenReviewTabAsync(PortableReviewTab targetTab)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        if (_lastScanResult is null)
        {
            return RunScanCoreAsync(targetTab);
        }

        ClearTransientNotice();
        ActiveReviewTab = targetTab;
        SetWorkflowStep(PortableWorkflowStep.Review);
        return Task.CompletedTask;
    }

    private async Task RunScanCoreAsync(PortableReviewTab targetTab)
    {
        PrepareOperationStep(PortableWorkflowStep.Scanning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableScanProgress> progress = CreateContextAwareProgress<PortableScanProgress>(OnScanProgress);

        try
        {
            PortableScanResult scanResult = await _engine.ScanAsync(progress, operationCts.Token);
            ApplyScanResult(scanResult, targetTab);
            SetWorkflowStep(PortableWorkflowStep.Review);
        }
        catch (OperationCanceledException)
        {
            RestoreStepAfterCancelledScan();
        }
        finally
        {
            if (_currentStep == PortableWorkflowStep.Scanning)
            {
                RestoreStepAfterCancelledScan();
            }

            EndActiveOperation(operationCts);
        }
    }

    private async Task RunSmartCleanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        SetSmartCleanFlowActive(true);
        PrepareOperationStep(PortableWorkflowStep.Scanning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableScanProgress> scanProgress = CreateContextAwareProgress<PortableScanProgress>(OnScanProgress);
        IProgress<PortableCleanProgress> cleanProgress = CreateContextAwareProgress<PortableCleanProgress>(OnCleanProgress);

        try
        {
            PortableScanResult scanResult = await _engine.ScanAsync(scanProgress, operationCts.Token);
            ApplyScanResult(scanResult);

            (HashSet<string> safeCategoryIds, HashSet<string> safeHighSubItemIds) =
                CollectSmartCleanSelections(scanResult);
            SetBlockedBrowsers(ExtractBlockedBrowsers(scanResult.Categories));

            if (safeCategoryIds.Count > 0)
            {
                ResetCleanPhaseProgress();
                SetWorkflowStep(PortableWorkflowStep.Cleaning);

                PortableCleanResult cleanResult = await _engine.CleanAsync(
                    scanResult,
                    safeCategoryIds,
                    safeHighSubItemIds,
                    cleanProgress,
                    operationCts.Token);

                RecordCleanedCategories(safeCategoryIds);
                ApplyCleanResult(cleanResult);
            }
            else
            {
                ApplyCleanResult(CreateZeroFreedCleanResult(scanResult));
            }

            SetWorkflowStep(PortableWorkflowStep.Summary);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
            SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
        }
        finally
        {
            SetSmartCleanFlowActive(false);
            if (_currentStep is PortableWorkflowStep.Scanning or PortableWorkflowStep.Cleaning)
            {
                ApplyDriveSpace(_engine.GetCurrentDriveSpace());
                SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
            }

            EndActiveOperation(operationCts);
        }
    }

    private async Task RunRetryBlockedBrowsersAsync()
    {
        if (IsBusy || !HasBlockedBrowsersAfterClean)
        {
            return;
        }

        HashSet<string> previouslyBlockedIds = _blockedBrowserCategories
            .Select(category => category.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        PortableCleanResult? previousCleanResult = _lastCleanResult;

        SetSmartCleanFlowActive(true);
        PrepareOperationStep(PortableWorkflowStep.Scanning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableScanProgress> scanProgress = CreateContextAwareProgress<PortableScanProgress>(OnScanProgress);
        IProgress<PortableCleanProgress> cleanProgress = CreateContextAwareProgress<PortableCleanProgress>(OnCleanProgress);

        try
        {
            PortableScanResult rescanResult = await _engine.ScanAsync(scanProgress, operationCts.Token);
            ApplyScanResult(rescanResult);

            HashSet<string> unblockedIds = CollectUnblockedBrowserIds(rescanResult.Categories, previouslyBlockedIds);
            List<PortableCategoryScanItem> remainingBlocked = ExtractBlockedBrowsers(rescanResult.Categories);

            if (unblockedIds.Count > 0)
            {
                ResetCleanPhaseProgress();
                SetWorkflowStep(PortableWorkflowStep.Cleaning);

                PortableCleanResult retryCleanResult = await _engine.CleanAsync(
                    rescanResult,
                    unblockedIds,
                    selectedSubItemIds: null,
                    cleanProgress,
                    operationCts.Token);

                RecordCleanedCategories(unblockedIds);
                SetBlockedBrowsers(remainingBlocked);
                ApplyCleanResult(MergeCleanResults(previousCleanResult, retryCleanResult));
                SetWorkflowStep(PortableWorkflowStep.Summary);
                return;
            }

            SetBlockedBrowsers(remainingBlocked);
            SetWorkflowStep(PortableWorkflowStep.Summary);

            List<string> stillRunningTitleKeys = ResolveStillRunningBrowserTitleKeys(
                remainingBlocked,
                previouslyBlockedIds);
            if (stillRunningTitleKeys.Count > 0)
            {
                SetWarningTransientNoticeWithTitleKeys(
                    PortableTextKeys.BrowserStillOpenNoticeFormat,
                    stillRunningTitleKeys);
            }
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
            SetWorkflowStep(PortableWorkflowStep.Summary);
        }
        finally
        {
            SetSmartCleanFlowActive(false);
            if (_currentStep is PortableWorkflowStep.Scanning or PortableWorkflowStep.Cleaning)
            {
                ApplyDriveSpace(_engine.GetCurrentDriveSpace());
                SetWorkflowStep(PortableWorkflowStep.Summary);
            }

            EndActiveOperation(operationCts);
        }
    }

    private void PrepareOperationStep(PortableWorkflowStep targetStep)
    {
        ClearTransientNotice();
        ClearRelocationStatus();
        ResetProgressState();
        SetWorkflowStep(targetStep);
    }

    private async Task RunCleanAsync()
    {
        if (_lastScanResult is null || _selectedCategoryCount == 0 || IsBusy)
        {
            return;
        }

        PortableScanResult scanResult = _lastScanResult;
        HashSet<string> selectedIds = CollectSelectedCategoryIds();
        HashSet<string> selectedSubItemIds = CollectSelectedSubItemIds();
        PrepareOperationStep(PortableWorkflowStep.Cleaning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableCleanProgress> progress = CreateContextAwareProgress<PortableCleanProgress>(OnCleanProgress);

        try
        {
            PortableCleanResult cleanResult = await _engine.CleanAsync(
                scanResult,
                selectedIds,
                selectedSubItemIds,
                progress,
                operationCts.Token);

            RecordCleanedCategories(selectedIds);
            SetBlockedBrowsers(ExtractBlockedBrowsers(scanResult.Categories));
            ApplyCleanResult(cleanResult);
            SetWorkflowStep(PortableWorkflowStep.Summary);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
            SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
        }
        finally
        {
            if (_currentStep == PortableWorkflowStep.Cleaning)
            {
                ApplyDriveSpace(_engine.GetCurrentDriveSpace());
                SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
            }

            EndActiveOperation(operationCts);
        }
    }

    private async Task RunEmptyRecycleBinFullAsync()
    {
        if (!CanEmptyRecycleBinFull)
        {
            return;
        }

        string confirmMessage = BuildEmptyRecycleBinConfirmMessage();
        bool confirmed = _confirmationPrompt.Confirm(
            Loc[PortableTextKeys.EmptyRecycleBinFullButton],
            confirmMessage);
        if (!confirmed)
        {
            return;
        }

        ClearTransientNotice();
        SetEmptyingRecycleBinFull(true);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        try
        {
            PortableCategoryAuditEntry outcome = await _engine.EmptyRecycleBinFullAsync(operationCts.Token);
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
            ApplyEmptyRecycleBinFullOutcome(outcome);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
        }
        finally
        {
            SetEmptyingRecycleBinFull(false);
            EndActiveOperation(operationCts);
        }
    }

    private string BuildEmptyRecycleBinConfirmMessage()
    {
        if (_recycleBinRecentFileNames.Count == 0)
        {
            return Loc.Format(
                PortableTextKeys.EmptyRecycleBinConfirmNoPreviewFormat,
                _recycleBinTotalItemCount,
                RecycleBinTotalSizeText);
        }

        string bulletList = string.Join(
            "\n",
            _recycleBinRecentFileNames.Take(5).Select(name => $"• {name}"));

        return Loc.Format(
            PortableTextKeys.EmptyRecycleBinConfirmFormat,
            _recycleBinTotalItemCount,
            RecycleBinTotalSizeText,
            bulletList);
    }

    private void ApplyEmptyRecycleBinFullOutcome(PortableCategoryAuditEntry outcome)
    {
        bool succeeded = outcome.Status is PortableCategoryCleanStatus.Cleaned
            or PortableCategoryCleanStatus.CleanedWithLockedSkips;
        if (!succeeded)
        {
            SetWarningTransientNotice(PortableTextKeys.EmptyRecycleBinFailed);
            return;
        }

        _recycleBinTotalItemCount = 0L;
        _recycleBinTotalSizeBytes = 0L;
        _recycleBinRecentFileNames = [];

        foreach (CategoryCardViewModel card in Categories)
        {
            if (card.Kind is PortableCategoryKind.RecycleBin or PortableCategoryKind.RecycleBinAged)
            {
                card.MarkCleared();
                _cleanedCategoryIds.Add(card.Id);
            }
        }

        NotifyRecycleBinFullPropertiesChanged();
        NotifyAdvancedExtraBytesChanged();
        SetSuccessTransientNotice(
            PortableTextKeys.EmptyRecycleBinSuccessFormat,
            DriftAnalyzer.FormatBytes(Math.Max(0L, outcome.BytesFreed)));
    }

    private async Task RunToggleHibernationAsync()
    {
        if (!CanToggleHibernation)
        {
            return;
        }

        if (_isHibernationEnabled)
        {
            await DisableHibernationCoreAsync(
                DriftAnalyzer.FormatBytes(_hibernationFileBytes),
                insightToRemove: null);
            return;
        }

        await EnableHibernationCoreAsync();
    }

    private async Task EnableHibernationCoreAsync()
    {
        ClearTransientNotice();
        SetDisablingHibernation(true);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        try
        {
            long freeBeforeEnable = _driveSpace.FreeBytes;
            HibernationDisableResult result = await _engine.EnableHibernationAsync(operationCts.Token);
            ApplyDriveSpace(result.UpdatedDriveSpace);
            if (!result.Succeeded)
            {
                SetWarningTransientNotice(PortableTextKeys.EnableHibernationFailed);
                return;
            }

            _isHibernationEnabled = true;
            long observedHibernationBytes = result.EstimatedBytesFreed > 0
                ? result.EstimatedBytesFreed
                : Math.Max(0L, freeBeforeEnable - result.UpdatedDriveSpace.FreeBytes);
            _hibernationFileBytes = observedHibernationBytes;
            NotifyHibernationPropertiesChanged();
            NotifyAdvancedExtraBytesChanged();
            SetSuccessTransientNotice(PortableTextKeys.EnableHibernationSuccess);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
        }
        finally
        {
            SetDisablingHibernation(false);
            EndActiveOperation(operationCts);
        }
    }

    private async Task RunRelocateDevCachesAsync()
    {
        if (!CanRelocateDevCaches || _selectedRelocationDrive is null)
        {
            return;
        }

        string destinationDriveRoot = _selectedRelocationDrive.DriveRoot;
        ClearRelocationStatus();
        SetRelocatingDevCaches(true);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        try
        {
            DevRelocationResult result = await _engine.RelocateDevCachesAsync(
                destinationDriveRoot,
                operationCts.Token);

            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
            ApplyDevRelocationOutcome(result);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
        }
        finally
        {
            SetRelocatingDevCaches(false);
            EndActiveOperation(operationCts);
        }
    }

    private void ApplyDevRelocationOutcome(DevRelocationResult result)
    {
        if (result.Succeeded)
        {
            SetRelocationSuccessStatus(
                PortableTextKeys.RelocatorSuccessFormat,
                result.TargetDevCacheRoot,
                DriftAnalyzer.FormatBytes(Math.Max(0L, result.BytesClearedFromSystemDrive)));
            return;
        }

        if (result.BlockingProcesses.Count > 0)
        {
            SetRelocationErrorStatus(
                PortableTextKeys.RelocatorBlockedFormat,
                string.Join(", ", result.BlockingProcesses));
            return;
        }

        SetRelocationErrorStatus(PortableTextKeys.RelocatorFailedFormat, result.Details);
    }

    private async Task RunDisableHibernationAsync(SpaceInsightViewModel insight)
    {
        if (IsBusy || !insight.CanDisableHibernation)
        {
            return;
        }

        await DisableHibernationCoreAsync(insight.SizeText, insight);
    }

    private async Task DisableHibernationCoreAsync(string formattedSize, SpaceInsightViewModel? insightToRemove)
    {
        bool confirmed = _confirmationPrompt.Confirm(
            Loc[PortableTextKeys.DisableHibernationButton],
            Loc.Format(PortableTextKeys.DisableHibernationConfirm, formattedSize));
        if (!confirmed)
        {
            return;
        }

        ClearTransientNotice();
        SetDisablingHibernation(true);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        try
        {
            HibernationDisableResult result = await _engine.DisableHibernationAsync(operationCts.Token);
            ApplyDriveSpace(result.UpdatedDriveSpace);
            ApplyHibernationDisableOutcome(insightToRemove, result);
        }
        catch (OperationCanceledException)
        {
            ApplyDriveSpace(_engine.GetCurrentDriveSpace());
        }
        finally
        {
            SetDisablingHibernation(false);
            EndActiveOperation(operationCts);
        }
    }

    private void ApplyHibernationDisableOutcome(
        SpaceInsightViewModel? insightToRemove,
        HibernationDisableResult result)
    {
        if (!result.Succeeded)
        {
            SetWarningTransientNotice(PortableTextKeys.DisableHibernationFailed);
            return;
        }

        if (insightToRemove is not null)
        {
            SpaceInsights.Remove(insightToRemove);
        }
        else
        {
            List<SpaceInsightViewModel> hibernationInsights = SpaceInsights
                .Where(item => item.Kind == SpaceInsightKind.HibernationFile)
                .ToList();
            foreach (SpaceInsightViewModel item in hibernationInsights)
            {
                SpaceInsights.Remove(item);
            }
        }

        NotifySpaceInsightsChanged();
        _isHibernationEnabled = false;
        _hibernationFileBytes = 0L;
        NotifyHibernationPropertiesChanged();
        NotifyAdvancedExtraBytesChanged();
        SetSuccessTransientNotice(
            PortableTextKeys.DisableHibernationSuccessFormat,
            DriftAnalyzer.FormatBytes(Math.Max(0L, result.EstimatedBytesFreed)));
    }

    private void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        _engine.TryOpenFolder(folderPath);
    }

    private HashSet<string> CollectSelectedCategoryIds() =>
        Categories
            .Where(category => category.IsSelected)
            .Select(category => category.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> CollectSelectedSubItemIds() =>
        Categories
            .Where(category => category.IsSelected && category.HasSubItems)
            .SelectMany(category => category.GetSelectedSubItemIds())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static (HashSet<string> CategoryIds, HashSet<string> SubItemIds) CollectSmartCleanSelections(
        PortableScanResult scanResult)
    {
        HashSet<string> categoryIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> subItemIds = new(StringComparer.OrdinalIgnoreCase);

        foreach (PortableCategoryScanItem category in scanResult.Categories)
        {
            if (!category.IsSmartCleanSafe
                || !category.IsSelectable
                || category.BlockReason != PortableCategoryBlockReason.None
                || category.Kind is PortableCategoryKind.RecycleBin or PortableCategoryKind.RecycleBinAged)
            {
                continue;
            }

            if (category.Kind == PortableCategoryKind.HeuristicAppCaches)
            {
                List<string> highSubIds = category.SubItems
                    .Where(subItem => subItem.Confidence == HeuristicConfidence.High && subItem.IsSelectable)
                    .Select(subItem => subItem.Id)
                    .ToList();

                if (highSubIds.Count == 0)
                {
                    continue;
                }

                categoryIds.Add(category.Id);
                foreach (string subId in highSubIds)
                {
                    subItemIds.Add(subId);
                }

                continue;
            }

            categoryIds.Add(category.Id);
        }

        return (categoryIds, subItemIds);
    }

    private static List<PortableCategoryScanItem> ExtractBlockedBrowsers(
        IReadOnlyList<PortableCategoryScanItem> scannedItems) =>
        scannedItems
            .Where(category => category.BlockReason == PortableCategoryBlockReason.BrowserRunning)
            .ToList();

    private static HashSet<string> CollectUnblockedBrowserIds(
        IReadOnlyList<PortableCategoryScanItem> scannedItems,
        IReadOnlySet<string> previouslyBlockedIds) =>
        scannedItems
            .Where(category =>
                previouslyBlockedIds.Contains(category.Id)
                && category.BlockReason == PortableCategoryBlockReason.None
                && category.IsSelectable
                && category.IsSmartCleanSafe)
            .Select(category => category.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static List<string> ResolveStillRunningBrowserTitleKeys(
        IReadOnlyList<PortableCategoryScanItem> remainingBlocked,
        IReadOnlySet<string> previouslyBlockedIds)
    {
        List<string> matchingKeys = remainingBlocked
            .Where(category => previouslyBlockedIds.Contains(category.Id))
            .Select(category => category.TitleKey)
            .ToList();

        return matchingKeys.Count > 0
            ? matchingKeys
            : remainingBlocked.Select(category => category.TitleKey).ToList();
    }

    private void OnScanProgress(PortableScanProgress progress)
    {
        _activeProgressCategoryTitleKey = progress.CurrentCategoryTitleKey;
        _discoveredBytes = Math.Max(0L, progress.DiscoveredBytesSoFar);
        _progressPercent = CalculateProgressPercent(progress.CompletedCategories, progress.TotalCategories);

        NotifyProgressChanged();
        OnPropertyChanged(nameof(DiscoveredTotalText));
    }

    private void OnCleanProgress(PortableCleanProgress progress)
    {
        _activeProgressCategoryTitleKey = progress.CurrentCategoryTitleKey;
        _bytesFreedSoFar = Math.Max(0L, progress.BytesFreedSoFar);
        _progressPercent = CalculateProgressPercent(progress.CompletedCategories, progress.TotalCategories);

        NotifyProgressChanged();
        OnPropertyChanged(nameof(CleaningFreedSoFarText));
    }

    private void ApplyScanResult(
        PortableScanResult scanResult,
        PortableReviewTab targetTab = PortableReviewTab.SafeCleanup)
    {
        _lastScanResult = scanResult;
        _cleanedCategoryIds.Clear();
        _discoveredBytes = Math.Max(0L, scanResult.TotalReclaimableBytes);
        ApplyDriveSpace(scanResult.DriveSpace);
        RebuildCategoryCards(scanResult.Categories);
        RebuildSpaceInsights(scanResult.SpaceInsights, scanResult.IsElevated);
        RebuildHealthDiagnostics(scanResult.HealthDiagnostics);
        RebuildDevRelocationState(scanResult.DevRelocation);
        RebuildRecycleBinFullState(scanResult);
        RebuildHibernationState(scanResult);
        SetBlockedBrowsers(ExtractBlockedBrowsers(scanResult.Categories));
        ActiveReviewTab = targetTab;
        OnPropertyChanged(nameof(DiscoveredTotalText));
        NotifyAdvancedExtraBytesChanged();
    }

    private void RebuildCategoryCards(IReadOnlyList<PortableCategoryScanItem> scannedItems)
    {
        Categories.Clear();
        foreach (PortableCategoryScanItem scanItem in scannedItems)
        {
            if (!scanItem.IsVisible)
            {
                continue;
            }

            if (scanItem.Kind == PortableCategoryKind.HeuristicAppCaches
                && !scanItem.SubItems.Any(subItem => subItem.Confidence == HeuristicConfidence.High))
            {
                continue;
            }

            Categories.Add(new CategoryCardViewModel(scanItem, Loc, RecalculateSelectionSummary));
        }

        RecalculateSelectionSummary();
    }

    private void RebuildSpaceInsights(IReadOnlyList<SpaceInsightItem> insights, bool isElevated)
    {
        SpaceInsights.Clear();
        SpaceInsightActions actions = new(
            isElevated,
            OpenFolder,
            RunDisableHibernationAsync,
            () => !IsBusy);

        foreach (SpaceInsightItem insight in insights)
        {
            SpaceInsights.Add(new SpaceInsightViewModel(insight, Loc, actions));
        }

        NotifySpaceInsightsChanged();
    }

    private void RebuildHealthDiagnostics(IReadOnlyList<HealthDiagnosticItem> diagnostics)
    {
        HealthDiagnostics.Clear();
        foreach (HealthDiagnosticItem diagnostic in diagnostics)
        {
            HealthDiagnostics.Add(new HealthDiagnosticViewModel(diagnostic, Loc, OpenFolder));
        }

        OnPropertyChanged(nameof(HasHealthDiagnostics));
    }

    private void RebuildDevRelocationState(DevRelocationOpportunity? opportunity)
    {
        EligibleRelocationDrives.Clear();
        if (opportunity is { IsAvailable: true })
        {
            foreach (InternalDriveCandidate drive in opportunity.EligibleInternalDrives)
            {
                EligibleRelocationDrives.Add(drive);
            }
        }

        SelectedRelocationDrive = EligibleRelocationDrives.FirstOrDefault();
        NotifyDevRelocationPropertiesChanged();
    }

    private void RebuildRecycleBinFullState(PortableScanResult scanResult)
    {
        _hasRecycleBinDetailsSnapshot = scanResult.RecycleBinDetails is not null;
        if (scanResult.RecycleBinDetails is not null)
        {
            _recycleBinTotalItemCount = Math.Max(0L, scanResult.RecycleBinDetails.TotalItemCount);
            _recycleBinTotalSizeBytes = Math.Max(0L, scanResult.RecycleBinDetails.TotalSizeBytes);
            _recycleBinRecentFileNames = scanResult.RecycleBinDetails.RecentOriginalFileNames.ToList();
        }
        else
        {
            PortableCategoryScanItem? recycleCategory = scanResult.Categories
                .FirstOrDefault(category => category.Kind == PortableCategoryKind.RecycleBin);
            _recycleBinTotalItemCount = Math.Max(0L, recycleCategory?.ItemCount ?? 0L);
            _recycleBinTotalSizeBytes = Math.Max(0L, recycleCategory?.ReclaimableBytes ?? 0L);
            _recycleBinRecentFileNames = [];
        }

        NotifyRecycleBinFullPropertiesChanged();
    }

    private void RebuildHibernationState(PortableScanResult scanResult)
    {
        SpaceInsightItem? hibernationInsight = scanResult.SpaceInsights
            .FirstOrDefault(insight => insight.Kind == SpaceInsightKind.HibernationFile);

        _isHibernationEnabled = scanResult.IsHibernationEnabled || hibernationInsight is not null;
        _hibernationFileBytes = scanResult.HibernationFileBytes > 0
            ? scanResult.HibernationFileBytes
            : Math.Max(0L, hibernationInsight?.SizeBytes ?? 0L);

        NotifyHibernationPropertiesChanged();
    }

    private void RecordCleanedCategories(IReadOnlySet<string> cleanedIds)
    {
        foreach (string id in cleanedIds)
        {
            _cleanedCategoryIds.Add(id);
        }

        foreach (CategoryCardViewModel card in Categories)
        {
            if (cleanedIds.Contains(card.Id))
            {
                card.MarkCleared();
            }
        }

        NotifyAdvancedExtraBytesChanged();
    }

    private PortableCleanResult CreateZeroFreedCleanResult(PortableScanResult scanResult)
    {
        PortableCleanAuditReport report = new()
        {
            SchemaVersion = 1,
            CleanedAtUtc = DateTime.UtcNow,
            MachineName = scanResult.MachineName,
            TargetDrive = scanResult.TargetDrive,
            WasElevated = scanResult.IsElevated,
            TotalBytesFreed = 0L,
            FreeSpaceBeforeBytes = scanResult.DriveSpace.FreeBytes,
            FreeSpaceAfterBytes = scanResult.DriveSpace.FreeBytes,
            TotalDeletedCount = 0,
            TotalLockedSkippedCount = 0,
            TotalGuardrailRejectedCount = 0,
            CategoryOutcomes = []
        };

        return new PortableCleanResult
        {
            AuditReport = report,
            UpdatedDriveSpace = scanResult.DriveSpace,
            AuditLogPath = null,
            SavedAuditToUsb = false,
            IsReadOnlyFallback = _storageManager.IsReadOnlyFallback || _engine.IsReadOnlyUsbFallback
        };
    }

    private static PortableCleanResult MergeCleanResults(
        PortableCleanResult? previous,
        PortableCleanResult next)
    {
        if (previous is null)
        {
            return next;
        }

        PortableCleanAuditReport prevReport = previous.AuditReport;
        PortableCleanAuditReport nextReport = next.AuditReport;

        List<PortableCategoryAuditEntry> combinedOutcomes =
            [.. prevReport.CategoryOutcomes, .. nextReport.CategoryOutcomes];

        PortableCleanAuditReport mergedReport = new()
        {
            SchemaVersion = nextReport.SchemaVersion,
            CleanedAtUtc = nextReport.CleanedAtUtc,
            MachineName = nextReport.MachineName,
            TargetDrive = nextReport.TargetDrive,
            WasElevated = nextReport.WasElevated || prevReport.WasElevated,
            TotalBytesFreed = prevReport.TotalBytesFreed + nextReport.TotalBytesFreed,
            FreeSpaceBeforeBytes = prevReport.FreeSpaceBeforeBytes,
            FreeSpaceAfterBytes = next.UpdatedDriveSpace.FreeBytes,
            TotalDeletedCount = prevReport.TotalDeletedCount + nextReport.TotalDeletedCount,
            TotalLockedSkippedCount = prevReport.TotalLockedSkippedCount + nextReport.TotalLockedSkippedCount,
            TotalGuardrailRejectedCount = prevReport.TotalGuardrailRejectedCount + nextReport.TotalGuardrailRejectedCount,
            CategoryOutcomes = combinedOutcomes
        };

        string? auditPath = !string.IsNullOrWhiteSpace(next.AuditLogPath)
            ? next.AuditLogPath
            : previous.AuditLogPath;

        return new PortableCleanResult
        {
            AuditReport = mergedReport,
            UpdatedDriveSpace = next.UpdatedDriveSpace,
            AuditLogPath = auditPath,
            SavedAuditToUsb = next.SavedAuditToUsb || previous.SavedAuditToUsb,
            IsReadOnlyFallback = next.IsReadOnlyFallback || previous.IsReadOnlyFallback
        };
    }

    private long CalculateAdvancedExtraBytes()
    {
        if (_lastScanResult is null)
        {
            return 0L;
        }

        long extraBytes = 0L;
        long recycleCategoryBytes = 0L;

        foreach (PortableCategoryScanItem category in _lastScanResult.Categories)
        {
            if (!category.IsVisible || _cleanedCategoryIds.Contains(category.Id))
            {
                continue;
            }

            bool isRecycleCategory = category.Kind is PortableCategoryKind.RecycleBin or PortableCategoryKind.RecycleBinAged;
            if (isRecycleCategory)
            {
                recycleCategoryBytes = Math.Max(recycleCategoryBytes, Math.Max(0L, category.ReclaimableBytes));
                continue;
            }

            if (!category.IsSmartCleanSafe && category.ReclaimableBytes > 0)
            {
                extraBytes += category.ReclaimableBytes;
            }
        }

        extraBytes += Math.Max(recycleCategoryBytes, Math.Max(0L, _recycleBinTotalSizeBytes));

        if (_isHibernationEnabled && _hibernationFileBytes > 0)
        {
            extraBytes += _hibernationFileBytes;
        }

        return extraBytes;
    }

    private void ApplyCleanResult(PortableCleanResult cleanResult)
    {
        _lastCleanResult = cleanResult;
        _bytesFreedSoFar = Math.Max(0L, cleanResult.AuditReport.TotalBytesFreed);
        ApplyDriveSpace(cleanResult.UpdatedDriveSpace);
        NotifyUsbStorageChanged();
        NotifySummaryPropertiesChanged();
        OnPropertyChanged(nameof(CleaningFreedSoFarText));
    }

    private void RestoreStepAfterCancelledScan()
    {
        if (_lastScanResult is null)
        {
            SetWorkflowStep(PortableWorkflowStep.ReadyToScan);
            return;
        }

        _discoveredBytes = Math.Max(0L, _lastScanResult.TotalReclaimableBytes);
        OnPropertyChanged(nameof(DiscoveredTotalText));
        SetWorkflowStep(PortableWorkflowStep.Review);
    }

    private void RecalculateSelectionSummary()
    {
        long selectedBytes = 0;
        int selectedCount = 0;

        foreach (CategoryCardViewModel category in Categories)
        {
            if (!category.IsSelected)
            {
                continue;
            }

            selectedBytes += category.SelectedReclaimableBytes;
            selectedCount++;
        }

        _selectedBytes = selectedBytes;
        _selectedCategoryCount = selectedCount;

        OnPropertyChanged(nameof(SelectedTotalText));
        OnPropertyChanged(nameof(CanCleanNow));
        OnPropertyChanged(nameof(ShowNothingSelectedHint));
        CleanCommand.RaiseCanExecuteChanged();
    }

    private void ApplyDriveSpace(DriveSpaceSnapshot snapshot)
    {
        _driveSpace = snapshot;
        OnPropertyChanged(nameof(DriveRoot));
        OnPropertyChanged(nameof(DriveUsedPercent));
        OnPropertyChanged(nameof(DriveUsedPercentText));
        OnPropertyChanged(nameof(DriveUsageBarColorKind));
        OnPropertyChanged(nameof(DriveFreeText));
        OnPropertyChanged(nameof(DriveUsedText));
        OnPropertyChanged(nameof(DriveTotalText));
    }

    private void SetWorkflowStep(PortableWorkflowStep step)
    {
        _currentStep = step;
        OnPropertyChanged(nameof(CurrentStep));
        OnPropertyChanged(nameof(IsReadyToScan));
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(IsReview));
        OnPropertyChanged(nameof(IsCleaning));
        OnPropertyChanged(nameof(IsSummary));
        OnPropertyChanged(nameof(ShowSafeCleanupActionBar));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ShowElapsedTime));
        OnPropertyChanged(nameof(Step1State));
        OnPropertyChanged(nameof(Step2State));
        OnPropertyChanged(nameof(Step3State));
        OnPropertyChanged(nameof(ProgressStatusText));
        OnPropertyChanged(nameof(CanCleanNow));
        OnPropertyChanged(nameof(ShowNothingSelectedHint));
        OnPropertyChanged(nameof(CanRelocateDevCaches));
        OnPropertyChanged(nameof(CanEmptyRecycleBinFull));
        OnPropertyChanged(nameof(CanToggleHibernation));
        RaiseWorkflowCommandStates();
    }

    private void SetSmartCleanFlowActive(bool isActive)
    {
        if (_isSmartCleanFlowActive == isActive)
        {
            return;
        }

        _isSmartCleanFlowActive = isActive;
        OnPropertyChanged(nameof(IsSmartCleanFlowActive));
        OnPropertyChanged(nameof(ProgressStatusText));
    }

    private void SetRelocatingDevCaches(bool isRelocating)
    {
        if (_isRelocatingDevCaches == isRelocating)
        {
            return;
        }

        _isRelocatingDevCaches = isRelocating;
        OnPropertyChanged(nameof(IsRelocatingDevCaches));
        NotifyBusyStateChanged();
    }

    private void SetDisablingHibernation(bool isDisabling)
    {
        if (_isDisablingHibernation == isDisabling)
        {
            return;
        }

        _isDisablingHibernation = isDisabling;
        OnPropertyChanged(nameof(IsDisablingHibernation));
        NotifyBusyStateChanged();
    }

    private void SetEmptyingRecycleBinFull(bool isEmptying)
    {
        if (_isEmptyingRecycleBinFull == isEmptying)
        {
            return;
        }

        _isEmptyingRecycleBinFull = isEmptying;
        OnPropertyChanged(nameof(IsEmptyingRecycleBinFull));
        NotifyBusyStateChanged();
    }

    private void NotifyBusyStateChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ShowElapsedTime));
        OnPropertyChanged(nameof(CanCleanNow));
        OnPropertyChanged(nameof(CanRelocateDevCaches));
        OnPropertyChanged(nameof(CanEmptyRecycleBinFull));
        OnPropertyChanged(nameof(CanToggleHibernation));
        RaiseWorkflowCommandStates();
    }

    private void ResetProgressState()
    {
        _activeProgressCategoryTitleKey = null;
        _progressPercent = 0d;
        _discoveredBytes = 0L;
        _bytesFreedSoFar = 0L;

        NotifyProgressChanged();
        OnPropertyChanged(nameof(DiscoveredTotalText));
        OnPropertyChanged(nameof(CleaningFreedSoFarText));
    }

    private void ResetCleanPhaseProgress()
    {
        _activeProgressCategoryTitleKey = null;
        _progressPercent = 0d;
        _bytesFreedSoFar = 0L;

        NotifyProgressChanged();
        OnPropertyChanged(nameof(CleaningFreedSoFarText));
    }

    private CancellationTokenSource BeginActiveOperation()
    {
        CancellationTokenSource cts = new();
        _activeOperationCts = cts;
        StartElapsedTimer();
        return cts;
    }

    private void EndActiveOperation(CancellationTokenSource completedCts)
    {
        StopElapsedTimer();
        if (ReferenceEquals(_activeOperationCts, completedCts))
        {
            _activeOperationCts = null;
        }

        RaiseWorkflowCommandStates();
    }

    private void StartElapsedTimer()
    {
        StopElapsedTimer();
        Interlocked.Exchange(ref _elapsedSeconds, 0);
        NotifyElapsedTimeChanged();

        SynchronizationContext? uiContext = SynchronizationContext.Current;
        Timer? createdTimer = null;
        createdTimer = new Timer(
            _ => DispatchElapsedTimerTick(createdTimer, uiContext),
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        _elapsedTimer = createdTimer;
        createdTimer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        OnPropertyChanged(nameof(ShowElapsedTime));
    }

    private void DispatchElapsedTimerTick(Timer? sourceTimer, SynchronizationContext? uiContext)
    {
        if (sourceTimer is null || !ReferenceEquals(_elapsedTimer, sourceTimer))
        {
            return;
        }

        if (uiContext is not null)
        {
            uiContext.Post(_ => ApplyElapsedTimerTick(sourceTimer), null);
            return;
        }

        ApplyElapsedTimerTick(sourceTimer);
    }

    private void ApplyElapsedTimerTick(Timer sourceTimer)
    {
        if (!ReferenceEquals(_elapsedTimer, sourceTimer))
        {
            return;
        }

        Interlocked.Increment(ref _elapsedSeconds);
        NotifyElapsedTimeChanged();
    }

    private void StopElapsedTimer()
    {
        Timer? activeTimer = Interlocked.Exchange(ref _elapsedTimer, null);
        activeTimer?.Dispose();
        OnPropertyChanged(nameof(ShowElapsedTime));
    }

    private void NotifyElapsedTimeChanged()
    {
        OnPropertyChanged(nameof(ElapsedSeconds));
        OnPropertyChanged(nameof(ElapsedTimeFormatted));
        OnPropertyChanged(nameof(ElapsedTimeText));
    }

    private void SetBlockedBrowsers(List<PortableCategoryScanItem> blockedBrowsers)
    {
        _blockedBrowserCategories = blockedBrowsers;
        NotifyBlockedBrowsersChanged();
    }

    private void NotifyBlockedBrowsersChanged()
    {
        OnPropertyChanged(nameof(HasBlockedBrowsersAfterClean));
        OnPropertyChanged(nameof(BlockedBrowserEstimatedBytes));
        OnPropertyChanged(nameof(BlockedBrowserNamesText));
        OnPropertyChanged(nameof(BrowserRetryBannerText));
        RetryBlockedBrowsersCommand.RaiseCanExecuteChanged();
    }

    private void NotifyRecycleBinFullPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasFullRecycleBinSection));
        OnPropertyChanged(nameof(RecycleBinTotalItemCount));
        OnPropertyChanged(nameof(RecycleBinTotalSizeBytes));
        OnPropertyChanged(nameof(RecycleBinTotalSizeText));
        OnPropertyChanged(nameof(RecycleBinSummaryText));
        OnPropertyChanged(nameof(RecycleBinRecentFileNames));
        OnPropertyChanged(nameof(HasRecycleBinRecentFileNames));
        OnPropertyChanged(nameof(CanEmptyRecycleBinFull));
        EmptyRecycleBinFullCommand.RaiseCanExecuteChanged();
    }

    private void NotifyHibernationPropertiesChanged()
    {
        OnPropertyChanged(nameof(IsHibernationEnabled));
        OnPropertyChanged(nameof(HibernationFileBytes));
        OnPropertyChanged(nameof(HibernationDescriptionText));
        OnPropertyChanged(nameof(HibernationToggleButtonText));
        OnPropertyChanged(nameof(CanToggleHibernation));
        OnPropertyChanged(nameof(ShowHibernationRequiresAdmin));
        ToggleHibernationCommand.RaiseCanExecuteChanged();
    }

    private void NotifyAdvancedExtraBytesChanged()
    {
        OnPropertyChanged(nameof(AdvancedExtraBytes));
        OnPropertyChanged(nameof(HasAdvancedExtraBytes));
        OnPropertyChanged(nameof(AdvancedExtraBytesBadgeText));
    }

    private void RaiseWorkflowCommandStates()
    {
        ElevateCommand.RaiseCanExecuteChanged();
        SmartCleanCommand.RaiseCanExecuteChanged();
        OpenAdvancedOptionsCommand.RaiseCanExecuteChanged();
        OpenSpaceInsightsCommand.RaiseCanExecuteChanged();
        BackToSimpleHomeCommand.RaiseCanExecuteChanged();
        RetryBlockedBrowsersCommand.RaiseCanExecuteChanged();
        EmptyRecycleBinFullCommand.RaiseCanExecuteChanged();
        ToggleHibernationCommand.RaiseCanExecuteChanged();
        ScanCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        CleanCommand.RaiseCanExecuteChanged();
        SelectDevRelocatorTabCommand.RaiseCanExecuteChanged();
        RelocateDevCachesCommand.RaiseCanExecuteChanged();

        foreach (SpaceInsightViewModel insight in SpaceInsights)
        {
            insight.RaiseCommandStatesChanged();
        }
    }

    private void SetWarningTransientNotice(string noticeKey, params object[] args)
    {
        _transientNoticeKey = noticeKey;
        _transientNoticeArgs = args;
        _transientNoticeTitleKeys = [];
        _isTransientNoticeSuccess = false;
        NotifyTransientNoticeChanged();
    }

    private void SetWarningTransientNoticeWithTitleKeys(string noticeKey, IReadOnlyList<string> titleKeys)
    {
        _transientNoticeKey = noticeKey;
        _transientNoticeArgs = [];
        _transientNoticeTitleKeys = titleKeys;
        _isTransientNoticeSuccess = false;
        NotifyTransientNoticeChanged();
    }

    private void SetSuccessTransientNotice(string noticeKey, params object[] args)
    {
        _transientNoticeKey = noticeKey;
        _transientNoticeArgs = args;
        _transientNoticeTitleKeys = [];
        _isTransientNoticeSuccess = true;
        NotifyTransientNoticeChanged();
    }

    private void ClearTransientNotice()
    {
        if (_transientNoticeKey is null)
        {
            return;
        }

        _transientNoticeKey = null;
        _transientNoticeArgs = [];
        _transientNoticeTitleKeys = [];
        _isTransientNoticeSuccess = false;
        NotifyTransientNoticeChanged();
    }

    private string FormatTransientNoticeText()
    {
        if (_transientNoticeKey is null)
        {
            return string.Empty;
        }

        if (_transientNoticeTitleKeys.Count > 0)
        {
            string localizedNames = string.Join(", ", _transientNoticeTitleKeys.Select(key => Loc[key]));
            return Loc.Format(_transientNoticeKey, localizedNames);
        }

        return FormatLocalizedMessage(_transientNoticeKey, _transientNoticeArgs);
    }

    private void NotifyTransientNoticeChanged()
    {
        OnPropertyChanged(nameof(TransientNoticeText));
        OnPropertyChanged(nameof(HasTransientNotice));
        OnPropertyChanged(nameof(IsTransientNoticeSuccess));
    }

    private void SetRelocationSuccessStatus(string statusKey, params object[] args)
    {
        _relocationStatusKey = statusKey;
        _relocationStatusArgs = args;
        _isRelocationStatusSuccess = true;
        NotifyRelocationStatusChanged();
    }

    private void SetRelocationErrorStatus(string statusKey, params object[] args)
    {
        _relocationStatusKey = statusKey;
        _relocationStatusArgs = args;
        _isRelocationStatusSuccess = false;
        NotifyRelocationStatusChanged();
    }

    private void ClearRelocationStatus()
    {
        if (_relocationStatusKey is null)
        {
            return;
        }

        _relocationStatusKey = null;
        _relocationStatusArgs = [];
        _isRelocationStatusSuccess = false;
        NotifyRelocationStatusChanged();
    }

    private void NotifyRelocationStatusChanged()
    {
        OnPropertyChanged(nameof(RelocationStatusMessage));
        OnPropertyChanged(nameof(HasRelocationStatus));
        OnPropertyChanged(nameof(IsRelocationStatusSuccess));
    }

    private void NotifySpaceInsightsChanged()
    {
        OnPropertyChanged(nameof(HasSpaceInsights));
        OnPropertyChanged(nameof(SpaceInsightsCount));
        OnPropertyChanged(nameof(ShowSpaceInsightsEmptyState));
    }

    private void NotifyDevRelocationPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasDevRelocationOpportunity));
        OnPropertyChanged(nameof(DevRelocationCurrentSizeText));
        OnPropertyChanged(nameof(DevRelocationDetectedRoots));
        OnPropertyChanged(nameof(HasDevRelocationBlockers));
        OnPropertyChanged(nameof(DevRelocationBlockedText));
        OnPropertyChanged(nameof(CanRelocateDevCaches));
        SelectDevRelocatorTabCommand.RaiseCanExecuteChanged();
        RelocateDevCachesCommand.RaiseCanExecuteChanged();
    }

    private void NotifyProgressChanged()
    {
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressPercentText));
        OnPropertyChanged(nameof(ProgressStatusText));
    }

    private void NotifyUsbStorageChanged()
    {
        OnPropertyChanged(nameof(IsReadOnlyUsbFallback));
        OnPropertyChanged(nameof(UsbStorageBadgeText));
    }

    private void NotifySummaryPropertiesChanged()
    {
        OnPropertyChanged(nameof(SummaryTotalBytesFreed));
        OnPropertyChanged(nameof(ShowSummaryFreedHeadline));
        OnPropertyChanged(nameof(ShowSummaryNothingFoundNote));
        OnPropertyChanged(nameof(FreeSpaceBeforeBytes));
        OnPropertyChanged(nameof(FreeSpaceAfterBytes));
        OnPropertyChanged(nameof(SummaryBeforeAfterText));
        OnPropertyChanged(nameof(SummaryFreedHeadline));
        OnPropertyChanged(nameof(SummaryFreeNowText));
        OnPropertyChanged(nameof(SummaryDetailsText));
        OnPropertyChanged(nameof(SummaryAuditPath));
        OnPropertyChanged(nameof(HasAuditPath));
        OnPropertyChanged(nameof(ShowSummaryAuditBox));
        OnPropertyChanged(nameof(SummaryAuditStatusText));
    }

    private string FormatLocalizedMessage(string? key, object[] args)
    {
        if (key is null)
        {
            return string.Empty;
        }

        return args.Length == 0
            ? Loc[key]
            : Loc.Format(key, args);
    }

    private string BuildProgressStatusText()
    {
        string localizedCategory = ResolveLocalizedKeyOrLiteral(_activeProgressCategoryTitleKey);
        if (IsScanning)
        {
            if (string.IsNullOrEmpty(localizedCategory))
            {
                return _isSmartCleanFlowActive
                    ? Loc[PortableTextKeys.SmartScanRunningStatus]
                    : Loc[PortableTextKeys.ScanButton];
            }

            return Loc.Format(PortableTextKeys.ScanningCategoryFormat, localizedCategory);
        }

        if (IsCleaning)
        {
            if (string.IsNullOrEmpty(localizedCategory))
            {
                return _isSmartCleanFlowActive
                    ? Loc[PortableTextKeys.SmartCleanRunningStatus]
                    : Loc[PortableTextKeys.CleanNowButton];
            }

            return Loc.Format(PortableTextKeys.CleaningCategoryFormat, localizedCategory);
        }

        return string.Empty;
    }

    private string ResolveLocalizedKeyOrLiteral(string? titleKey)
    {
        if (string.IsNullOrWhiteSpace(titleKey))
        {
            return string.Empty;
        }

        return LocalizationCatalog.English.ContainsKey(titleKey)
            ? Loc[titleKey]
            : titleKey;
    }

    private static double CalculateProgressPercent(int completed, int total) =>
        total <= 0 ? 0d : Math.Clamp((double)completed / total * 100d, 0d, 100d);

    private static string ResolveDriveUsageColorKind(double usedPercent) =>
        usedPercent >= RoseUsageThresholdPercent
            ? "Rose"
            : usedPercent >= AmberUsageThresholdPercent
                ? "Amber"
                : "Emerald";

    private static string FormatPercent(double percent) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round(percent):F0}%");

    private static IProgress<T> CreateContextAwareProgress<T>(Action<T> handler) =>
        SynchronizationContext.Current is not null
            ? new Progress<T>(handler)
            : new SynchronousProgress<T>(handler);

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T progress) => handler(progress);
    }
}
