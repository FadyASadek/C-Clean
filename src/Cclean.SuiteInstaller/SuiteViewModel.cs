using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Cclean.SuiteInstaller;

public sealed record SuiteCliOptions(
    bool Silent,
    bool InstallCclean,
    bool InstallBatteryDoctor,
    bool CreateDesktopShortcuts,
    string? CcleanSetupPath,
    string? BatteryDoctorSetupPath,
    string? CcleanInstallDirectory,
    string? CcleanDataDirectory,
    string? BatteryDoctorInstallDirectory,
    string? BatteryDoctorDataDirectory,
    bool SkipShortcuts,
    bool SkipTask,
    bool SkipRegistry)
{
    public static SuiteCliOptions Default { get; } = new(
        Silent: false,
        InstallCclean: true,
        InstallBatteryDoctor: true,
        CreateDesktopShortcuts: true,
        CcleanSetupPath: null,
        BatteryDoctorSetupPath: null,
        CcleanInstallDirectory: null,
        CcleanDataDirectory: null,
        BatteryDoctorInstallDirectory: null,
        BatteryDoctorDataDirectory: null,
        SkipShortcuts: false,
        SkipTask: false,
        SkipRegistry: false);

    public static SuiteCliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        CliParseState state = new();
        CliArgumentCursor cursor = new(args);
        while (cursor.MoveNext())
        {
            ApplyArgument(cursor, state);
        }

        return state.Build();
    }

    public SuiteInstallRequest ToInstallRequest(string? suiteBaseDirectory = null) =>
        new()
        {
            InstallCclean = InstallCclean,
            InstallBatteryDoctor = InstallBatteryDoctor,
            CreateDesktopShortcuts = CreateDesktopShortcuts,
            CcleanSetupPath = CcleanSetupPath,
            BatteryDoctorSetupPath = BatteryDoctorSetupPath,
            CcleanInstallDirectory = CcleanInstallDirectory,
            CcleanDataDirectory = CcleanDataDirectory,
            BatteryDoctorInstallDirectory = BatteryDoctorInstallDirectory,
            BatteryDoctorDataDirectory = BatteryDoctorDataDirectory,
            SkipShortcuts = SkipShortcuts,
            SkipTask = SkipTask,
            SkipRegistry = SkipRegistry,
            SuiteBaseDirectory = suiteBaseDirectory
        };

    private static void ApplyArgument(CliArgumentCursor cursor, CliParseState state)
    {
        string token = cursor.Current.Trim();
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        if (TryApplyValueOption(cursor, state))
        {
            return;
        }

        ApplySwitchFlag(token, state);
    }

    private static bool TryApplyValueOption(CliArgumentCursor cursor, CliParseState state)
    {
        switch (cursor.OptionName.ToLowerInvariant())
        {
            case "--apps":
                ApplyAppsSelection(cursor.ReadRequiredOptionValue("--apps"), state);
                return true;
            case "--cclean-setup":
                state.CcleanSetupPath = cursor.ReadRequiredOptionValue("--cclean-setup");
                return true;
            case "--battery-doctor-setup":
                state.BatteryDoctorSetupPath = cursor.ReadRequiredOptionValue("--battery-doctor-setup");
                return true;
            case "--cclean-install-dir":
                state.CcleanInstallDirectory = cursor.ReadRequiredOptionValue("--cclean-install-dir");
                return true;
            case "--cclean-data-dir":
                state.CcleanDataDirectory = cursor.ReadRequiredOptionValue("--cclean-data-dir");
                return true;
            case "--battery-doctor-install-dir":
                state.BatteryDoctorInstallDirectory = cursor.ReadRequiredOptionValue("--battery-doctor-install-dir");
                return true;
            case "--battery-doctor-data-dir":
                state.BatteryDoctorDataDirectory = cursor.ReadRequiredOptionValue("--battery-doctor-data-dir");
                return true;
            default:
                return false;
        }
    }

    private static void ApplyAppsSelection(string appsArgument, CliParseState state)
    {
        string[] tokens = appsArgument.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            throw new ArgumentException("Option '--apps' requires at least one app identifier ('cclean' or 'battery-doctor').");
        }

        bool installCclean = false;
        bool installBatteryDoctor = false;
        foreach (string token in tokens)
        {
            switch (token.ToLowerInvariant())
            {
                case "cclean":
                case "c-clean":
                    installCclean = true;
                    break;
                case "battery-doctor":
                case "batterydoctor":
                    installBatteryDoctor = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown app identifier '{token}' in '--apps'. Expected 'cclean' or 'battery-doctor'.");
            }
        }

        state.InstallCclean = installCclean;
        state.InstallBatteryDoctor = installBatteryDoctor;
    }

    private static void ApplySwitchFlag(string flag, CliParseState state)
    {
        switch (flag.ToLowerInvariant())
        {
            case "--silent":
                state.Silent = true;
                break;
            case "--desktop-shortcut":
                state.CreateDesktopShortcuts = true;
                break;
            case "--no-desktop-shortcut":
                state.CreateDesktopShortcuts = false;
                break;
            case "--skip-shortcuts":
                state.SkipShortcuts = true;
                break;
            case "--skip-task":
                state.SkipTask = true;
                break;
            case "--skip-registry":
                state.SkipRegistry = true;
                break;
        }
    }

    private sealed class CliArgumentCursor(string[] args)
    {
        private int _index = -1;

        public string Current => args[_index];

        public bool MoveNext()
        {
            _index++;
            return _index < args.Length;
        }

        public string OptionName
        {
            get
            {
                string token = Current.Trim();
                int equalsIndex = token.IndexOf('=', StringComparison.Ordinal);
                return equalsIndex >= 0 ? token[..equalsIndex] : token;
            }
        }

        public string ReadRequiredOptionValue(string flagName)
        {
            string token = Current.Trim();
            string inlinePrefix = $"{flagName}=";
            if (token.StartsWith(inlinePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string inlineValue = token[inlinePrefix.Length..].Trim();
                return string.IsNullOrWhiteSpace(inlineValue)
                    ? throw new ArgumentException($"Option '{flagName}' requires a non-empty value.")
                    : inlineValue;
            }

            if (!MoveNext() || string.IsNullOrWhiteSpace(Current))
            {
                throw new ArgumentException($"Option '{flagName}' requires a value argument.");
            }

            string nextValue = Current.Trim();
            if (nextValue.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Option '{flagName}' requires a value argument before '{nextValue}'.");
            }

            return nextValue;
        }
    }

    private sealed class CliParseState
    {
        public bool Silent { get; set; }
        public bool InstallCclean { get; set; } = true;
        public bool InstallBatteryDoctor { get; set; } = true;
        public bool CreateDesktopShortcuts { get; set; } = true;
        public string? CcleanSetupPath { get; set; }
        public string? BatteryDoctorSetupPath { get; set; }
        public string? CcleanInstallDirectory { get; set; }
        public string? CcleanDataDirectory { get; set; }
        public string? BatteryDoctorInstallDirectory { get; set; }
        public string? BatteryDoctorDataDirectory { get; set; }
        public bool SkipShortcuts { get; set; }
        public bool SkipTask { get; set; }
        public bool SkipRegistry { get; set; }

        public SuiteCliOptions Build() =>
            new(
                Silent,
                InstallCclean,
                InstallBatteryDoctor,
                CreateDesktopShortcuts,
                CcleanSetupPath,
                BatteryDoctorSetupPath,
                CcleanInstallDirectory,
                CcleanDataDirectory,
                BatteryDoctorInstallDirectory,
                BatteryDoctorDataDirectory,
                SkipShortcuts,
                SkipTask,
                SkipRegistry);
    }
}

public sealed class SuiteViewModel : INotifyPropertyChanged
{
    private readonly SuiteInstallerEngine _engine;
    private readonly SuiteCliOptions _cliOptions;
    private readonly string? _suiteBaseDirectory;
    private readonly SuiteRelayCommand _setArabicCommand;
    private readonly SuiteRelayCommand _setEnglishCommand;
    private readonly SuiteRelayCommand _toggleLanguageCommand;
    private readonly SuiteAsyncRelayCommand _installCommand;
    private readonly SuiteRelayCommand _launchCcleanCommand;
    private readonly SuiteRelayCommand _launchBatteryDoctorCommand;
    private readonly SuiteRelayCommand _resetToReadyCommand;

    private readonly object _cancellationGate = new();
    private CancellationTokenSource? _activeInstallCancellation;
    private SuiteInstallProgress? _lastProgress;
    private SuiteInstallResult? _lastResult;
    private SuiteAppId? _failedLaunchApp;
    private string? _failedLaunchPath;
    private string? _ccleanInstalledExecutablePath;
    private string? _batteryDoctorInstalledExecutablePath;

    private bool _installCclean;
    private bool _installBatteryDoctor;
    private bool _createDesktopShortcuts;
    private bool _isReady = true;
    private bool _isInstalling;
    private bool _isCompleted;
    private bool _hasError;
    private double _progressPercent;
    private string _progressStatusText = string.Empty;
    private string _resultHeadline = string.Empty;
    private string _resultSubtitle = string.Empty;
    private string _errorDetails = string.Empty;
    private bool _ccleanInstalled;
    private bool _batteryDoctorInstalled;
    private bool _ccleanFailed;
    private bool _batteryDoctorFailed;
    private bool _showMissingInstallerNotice;
    private string _missingInstallerNoticeText = string.Empty;

    public SuiteViewModel(
        SuiteInstallerEngine? engine = null,
        SuiteLocalizationService? localization = null,
        SuiteCliOptions? cliOptions = null,
        string? suiteBaseDirectory = null)
    {
        _engine = engine ?? SuiteInstallerEngine.CreateDefault();
        Loc = localization ?? new SuiteLocalizationService();
        _cliOptions = cliOptions ?? SuiteCliOptions.Default;
        _suiteBaseDirectory = suiteBaseDirectory;

        _installCclean = _cliOptions.InstallCclean;
        _installBatteryDoctor = _cliOptions.InstallBatteryDoctor;
        _createDesktopShortcuts = _cliOptions.CreateDesktopShortcuts && !_cliOptions.SkipShortcuts;

        _setArabicCommand = new SuiteRelayCommand(() => Loc.SetLanguage(SuiteLanguage.Arabic));
        _setEnglishCommand = new SuiteRelayCommand(() => Loc.SetLanguage(SuiteLanguage.English));
        _toggleLanguageCommand = new SuiteRelayCommand(() => Loc.ToggleLanguage());
        _installCommand = new SuiteAsyncRelayCommand(() => InstallAsync(), () => CanInstall);
        _launchCcleanCommand = new SuiteRelayCommand(
            () => LaunchInstalledApp(SuiteAppId.Cclean, _ccleanInstalledExecutablePath),
            () => CcleanInstalled);
        _launchBatteryDoctorCommand = new SuiteRelayCommand(
            () => LaunchInstalledApp(SuiteAppId.BatteryDoctor, _batteryDoctorInstalledExecutablePath),
            () => BatteryDoctorInstalled);
        _resetToReadyCommand = new SuiteRelayCommand(ResetToReady, () => !IsInstalling);

        Loc.LanguageChanged += OnLanguageChanged;
        RefreshMissingInstallerNotice();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SuiteLocalizationService Loc { get; }

    public ICommand SetArabicCommand => _setArabicCommand;

    public ICommand SetEnglishCommand => _setEnglishCommand;

    public ICommand ToggleLanguageCommand => _toggleLanguageCommand;

    public ICommand InstallCommand => _installCommand;

    public ICommand LaunchCcleanCommand => _launchCcleanCommand;

    public ICommand LaunchBatteryDoctorCommand => _launchBatteryDoctorCommand;

    public ICommand ResetToReadyCommand => _resetToReadyCommand;

    public bool InstallCclean
    {
        get => _installCclean;
        set
        {
            if (SetField(ref _installCclean, value))
            {
                NotifySelectionStateChanged();
            }
        }
    }

    public bool InstallBatteryDoctor
    {
        get => _installBatteryDoctor;
        set
        {
            if (SetField(ref _installBatteryDoctor, value))
            {
                NotifySelectionStateChanged();
            }
        }
    }

    public bool CreateDesktopShortcuts
    {
        get => _createDesktopShortcuts;
        set => SetField(ref _createDesktopShortcuts, value);
    }

    public bool IsDesktopShortcutToggleEnabled => !IsInstalling && !IsCompleted && !_cliOptions.SkipShortcuts;

    public bool HasSelectedApps => InstallCclean || InstallBatteryDoctor;

    public bool CanInstall => HasSelectedApps && !IsInstalling;

    public bool ShowSelectAtLeastOneHint => !HasSelectedApps && !IsInstalling && !IsCompleted;

    public bool CanCloseWindow => !IsInstalling;

    public bool ShowRetryButton => IsCompleted && HasError;

    public bool HasErrorDetails => !string.IsNullOrWhiteSpace(ErrorDetails);

    public bool ShowCcleanOutcome => IsCompleted && (CcleanInstalled || CcleanFailed);

    public bool ShowBatteryDoctorOutcome => IsCompleted && (BatteryDoctorInstalled || BatteryDoctorFailed);

    public bool IsReady
    {
        get => _isReady;
        private set => SetField(ref _isReady, value);
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (SetField(ref _isInstalling, value))
            {
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(ShowSelectAtLeastOneHint));
                OnPropertyChanged(nameof(IsDesktopShortcutToggleEnabled));
                OnPropertyChanged(nameof(CanCloseWindow));
                RefreshCommandStates();
            }
        }
    }

    public bool IsCompleted
    {
        get => _isCompleted;
        private set
        {
            if (SetField(ref _isCompleted, value))
            {
                OnPropertyChanged(nameof(ShowSelectAtLeastOneHint));
                OnPropertyChanged(nameof(IsDesktopShortcutToggleEnabled));
                OnPropertyChanged(nameof(ShowRetryButton));
                OnPropertyChanged(nameof(ShowCcleanOutcome));
                OnPropertyChanged(nameof(ShowBatteryDoctorOutcome));
            }
        }
    }

    public bool HasError
    {
        get => _hasError;
        private set
        {
            if (SetField(ref _hasError, value))
            {
                OnPropertyChanged(nameof(ShowRetryButton));
            }
        }
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetField(ref _progressPercent, value);
    }

    public string ProgressStatusText
    {
        get => _progressStatusText;
        private set => SetField(ref _progressStatusText, value);
    }

    public string ResultHeadline
    {
        get => _resultHeadline;
        private set => SetField(ref _resultHeadline, value);
    }

    public string ResultSubtitle
    {
        get => _resultSubtitle;
        private set => SetField(ref _resultSubtitle, value);
    }

    public string ErrorDetails
    {
        get => _errorDetails;
        private set
        {
            if (SetField(ref _errorDetails, value))
            {
                OnPropertyChanged(nameof(HasErrorDetails));
            }
        }
    }

    public bool CcleanInstalled
    {
        get => _ccleanInstalled;
        private set
        {
            if (SetField(ref _ccleanInstalled, value))
            {
                OnPropertyChanged(nameof(ShowCcleanOutcome));
                _launchCcleanCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool BatteryDoctorInstalled
    {
        get => _batteryDoctorInstalled;
        private set
        {
            if (SetField(ref _batteryDoctorInstalled, value))
            {
                OnPropertyChanged(nameof(ShowBatteryDoctorOutcome));
                _launchBatteryDoctorCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CcleanFailed
    {
        get => _ccleanFailed;
        private set
        {
            if (SetField(ref _ccleanFailed, value))
            {
                OnPropertyChanged(nameof(ShowCcleanOutcome));
            }
        }
    }

    public bool BatteryDoctorFailed
    {
        get => _batteryDoctorFailed;
        private set
        {
            if (SetField(ref _batteryDoctorFailed, value))
            {
                OnPropertyChanged(nameof(ShowBatteryDoctorOutcome));
            }
        }
    }

    public bool ShowMissingInstallerNotice
    {
        get => _showMissingInstallerNotice;
        private set => SetField(ref _showMissingInstallerNotice, value);
    }

    public string MissingInstallerNoticeText
    {
        get => _missingInstallerNoticeText;
        private set => SetField(ref _missingInstallerNoticeText, value);
    }

    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!CanInstall)
        {
            return;
        }

        BeginInstallationState();

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_cancellationGate)
        {
            _activeInstallCancellation = linkedCts;
        }

        try
        {
            SuiteInstallRequest request = BuildInstallRequest();
            IProgress<SuiteInstallProgress> progress = new ContextAwareProgress<SuiteInstallProgress>(ApplyProgress);
            SuiteInstallResult outcome = await _engine
                .InstallSelectedAsync(request, progress, linkedCts.Token)
                .ConfigureAwait(true);

            ApplyInstallResult(outcome);
        }
        catch (OperationCanceledException)
        {
            ResetToReady();
        }
        finally
        {
            lock (_cancellationGate)
            {
                if (ReferenceEquals(_activeInstallCancellation, linkedCts))
                {
                    _activeInstallCancellation = null;
                }
            }
        }
    }

    public void CancelActiveInstallation()
    {
        lock (_cancellationGate)
        {
            _activeInstallCancellation?.Cancel();
        }
    }

    private void BeginInstallationState()
    {
        _lastProgress = null;
        _lastResult = null;
        _failedLaunchApp = null;
        _failedLaunchPath = null;
        _ccleanInstalledExecutablePath = null;
        _batteryDoctorInstalledExecutablePath = null;

        IsReady = false;
        IsCompleted = false;
        HasError = false;
        CcleanInstalled = false;
        BatteryDoctorInstalled = false;
        CcleanFailed = false;
        BatteryDoctorFailed = false;
        ErrorDetails = string.Empty;
        ResultHeadline = string.Empty;
        ResultSubtitle = string.Empty;
        ProgressPercent = 10;
        ProgressStatusText = Loc[SuiteTextKeys.InstallingHeadline];
        IsInstalling = true;
    }

    private void ApplyProgress(SuiteInstallProgress progress)
    {
        _lastProgress = progress;
        if (progress.TotalSteps > 0)
        {
            ProgressPercent = Math.Round(((progress.CompletedSteps + 0.25) / progress.TotalSteps) * 100.0);
            ProgressStatusText = FormatProgressStatus(progress);
        }
    }

    private void ApplyInstallResult(SuiteInstallResult outcome)
    {
        _lastResult = outcome;
        foreach (SuiteAppInstallOutcome appOutcome in outcome.AppOutcomes)
        {
            RecordAppOutcome(appOutcome);
        }

        ProgressPercent = 100;
        HasError = !outcome.AllSucceeded;
        IsInstalling = false;
        IsCompleted = true;
        IsReady = false;
        RefreshResultCopy();
        RefreshCommandStates();
    }

    private void RecordAppOutcome(SuiteAppInstallOutcome appOutcome)
    {
        if (appOutcome.AppId == SuiteAppId.Cclean)
        {
            CcleanInstalled = appOutcome.Succeeded;
            CcleanFailed = !appOutcome.Succeeded;
            _ccleanInstalledExecutablePath = appOutcome.Succeeded ? appOutcome.InstalledExecutablePath : null;
            return;
        }

        BatteryDoctorInstalled = appOutcome.Succeeded;
        BatteryDoctorFailed = !appOutcome.Succeeded;
        _batteryDoctorInstalledExecutablePath = appOutcome.Succeeded ? appOutcome.InstalledExecutablePath : null;
    }

    private void LaunchInstalledApp(SuiteAppId appId, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return;
        }

        if (_engine.TryLaunchApp(executablePath))
        {
            if (_failedLaunchApp is not null)
            {
                _failedLaunchApp = null;
                _failedLaunchPath = null;
                HasError = _lastResult is not null && !_lastResult.AllSucceeded;
                RefreshResultCopy();
            }

            return;
        }

        _failedLaunchApp = appId;
        _failedLaunchPath = executablePath;
        HasError = true;
        ErrorDetails = Loc.Format(SuiteTextKeys.LaunchFailedFormat, GetAppDisplayName(appId), executablePath);
    }

    private void ResetToReady()
    {
        _lastProgress = null;
        _lastResult = null;
        _failedLaunchApp = null;
        _failedLaunchPath = null;

        IsInstalling = false;
        IsCompleted = false;
        HasError = false;
        ProgressPercent = 0;
        ProgressStatusText = string.Empty;
        ResultHeadline = string.Empty;
        ResultSubtitle = string.Empty;
        ErrorDetails = string.Empty;
        IsReady = true;
        RefreshMissingInstallerNotice();
        RefreshCommandStates();
    }

    private SuiteInstallRequest BuildInstallRequest() =>
        _cliOptions.ToInstallRequest(_suiteBaseDirectory) with
        {
            InstallCclean = InstallCclean,
            InstallBatteryDoctor = InstallBatteryDoctor,
            CreateDesktopShortcuts = CreateDesktopShortcuts
        };

    private void NotifySelectionStateChanged()
    {
        OnPropertyChanged(nameof(HasSelectedApps));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ShowSelectAtLeastOneHint));
        RefreshMissingInstallerNotice();
        _installCommand.RaiseCanExecuteChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshMissingInstallerNotice();

        if (IsInstalling)
        {
            ProgressStatusText = _lastProgress is not null
                ? FormatProgressStatus(_lastProgress)
                : Loc[SuiteTextKeys.InstallingHeadline];
        }

        if (IsCompleted)
        {
            RefreshResultCopy();
        }
    }

    private void RefreshMissingInstallerNotice()
    {
        if (!IsReady || !HasSelectedApps)
        {
            ShowMissingInstallerNotice = false;
            MissingInstallerNoticeText = string.Empty;
            return;
        }

        SuiteInstallRequest previewRequest = BuildInstallRequest();
        List<string> missingApps = new(2);
        if (InstallCclean && !_engine.IsPayloadAvailable(SuiteAppId.Cclean, previewRequest))
        {
            missingApps.Add(GetAppDisplayName(SuiteAppId.Cclean));
        }

        if (InstallBatteryDoctor && !_engine.IsPayloadAvailable(SuiteAppId.BatteryDoctor, previewRequest))
        {
            missingApps.Add(GetAppDisplayName(SuiteAppId.BatteryDoctor));
        }

        ShowMissingInstallerNotice = missingApps.Count > 0;
        MissingInstallerNoticeText = missingApps.Count > 0
            ? Loc.Format(SuiteTextKeys.MissingInstallerNoticeFormat, string.Join(", ", missingApps))
            : string.Empty;
    }

    private void RefreshResultCopy()
    {
        if (_lastResult is null)
        {
            return;
        }

        if (_lastResult.AllSucceeded)
        {
            ResultHeadline = Loc[SuiteTextKeys.CompletedHeadline];
            ResultSubtitle = Loc[SuiteTextKeys.CompletedSubtitle];
            ErrorDetails = FormatLaunchErrorIfPresent();
            return;
        }

        bool anySucceeded = _lastResult.AppOutcomes.Any(outcome => outcome.Succeeded);
        ResultHeadline = Loc[anySucceeded ? SuiteTextKeys.PartialCompletedHeadline : SuiteTextKeys.FailedHeadline];
        ResultSubtitle = Loc[anySucceeded ? SuiteTextKeys.PartialCompletedSubtitle : SuiteTextKeys.FailedSubtitle];
        ErrorDetails = BuildFormattedErrorSummary(_lastResult.AppOutcomes);
    }

    private string BuildFormattedErrorSummary(IReadOnlyList<SuiteAppInstallOutcome> outcomes)
    {
        List<string> lines = [];
        foreach (SuiteAppInstallOutcome outcome in outcomes)
        {
            if (outcome.Succeeded)
            {
                continue;
            }

            string appName = GetAppDisplayName(outcome.AppId);
            string line = string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                ? Loc.Format(SuiteTextKeys.StepFailedNoDetailFormat, appName, outcome.ExitCode)
                : Loc.Format(SuiteTextKeys.StepFailedFormat, appName, outcome.ExitCode, outcome.ErrorMessage);
            lines.Add(line);
        }

        string launchError = FormatLaunchErrorIfPresent();
        if (!string.IsNullOrWhiteSpace(launchError))
        {
            lines.Add(launchError);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private string FormatLaunchErrorIfPresent()
    {
        if (_failedLaunchApp is null || string.IsNullOrWhiteSpace(_failedLaunchPath))
        {
            return string.Empty;
        }

        return Loc.Format(SuiteTextKeys.LaunchFailedFormat, GetAppDisplayName(_failedLaunchApp.Value), _failedLaunchPath);
    }

    private string FormatProgressStatus(SuiteInstallProgress progress) =>
        Loc.Format(
            SuiteTextKeys.InstallingProgressFormat,
            GetAppDisplayName(progress.CurrentApp),
            progress.CompletedSteps + 1,
            progress.TotalSteps);

    private string GetAppDisplayName(SuiteAppId appId) =>
        Loc[appId == SuiteAppId.Cclean ? SuiteTextKeys.CcleanName : SuiteTextKeys.BatteryDoctorName];

    private void RefreshCommandStates()
    {
        _installCommand.RaiseCanExecuteChanged();
        _launchCcleanCommand.RaiseCanExecuteChanged();
        _launchBatteryDoctorCommand.RaiseCanExecuteChanged();
        _resetToReadyCommand.RaiseCanExecuteChanged();
    }

    private bool SetField<T>(ref T field, T newValue, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, newValue))
        {
            return false;
        }

        field = newValue;
        OnPropertyChanged(propertyName!);
        return true;
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private sealed class ContextAwareProgress<T>(Action<T> handler) : IProgress<T>
    {
        private readonly SynchronizationContext? _capturedContext = SynchronizationContext.Current;

        public void Report(T value)
        {
            if (_capturedContext is null || ReferenceEquals(SynchronizationContext.Current, _capturedContext))
            {
                handler(value);
                return;
            }

            _capturedContext.Post(static state =>
            {
                (Action<T> callback, T reportedProgress) = ((Action<T>, T))state!;
                callback(reportedProgress);
            }, (handler, value));
        }
    }
}

internal sealed class SuiteRelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        execute();
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class SuiteAsyncRelayCommand(Func<Task> executeAsync, Func<bool>? canExecute = null) : ICommand
{
    private bool _isExecuting;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_isExecuting && (canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter) => await ExecuteAsync();

    public async Task ExecuteAsync()
    {
        if (!CanExecute(null))
        {
            return;
        }

        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await executeAsync();
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
