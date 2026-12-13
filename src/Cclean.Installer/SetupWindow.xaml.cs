using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Cclean.Installer;

public partial class SetupWindow : Window
{
    private readonly InstallerCliOptions _cliOptions;
    private readonly InstallerEngine _engine;
    private readonly string _installDirectory;
    private readonly string _dataDirectory;
    private readonly CancellationTokenSource _lifetimeCancellation = new();

    private bool _isArabic;
    private bool _isBusy;
    private bool _operationCompleted;
    private InstallOperationResult? _completedOutcome;
    private StatusBannerTone _currentStatusTone = StatusBannerTone.None;
    private string? _errorDetailText;

    public SetupWindow(InstallerCliOptions cliOptions, InstallerEngine engine)
    {
        ArgumentNullException.ThrowIfNull(cliOptions);
        ArgumentNullException.ThrowIfNull(engine);

        _cliOptions = cliOptions;
        _engine = engine;
        _isArabic = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("ar", StringComparison.OrdinalIgnoreCase);

        InstallerOptions previewOptions = cliOptions.ToInstallerOptions(Environment.ProcessPath);
        _installDirectory = previewOptions.InstallDirectory;
        _dataDirectory = previewOptions.DataDirectory;

        InitializeComponent();
        InitializeControlsFromOptions(previewOptions);
        ApplyLanguageAndMode();
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCancellation.Cancel();
        _lifetimeCancellation.Dispose();
        base.OnClosed(e);
    }

    private void InitializeControlsFromOptions(InstallerOptions options)
    {
        InstallPathValueText.Text = _installDirectory;
        DataPathValueText.Text = _dataDirectory;
        UninstallLocationValueText.Text = _installDirectory;
        UninstallDataValueText.Text = _dataDirectory;

        DesktopShortcutCheckBox.IsChecked = options.CreateDesktopShortcut && !options.SkipShortcuts;
        DesktopShortcutCheckBox.IsEnabled = !options.SkipShortcuts;
        ScheduledTaskCheckBox.IsChecked = options.RegisterScheduledTask && !options.SkipScheduledTask;
        ScheduledTaskCheckBox.IsEnabled = !options.SkipScheduledTask;
        PurgeDataCheckBox.IsChecked = options.PurgeUserDataOnUninstall;
    }

    private void OnLanguageToggleClicked(object sender, RoutedEventArgs e)
    {
        _isArabic = !_isArabic;
        ApplyLanguageAndMode();
    }

    private async void OnPrimaryActionClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _operationCompleted)
        {
            return;
        }

        SetBusyState(isBusy: true);
        ShowStatusBanner(StatusBannerTone.Working, detailText: null);

        try
        {
            InstallerOptions options = BuildOptionsFromUi();
            InstallOperationResult outcome = _cliOptions.IsUninstall
                ? await _engine.UninstallAsync(options, _lifetimeCancellation.Token)
                : await _engine.InstallAsync(options, _lifetimeCancellation.Token);

            ApplyOperationOutcome(outcome);
        }
        catch (OperationCanceledException)
        {
            SetBusyState(isBusy: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _operationCompleted = false;
            SetBusyState(isBusy: false);
            ShowStatusBanner(StatusBannerTone.Failed, ex.Message);
        }
    }

    private void OnLaunchAppClicked(object sender, RoutedEventArgs e)
    {
        string? executablePath = _completedOutcome?.InstalledExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            ShowStatusBanner(StatusBannerTone.Failed, executablePath ?? InstallerEngine.InstalledAppExecutableName);
            return;
        }

        try
        {
            ProcessStartInfo startInfo = new(executablePath)
            {
                UseShellExecute = true,
                WorkingDirectory = _installDirectory
            };
            Process.Start(startInfo);
            Close();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowStatusBanner(StatusBannerTone.Failed, ex.Message);
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (!_isBusy)
        {
            Close();
        }
    }

    private InstallerOptions BuildOptionsFromUi()
    {
        InstallerOptions baseOptions = _cliOptions.ToInstallerOptions(Environment.ProcessPath);
        return baseOptions with
        {
            CreateDesktopShortcut = DesktopShortcutCheckBox.IsChecked == true,
            RegisterScheduledTask = ScheduledTaskCheckBox.IsChecked == true,
            PurgeUserDataOnUninstall = PurgeDataCheckBox.IsChecked == true
        };
    }

    private void ApplyOperationOutcome(InstallOperationResult outcome)
    {
        SetBusyState(isBusy: false);

        if (!outcome.Succeeded)
        {
            ShowStatusBanner(StatusBannerTone.Failed, outcome.ErrorMessage ?? outcome.SummaryMessage);
            return;
        }

        _operationCompleted = true;
        _completedOutcome = outcome;
        DisableOptionCheckboxes();

        PrimaryActionButton.Visibility = Visibility.Collapsed;
        LaunchAppButton.Visibility = _cliOptions.IsUninstall ? Visibility.Collapsed : Visibility.Visible;

        ShowStatusBanner(StatusBannerTone.Succeeded, detailText: null);
        ApplyButtonLabels();
    }

    private void SetBusyState(bool isBusy)
    {
        _isBusy = isBusy;
        PrimaryActionButton.IsEnabled = !isBusy;
        CloseButton.IsEnabled = !isBusy;
        LanguageToggleButton.IsEnabled = !isBusy;

        if (!_operationCompleted)
        {
            DesktopShortcutCheckBox.IsEnabled = !isBusy && !_cliOptions.SkipShortcuts;
            ScheduledTaskCheckBox.IsEnabled = !isBusy && !_cliOptions.SkipTask;
            PurgeDataCheckBox.IsEnabled = !isBusy;
        }
    }

    private void DisableOptionCheckboxes()
    {
        DesktopShortcutCheckBox.IsEnabled = false;
        ScheduledTaskCheckBox.IsEnabled = false;
        PurgeDataCheckBox.IsEnabled = false;
    }

    private void ApplyLanguageAndMode()
    {
        SetupTextCatalog strings = _isArabic ? SetupTextCatalog.Arabic : SetupTextCatalog.English;
        FlowDirection = _isArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        Title = _cliOptions.IsUninstall ? strings.UninstallWindowTitle : strings.InstallWindowTitle;
        HeaderTitleText.Text = strings.AppTitle;
        HeaderSubtitleText.Text = _cliOptions.IsUninstall ? strings.UninstallSubtitle : strings.InstallSubtitle;

        InstallPanel.Visibility = _cliOptions.IsUninstall ? Visibility.Collapsed : Visibility.Visible;
        UninstallPanel.Visibility = _cliOptions.IsUninstall ? Visibility.Visible : Visibility.Collapsed;

        ApplyInstallCopy(strings);
        ApplyUninstallCopy(strings);
        ApplyButtonLabels();
        RefreshVisibleStatusBanner();
    }

    private void ApplyInstallCopy(SetupTextCatalog strings)
    {
        InstallLeadText.Text = strings.InstallLead;
        InstallPathLabelText.Text = strings.InstallLocationLabel;
        DataPathLabelText.Text = strings.DataLocationLabel;
        DesktopShortcutCheckText.Text = strings.DesktopShortcutOption;
        ScheduledTaskCheckText.Text = strings.ScheduledTaskOption;
        ScheduledTaskHintText.Text = strings.ScheduledTaskHint;
    }

    private void ApplyUninstallCopy(SetupTextCatalog strings)
    {
        UninstallLeadText.Text = strings.UninstallLead;
        UninstallLocationLabelText.Text = strings.InstallLocationLabel;
        UninstallDataLabelText.Text = strings.PreservedDataLabel;
        PurgeDataCheckText.Text = strings.PurgeDataOption;
        PurgeDataHintText.Text = strings.PurgeDataHint;
    }

    private void ApplyButtonLabels()
    {
        SetupTextCatalog strings = _isArabic ? SetupTextCatalog.Arabic : SetupTextCatalog.English;

        PrimaryActionButton.Style = (Style)FindResource(
            _cliOptions.IsUninstall ? "DangerRoseButtonStyle" : "PrimaryEmeraldButtonStyle");
        PrimaryActionButton.Content = _cliOptions.IsUninstall ? strings.UninstallButton : strings.InstallButton;
        LaunchAppButton.Content = strings.LaunchButton;
        CloseButton.Content = _operationCompleted ? strings.CloseButton : strings.CancelButton;
    }

    private void ShowStatusBanner(StatusBannerTone tone, string? detailText)
    {
        _currentStatusTone = tone;
        _errorDetailText = detailText;
        RefreshVisibleStatusBanner();
    }

    private void RefreshVisibleStatusBanner()
    {
        if (_currentStatusTone == StatusBannerTone.None)
        {
            StatusBanner.Visibility = Visibility.Collapsed;
            return;
        }

        SetupTextCatalog strings = _isArabic ? SetupTextCatalog.Arabic : SetupTextCatalog.English;
        StatusBanner.Visibility = Visibility.Visible;
        OperationProgressBar.Visibility = _currentStatusTone == StatusBannerTone.Working
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyStatusBannerColors(_currentStatusTone);
        StatusTitleText.Text = ResolveStatusTitle(_currentStatusTone, strings);

        string? detailText = ResolveStatusDetail(_currentStatusTone, strings);
        bool hasDetail = !string.IsNullOrWhiteSpace(detailText);
        StatusDetailText.Text = detailText ?? string.Empty;
        StatusDetailText.Visibility = hasDetail ? Visibility.Visible : Visibility.Collapsed;
    }

    private string? ResolveStatusDetail(StatusBannerTone tone, SetupTextCatalog strings) =>
        tone switch
        {
            StatusBannerTone.Succeeded when _cliOptions.IsUninstall =>
                _completedOutcome?.DataPurged == true ? strings.DataPurgedNote : strings.DataPreservedNote,
            StatusBannerTone.Succeeded => $"\u2066{_installDirectory}\u2069",
            StatusBannerTone.Failed => _errorDetailText,
            _ => null
        };

    private void ApplyStatusBannerColors(StatusBannerTone tone)
    {
        (string backgroundKey, string borderKey) = tone switch
        {
            StatusBannerTone.Succeeded => ("EmeraldTintBrush", "EmeraldBorderBrush"),
            StatusBannerTone.Failed => ("RoseTintBrush", "RoseBorderBrush"),
            _ => ("SkyTintBrush", "SkyBorderBrush")
        };

        StatusBanner.Background = (Brush)FindResource(backgroundKey);
        StatusBanner.BorderBrush = (Brush)FindResource(borderKey);
    }

    private string ResolveStatusTitle(StatusBannerTone tone, SetupTextCatalog strings) =>
        (tone, _cliOptions.IsUninstall) switch
        {
            (StatusBannerTone.Working, false) => strings.InstallingStatus,
            (StatusBannerTone.Working, true) => strings.UninstallingStatus,
            (StatusBannerTone.Succeeded, false) => strings.InstallSuccessStatus,
            (StatusBannerTone.Succeeded, true) => strings.UninstallSuccessStatus,
            (StatusBannerTone.Failed, false) => strings.InstallFailedStatus,
            _ => strings.UninstallFailedStatus
        };

    private enum StatusBannerTone
    {
        None,
        Working,
        Succeeded,
        Failed
    }

    private sealed record SetupTextCatalog(
        string AppTitle,
        string InstallWindowTitle,
        string UninstallWindowTitle,
        string InstallSubtitle,
        string UninstallSubtitle,
        string InstallLead,
        string UninstallLead,
        string InstallLocationLabel,
        string DataLocationLabel,
        string PreservedDataLabel,
        string DesktopShortcutOption,
        string ScheduledTaskOption,
        string ScheduledTaskHint,
        string PurgeDataOption,
        string PurgeDataHint,
        string InstallButton,
        string UninstallButton,
        string LaunchButton,
        string CancelButton,
        string CloseButton,
        string InstallingStatus,
        string UninstallingStatus,
        string InstallSuccessStatus,
        string UninstallSuccessStatus,
        string InstallFailedStatus,
        string UninstallFailedStatus,
        string DataPreservedNote,
        string DataPurgedNote)
    {
        public static SetupTextCatalog English { get; } = new(
            AppTitle: "C-Clean",
            InstallWindowTitle: "C-Clean Setup",
            UninstallWindowTitle: "Uninstall C-Clean",
            InstallSubtitle: "Per-User Desktop Setup  •  v4.1.1  •  No Admin Required",
            UninstallSubtitle: "Remove Application  •  v4.1.1",
            InstallLead: "Install C-Clean for your Windows account with smart safe disk cleaning, Space Inspector, and zero resident RAM footprint.",
            UninstallLead: "Remove C-Clean, its shortcuts, Apps & Features entry, and automatic background health-check registration from your account.",
            InstallLocationLabel: "INSTALL LOCATION",
            DataLocationLabel: "SETTINGS, LOGS & DATABASE LOCATION",
            PreservedDataLabel: "SAVED C-CLEAN DATA LOCATION",
            DesktopShortcutOption: "Create Desktop shortcut",
            ScheduledTaskOption: "Enable automatic background Space Guard health checks (No Admin required)",
            ScheduledTaskHint: "Runs silently at Windows sign-in (skipping rapid < 24h reboots) with optional 3-day periodic refresh to monitor free disk space, then exits immediately.",
            PurgeDataOption: "Also delete saved C-Clean data (cclean.db, settings.json, logs)",
            PurgeDataHint: "Leave unchecked to keep your history database, settings, and logs if you reinstall later.",
            InstallButton: "Install",
            UninstallButton: "Uninstall",
            LaunchButton: "Launch C-Clean",
            CancelButton: "Cancel",
            CloseButton: "Close",
            InstallingStatus: "Installing C-Clean...",
            UninstallingStatus: "Uninstalling C-Clean...",
            InstallSuccessStatus: "C-Clean was installed successfully.",
            UninstallSuccessStatus: "C-Clean has been uninstalled.",
            InstallFailedStatus: "Installation failed. Partial changes were rolled back.",
            UninstallFailedStatus: "Uninstallation could not be completed.",
            DataPreservedNote: "Your saved C-Clean data (cclean.db, settings.json, logs) was preserved.",
            DataPurgedNote: "Saved C-Clean data was permanently deleted.");

        public static SetupTextCatalog Arabic { get; } = new(
            AppTitle: "C-Clean",
            InstallWindowTitle: "تثبيت \u2066C-Clean\u2069",
            UninstallWindowTitle: "إزالة تثبيت \u2066C-Clean\u2069",
            InstallSubtitle: "تثبيت للمستخدم الحالي  •  الإصدار \u20664.1.1\u2069  •  بدون صلاحيات مسؤول",
            UninstallSubtitle: "إزالة البرنامج  •  الإصدار \u20664.1.1\u2069",
            InstallLead: "تثبيت \u2066C-Clean\u2069 لحساب ويندوز الخاص بك مع التنظيف الذكي الآمن وفاحص المساحة بدون استهلاك ذاكرة في الخلفية.",
            UninstallLead: "إزالة برنامج \u2066C-Clean\u2069 والاختصارات وإدخال البرامج وتسجيل الفحص التلقائي في الخلفية من حسابك.",
            InstallLocationLabel: "مسار التثبيت",
            DataLocationLabel: "مسار الإعدادات والسجلات وقاعدة البيانات",
            PreservedDataLabel: "مسار بيانات \u2066C-Clean\u2069 المحفوظة",
            DesktopShortcutOption: "إنشاء اختصار على سطح المكتب",
            ScheduledTaskOption: "تفعيل فحص المساحة التلقائي في الخلفية (بدون صلاحيات مسؤول)",
            ScheduledTaskHint: "يعمل بصمت عند تسجيل الدخول لويندوز (مع تخطي إعادة التشغيل السريعة خلال أقل من \u206624\u2069 ساعة) مع تحديث دوري اختياري كل \u20663\u2069 أيام لمراقبة المساحة الحرة ثم يغلق فوراً.",
            PurgeDataOption: "حذف بيانات \u2066C-Clean\u2069 المحفوظة أيضاً (\u2066cclean.db, settings.json, logs\u2069)",
            PurgeDataHint: "اتركه غير محدد للاحتفاظ بقاعدة البيانات والإعدادات والسجلات في حال إعادة التثبيت لاحقاً.",
            InstallButton: "تثبيت",
            UninstallButton: "إزالة التثبيت",
            LaunchButton: "تشغيل \u2066C-Clean\u2069",
            CancelButton: "إلغاء",
            CloseButton: "إغلاق",
            InstallingStatus: "جاري تثبيت \u2066C-Clean\u2069...",
            UninstallingStatus: "جاري إزالة تثبيت \u2066C-Clean\u2069...",
            InstallSuccessStatus: "تم تثبيت \u2066C-Clean\u2069 بنجاح.",
            UninstallSuccessStatus: "تمت إزالة تثبيت \u2066C-Clean\u2069 بنجاح.",
            InstallFailedStatus: "فشل التثبيت وتم التراجع عن التغييرات الجزئية.",
            UninstallFailedStatus: "تعذّر إكمال إزالة التثبيت.",
            DataPreservedNote: "تم الاحتفاظ ببيانات \u2066C-Clean\u2069 المحفوظة (\u2066cclean.db, settings.json, logs\u2069).",
            DataPurgedNote: "تم حذف بيانات \u2066C-Clean\u2069 المحفوظة نهائياً.");
    }
}
