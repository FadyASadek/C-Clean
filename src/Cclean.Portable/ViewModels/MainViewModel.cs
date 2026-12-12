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

    public bool TryRestartElevated()
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            UseShellExecute = true,
            Verb = "runas"
        };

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
    private string? _activeProgressCategoryTitleKey;
    private string? _transientNoticeKey;
    private object[] _transientNoticeArgs = [];
    private bool _isTransientNoticeSuccess;
    private InternalDriveCandidate? _selectedRelocationDrive;
    private string? _relocationStatusKey;
    private object[] _relocationStatusArgs = [];
    private bool _isRelocationStatusSuccess;
    private bool _isRelocatingDevCaches;
    private bool _isDisablingHibernation;
    private double _progressPercent;
    private long _discoveredBytes;
    private long _bytesFreedSoFar;
    private long _selectedBytes;
    private int _selectedCategoryCount;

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

    public bool IsReadOnlyUsbFallback =>
        _storageManager.IsReadOnlyFallback
        || _engine.IsReadOnlyUsbFallback
        || (_lastCleanResult?.IsReadOnlyFallback ?? false);

    public string UsbStorageBadgeText => IsReadOnlyUsbFallback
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

    public bool IsBusy => IsScanning || IsCleaning || _isRelocatingDevCaches || _isDisablingHibernation;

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
        }
    }

    public bool IsSafeCleanupTabActive => _activeReviewTab == PortableReviewTab.SafeCleanup;

    public bool IsSpaceInsightsTabActive => _activeReviewTab == PortableReviewTab.SpaceInsights;

    public bool IsDevRelocatorTabActive => _activeReviewTab == PortableReviewTab.DevRelocator;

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

    public string TransientNoticeText => FormatLocalizedMessage(_transientNoticeKey, _transientNoticeArgs);

    public bool HasTransientNotice => _transientNoticeKey is not null;

    public bool IsTransientNoticeSuccess => _isTransientNoticeSuccess;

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
        OnPropertyChanged(nameof(TransientNoticeText));
        OnPropertyChanged(nameof(DevRelocationBlockedText));
        OnPropertyChanged(nameof(RelocationStatusMessage));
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

    private async Task RunScanAsync()
    {
        PrepareOperationStep(PortableWorkflowStep.Scanning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableScanProgress> progress = CreateContextAwareProgress<PortableScanProgress>(OnScanProgress);

        try
        {
            PortableScanResult scanResult = await _engine.ScanAsync(progress, operationCts.Token);
            ApplyScanResult(scanResult);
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

        HashSet<string> selectedIds = CollectSelectedCategoryIds();
        HashSet<string> selectedSubItemIds = CollectSelectedSubItemIds();
        PrepareOperationStep(PortableWorkflowStep.Cleaning);

        using CancellationTokenSource operationCts = BeginActiveOperation();
        IProgress<PortableCleanProgress> progress = CreateContextAwareProgress<PortableCleanProgress>(OnCleanProgress);

        try
        {
            PortableCleanResult cleanResult = await _engine.CleanAsync(
                _lastScanResult,
                selectedIds,
                selectedSubItemIds,
                progress,
                operationCts.Token);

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

        bool confirmed = _confirmationPrompt.Confirm(
            Loc[PortableTextKeys.DisableHibernationButton],
            Loc.Format(PortableTextKeys.DisableHibernationConfirm, insight.SizeText));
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
            ApplyHibernationDisableOutcome(insight, result);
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

    private void ApplyHibernationDisableOutcome(SpaceInsightViewModel insight, HibernationDisableResult result)
    {
        if (!result.Succeeded)
        {
            SetWarningTransientNotice(PortableTextKeys.DisableHibernationFailed);
            return;
        }

        SpaceInsights.Remove(insight);
        NotifySpaceInsightsChanged();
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

    private void ApplyScanResult(PortableScanResult scanResult)
    {
        _lastScanResult = scanResult;
        _discoveredBytes = Math.Max(0L, scanResult.TotalReclaimableBytes);
        ApplyDriveSpace(scanResult.DriveSpace);
        RebuildCategoryCards(scanResult.Categories);
        RebuildSpaceInsights(scanResult.SpaceInsights, scanResult.IsElevated);
        RebuildHealthDiagnostics(scanResult.HealthDiagnostics);
        RebuildDevRelocationState(scanResult.DevRelocation);
        ActiveReviewTab = PortableReviewTab.SafeCleanup;
        OnPropertyChanged(nameof(DiscoveredTotalText));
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
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(Step1State));
        OnPropertyChanged(nameof(Step2State));
        OnPropertyChanged(nameof(Step3State));
        OnPropertyChanged(nameof(ProgressStatusText));
        OnPropertyChanged(nameof(CanCleanNow));
        OnPropertyChanged(nameof(ShowNothingSelectedHint));
        OnPropertyChanged(nameof(CanRelocateDevCaches));
        RaiseWorkflowCommandStates();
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

    private void NotifyBusyStateChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanCleanNow));
        OnPropertyChanged(nameof(CanRelocateDevCaches));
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

    private CancellationTokenSource BeginActiveOperation()
    {
        CancellationTokenSource cts = new();
        _activeOperationCts = cts;
        return cts;
    }

    private void EndActiveOperation(CancellationTokenSource completedCts)
    {
        if (ReferenceEquals(_activeOperationCts, completedCts))
        {
            _activeOperationCts = null;
        }

        RaiseWorkflowCommandStates();
    }

    private void RaiseWorkflowCommandStates()
    {
        ElevateCommand.RaiseCanExecuteChanged();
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
        _isTransientNoticeSuccess = false;
        NotifyTransientNoticeChanged();
    }

    private void SetSuccessTransientNotice(string noticeKey, params object[] args)
    {
        _transientNoticeKey = noticeKey;
        _transientNoticeArgs = args;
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
        _isTransientNoticeSuccess = false;
        NotifyTransientNoticeChanged();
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
        OnPropertyChanged(nameof(SummaryFreedHeadline));
        OnPropertyChanged(nameof(SummaryFreeNowText));
        OnPropertyChanged(nameof(SummaryDetailsText));
        OnPropertyChanged(nameof(SummaryAuditPath));
        OnPropertyChanged(nameof(HasAuditPath));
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
            return string.IsNullOrEmpty(localizedCategory)
                ? Loc[PortableTextKeys.ScanButton]
                : Loc.Format(PortableTextKeys.ScanningCategoryFormat, localizedCategory);
        }

        if (IsCleaning)
        {
            return string.IsNullOrEmpty(localizedCategory)
                ? Loc[PortableTextKeys.CleanNowButton]
                : Loc.Format(PortableTextKeys.CleaningCategoryFormat, localizedCategory);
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
