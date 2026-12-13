using System.Collections.Frozen;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Cclean.SuiteInstaller;

public enum SuiteLanguage
{
    English,
    Arabic
}

public static class SuiteTextKeys
{
    public const string WindowTitle = nameof(WindowTitle);
    public const string HeaderTitle = nameof(HeaderTitle);
    public const string HeaderSubtitle = nameof(HeaderSubtitle);
    public const string OfflineBadge = nameof(OfflineBadge);
    public const string LanguageToggleTooltip = nameof(LanguageToggleTooltip);
    public const string HeroTitle = nameof(HeroTitle);
    public const string HeroSubtitle = nameof(HeroSubtitle);
    public const string CcleanName = nameof(CcleanName);
    public const string CcleanVersionBadge = nameof(CcleanVersionBadge);
    public const string CcleanDescription = nameof(CcleanDescription);
    public const string BatteryDoctorName = nameof(BatteryDoctorName);
    public const string BatteryDoctorVersionBadge = nameof(BatteryDoctorVersionBadge);
    public const string BatteryDoctorDescription = nameof(BatteryDoctorDescription);
    public const string DesktopShortcutOption = nameof(DesktopShortcutOption);
    public const string DesktopShortcutHint = nameof(DesktopShortcutHint);
    public const string InstallSelectedAppsButton = nameof(InstallSelectedAppsButton);
    public const string SelectAtLeastOneHint = nameof(SelectAtLeastOneHint);
    public const string InstallingHeadline = nameof(InstallingHeadline);
    public const string InstallingProgressFormat = nameof(InstallingProgressFormat);
    public const string InstallingWaitNote = nameof(InstallingWaitNote);
    public const string CompletedHeadline = nameof(CompletedHeadline);
    public const string CompletedSubtitle = nameof(CompletedSubtitle);
    public const string PartialCompletedHeadline = nameof(PartialCompletedHeadline);
    public const string PartialCompletedSubtitle = nameof(PartialCompletedSubtitle);
    public const string FailedHeadline = nameof(FailedHeadline);
    public const string FailedSubtitle = nameof(FailedSubtitle);
    public const string LaunchCcleanButton = nameof(LaunchCcleanButton);
    public const string LaunchBatteryDoctorButton = nameof(LaunchBatteryDoctorButton);
    public const string CloseButton = nameof(CloseButton);
    public const string CancelButton = nameof(CancelButton);
    public const string RetryButton = nameof(RetryButton);
    public const string MissingInstallerNoticeFormat = nameof(MissingInstallerNoticeFormat);
    public const string LaunchFailedFormat = nameof(LaunchFailedFormat);
    public const string StepFailedFormat = nameof(StepFailedFormat);
    public const string StepFailedNoDetailFormat = nameof(StepFailedNoDetailFormat);
    public const string InstalledStatusBadge = nameof(InstalledStatusBadge);
    public const string FailedStatusBadge = nameof(FailedStatusBadge);
}

public static class SuiteLocalizationCatalog
{
    public static FrozenDictionary<string, string> English { get; } = CreateEnglishCatalog();

    public static FrozenDictionary<string, string> Arabic { get; } = CreateArabicCatalog();

    public static string Get(SuiteLanguage language, string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        FrozenDictionary<string, string> catalog = language == SuiteLanguage.Arabic ? Arabic : English;
        if (catalog.TryGetValue(key, out string? localizedText))
        {
            return localizedText;
        }

        throw new KeyNotFoundException($"Suite localization key '{key}' was not found for language '{language}'.");
    }

    public static string Format(SuiteLanguage language, string key, params object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string template = Get(language, key);
        return string.Format(CultureInfo.InvariantCulture, template, args);
    }

    private static FrozenDictionary<string, string> CreateEnglishCatalog() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SuiteTextKeys.WindowTitle] = "Laptop Care Suite Setup",
            [SuiteTextKeys.HeaderTitle] = "Laptop Care Suite",
            [SuiteTextKeys.HeaderSubtitle] = "Offline 1-Click Setup  •  v4.1.0",
            [SuiteTextKeys.OfflineBadge] = "100% Offline  •  No Admin",
            [SuiteTextKeys.LanguageToggleTooltip] = "Switch language instantly between Arabic and English",
            [SuiteTextKeys.HeroTitle] = "Choose the apps to install",
            [SuiteTextKeys.HeroSubtitle] = "Install for your Windows account with zero background bloat and no administrator prompt.",
            [SuiteTextKeys.CcleanName] = "C-Clean",
            [SuiteTextKeys.CcleanVersionBadge] = "v4.1.0",
            [SuiteTextKeys.CcleanDescription] = "Smart 1-click C:\\ drive cleanup and automatic low-space drift guard",
            [SuiteTextKeys.BatteryDoctorName] = "Battery Doctor",
            [SuiteTextKeys.BatteryDoctorVersionBadge] = "v2.0.0",
            [SuiteTextKeys.BatteryDoctorDescription] = "Detailed battery health diagnostics, authenticity forensics, and automatic wear tracking",
            [SuiteTextKeys.DesktopShortcutOption] = "Create Desktop Shortcuts",
            [SuiteTextKeys.DesktopShortcutHint] = "Adds quick-launch icons on your Desktop for each selected app.",
            [SuiteTextKeys.InstallSelectedAppsButton] = "Install Selected Apps",
            [SuiteTextKeys.SelectAtLeastOneHint] = "Select at least one app above to continue.",
            [SuiteTextKeys.InstallingHeadline] = "Installing selected apps...",
            [SuiteTextKeys.InstallingProgressFormat] = "Installing {0} ({1} of {2})...",
            [SuiteTextKeys.InstallingWaitNote] = "Please keep this window open until installation finishes.",
            [SuiteTextKeys.CompletedHeadline] = "Installation Complete!",
            [SuiteTextKeys.CompletedSubtitle] = "Your selected Laptop Care apps are installed and ready to launch.",
            [SuiteTextKeys.PartialCompletedHeadline] = "Installation Finished with Errors",
            [SuiteTextKeys.PartialCompletedSubtitle] = "One app installed successfully, while another could not be completed.",
            [SuiteTextKeys.FailedHeadline] = "Installation Failed",
            [SuiteTextKeys.FailedSubtitle] = "Review the error details below and try again.",
            [SuiteTextKeys.LaunchCcleanButton] = "Launch C-Clean",
            [SuiteTextKeys.LaunchBatteryDoctorButton] = "Launch Battery Doctor",
            [SuiteTextKeys.CloseButton] = "Close",
            [SuiteTextKeys.CancelButton] = "Cancel",
            [SuiteTextKeys.RetryButton] = "Back & Retry",
            [SuiteTextKeys.MissingInstallerNoticeFormat] = "Missing installer payload for: {0}. Keep the Installers folder next to Laptop-Care-Suite-Setup.exe.",
            [SuiteTextKeys.LaunchFailedFormat] = "Unable to launch {0}: {1}",
            [SuiteTextKeys.StepFailedFormat] = "{0} failed (exit code {1}): {2}",
            [SuiteTextKeys.StepFailedNoDetailFormat] = "{0} failed with exit code {1}.",
            [SuiteTextKeys.InstalledStatusBadge] = "Installed",
            [SuiteTextKeys.FailedStatusBadge] = "Failed"
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static FrozenDictionary<string, string> CreateArabicCatalog() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SuiteTextKeys.WindowTitle] = "تثبيت Laptop Care Suite",
            [SuiteTextKeys.HeaderTitle] = "Laptop Care Suite",
            [SuiteTextKeys.HeaderSubtitle] = "تثبيت أوفلاين بضغطة واحدة  •  الإصدار 4.1.0",
            [SuiteTextKeys.OfflineBadge] = "أوفلاين بالكامل  •  بدون مسؤول",
            [SuiteTextKeys.LanguageToggleTooltip] = "تبديل اللغة فوراً بين العربية والإنجليزية",
            [SuiteTextKeys.HeroTitle] = "اختر البرامج التي تريد تثبيتها",
            [SuiteTextKeys.HeroSubtitle] = "تثبيت لحساب ويندوز الخاص بك بدون استهلاك في الخلفية وبدون صلاحيات مسؤول.",
            [SuiteTextKeys.CcleanName] = "C-Clean",
            [SuiteTextKeys.CcleanVersionBadge] = "v4.1.0",
            [SuiteTextKeys.CcleanDescription] = "تنظيف ذكي وآمن لبارتيشن الـ C بضغطة واحدة ومراقبة امتلاء المساحة",
            [SuiteTextKeys.BatteryDoctorName] = "Battery Doctor",
            [SuiteTextKeys.BatteryDoctorVersionBadge] = "v2.0.0",
            [SuiteTextKeys.BatteryDoctorDescription] = "فحص صحة البطارية بالتفصيل، كشف الأصالة، وتتبع معدل الفقد تلقائياً",
            [SuiteTextKeys.DesktopShortcutOption] = "إنشاء اختصارات على سطح المكتب",
            [SuiteTextKeys.DesktopShortcutHint] = "يضيف أيقونات تشغيل سريع على سطح المكتب لكل برنامج محدد.",
            [SuiteTextKeys.InstallSelectedAppsButton] = "تثبيت البرامج المحددة",
            [SuiteTextKeys.SelectAtLeastOneHint] = "اختر برنامجاً واحداً على الأقل للمتابعة.",
            [SuiteTextKeys.InstallingHeadline] = "جاري تثبيت البرامج المحددة...",
            [SuiteTextKeys.InstallingProgressFormat] = "جاري تثبيت {0} ({1} من {2})...",
            [SuiteTextKeys.InstallingWaitNote] = "يرجى إبقاء هذه النافذة مفتوحة حتى يكتمل التثبيت.",
            [SuiteTextKeys.CompletedHeadline] = "تم التثبيت بنجاح!",
            [SuiteTextKeys.CompletedSubtitle] = "البرامج التي اخترتها تم تثبيتها بنجاح وجاهزة للتشغيل الآن.",
            [SuiteTextKeys.PartialCompletedHeadline] = "اكتمل التثبيت مع بعض الأخطاء",
            [SuiteTextKeys.PartialCompletedSubtitle] = "تم تثبيت أحد البرامج بنجاح بينما تعذّر تثبيت الآخر.",
            [SuiteTextKeys.FailedHeadline] = "فشل التثبيت",
            [SuiteTextKeys.FailedSubtitle] = "راجع تفاصيل الخطأ أدناه ثم أعد المحاولة.",
            [SuiteTextKeys.LaunchCcleanButton] = "تشغيل C-Clean",
            [SuiteTextKeys.LaunchBatteryDoctorButton] = "تشغيل Battery Doctor",
            [SuiteTextKeys.CloseButton] = "إغلاق",
            [SuiteTextKeys.CancelButton] = "إلغاء",
            [SuiteTextKeys.RetryButton] = "رجوع وإعادة المحاولة",
            [SuiteTextKeys.MissingInstallerNoticeFormat] = "ملف التثبيت غير موجود لكل من: {0}. تأكد من وجود مجلد Installers بجانب Laptop-Care-Suite-Setup.exe.",
            [SuiteTextKeys.LaunchFailedFormat] = "تعذّر تشغيل {0}: {1}",
            [SuiteTextKeys.StepFailedFormat] = "فشل تثبيت {0} (رمز الخطأ {1}): {2}",
            [SuiteTextKeys.StepFailedNoDetailFormat] = "فشل تثبيت {0} برمز الخطأ {1}.",
            [SuiteTextKeys.InstalledStatusBadge] = "تم التثبيت",
            [SuiteTextKeys.FailedStatusBadge] = "فشل"
        }.ToFrozenDictionary(StringComparer.Ordinal);
}

public sealed class SuiteLocalizationService : INotifyPropertyChanged
{
    public SuiteLocalizationService(SuiteLanguage initialLanguage = SuiteLanguage.English)
    {
        CurrentLanguage = initialLanguage;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LanguageChanged;

    public SuiteLanguage CurrentLanguage { get; private set; }

    public bool IsArabic => CurrentLanguage == SuiteLanguage.Arabic;

    public bool IsEnglish => CurrentLanguage == SuiteLanguage.English;

    public FlowDirection RootFlowDirection => IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string this[string key] => SuiteLocalizationCatalog.Get(CurrentLanguage, key);

    public static SuiteLanguage DetectDefaultLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ar", StringComparison.OrdinalIgnoreCase)
            ? SuiteLanguage.Arabic
            : SuiteLanguage.English;

    public string Format(string key, params object[] args) =>
        SuiteLocalizationCatalog.Format(CurrentLanguage, key, args);

    public void SetLanguage(SuiteLanguage language)
    {
        if (CurrentLanguage == language)
        {
            return;
        }

        CurrentLanguage = language;
        NotifyLanguagePropertiesChanged();
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleLanguage() =>
        SetLanguage(IsArabic ? SuiteLanguage.English : SuiteLanguage.Arabic);

    private void NotifyLanguagePropertiesChanged()
    {
        OnPropertyChanged(Binding.IndexerName);
        OnPropertyChanged(nameof(CurrentLanguage));
        OnPropertyChanged(nameof(IsArabic));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(RootFlowDirection));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
