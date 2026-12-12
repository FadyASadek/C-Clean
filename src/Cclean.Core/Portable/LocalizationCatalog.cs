using System.Collections.Frozen;
using System.Globalization;

namespace Cclean.Portable;

public static class PortableTextKeys
{
    public const string AppTitle = nameof(AppTitle);
    public const string AppSubtitle = nameof(AppSubtitle);
    public const string LanguageToggleTooltip = nameof(LanguageToggleTooltip);
    public const string ModeStandardBadge = nameof(ModeStandardBadge);
    public const string ModeAdminBadge = nameof(ModeAdminBadge);
    public const string ElevateButton = nameof(ElevateButton);
    public const string ElevateTooltip = nameof(ElevateTooltip);
    public const string ElevateCancelledStatus = nameof(ElevateCancelledStatus);
    public const string DriveSpaceTitle = nameof(DriveSpaceTitle);
    public const string DriveFreeLabel = nameof(DriveFreeLabel);
    public const string DriveUsedLabel = nameof(DriveUsedLabel);
    public const string DriveTotalLabel = nameof(DriveTotalLabel);
    public const string SafetyBannerText = nameof(SafetyBannerText);
    public const string UsbDataWritableBadge = nameof(UsbDataWritableBadge);
    public const string UsbDataReadOnlyBadge = nameof(UsbDataReadOnlyBadge);
    public const string Step1Label = nameof(Step1Label);
    public const string Step2Label = nameof(Step2Label);
    public const string Step3Label = nameof(Step3Label);
    public const string HeroTitle = nameof(HeroTitle);
    public const string HeroBody = nameof(HeroBody);
    public const string ScanButton = nameof(ScanButton);
    public const string RescanButton = nameof(RescanButton);
    public const string CancelButton = nameof(CancelButton);
    public const string CleanNowButton = nameof(CleanNowButton);
    public const string ScanAgainButton = nameof(ScanAgainButton);
    public const string ScanningCategoryFormat = nameof(ScanningCategoryFormat);
    public const string CleaningCategoryFormat = nameof(CleaningCategoryFormat);
    public const string DiscoveredTotalLabel = nameof(DiscoveredTotalLabel);
    public const string SelectedTotalLabel = nameof(SelectedTotalLabel);
    public const string NothingSelectedHint = nameof(NothingSelectedHint);
    public const string BadgeSafeDefault = nameof(BadgeSafeDefault);
    public const string BadgeOptional = nameof(BadgeOptional);
    public const string BadgeCloseBrowser = nameof(BadgeCloseBrowser);
    public const string BadgeRequiresAdmin = nameof(BadgeRequiresAdmin);
    public const string BadgeWindowsUpdateActive = nameof(BadgeWindowsUpdateActive);
    public const string BadgeAlreadyClean = nameof(BadgeAlreadyClean);
    public const string RecycleBinItemsFormat = nameof(RecycleBinItemsFormat);
    public const string SummaryTitle = nameof(SummaryTitle);
    public const string SummaryFreedFormat = nameof(SummaryFreedFormat);
    public const string SummaryFreeNowFormat = nameof(SummaryFreeNowFormat);
    public const string SummaryDetailsFormat = nameof(SummaryDetailsFormat);
    public const string SummaryAuditSavedLabel = nameof(SummaryAuditSavedLabel);
    public const string SummaryAuditReadOnly = nameof(SummaryAuditReadOnly);
    public const string CatTempFilesTitle = nameof(CatTempFilesTitle);
    public const string CatTempFilesDesc = nameof(CatTempFilesDesc);
    public const string CatCrashReportsTitle = nameof(CatCrashReportsTitle);
    public const string CatCrashReportsDesc = nameof(CatCrashReportsDesc);
    public const string CatBrowserChromeTitle = nameof(CatBrowserChromeTitle);
    public const string CatBrowserChromeDesc = nameof(CatBrowserChromeDesc);
    public const string CatBrowserEdgeTitle = nameof(CatBrowserEdgeTitle);
    public const string CatBrowserEdgeDesc = nameof(CatBrowserEdgeDesc);
    public const string CatBrowserBraveTitle = nameof(CatBrowserBraveTitle);
    public const string CatBrowserBraveDesc = nameof(CatBrowserBraveDesc);
    public const string CatBrowserFirefoxTitle = nameof(CatBrowserFirefoxTitle);
    public const string CatBrowserFirefoxDesc = nameof(CatBrowserFirefoxDesc);
    public const string CatAppCachesTitle = nameof(CatAppCachesTitle);
    public const string CatAppCachesDesc = nameof(CatAppCachesDesc);
    public const string CatWindowsUpdateTitle = nameof(CatWindowsUpdateTitle);
    public const string CatWindowsUpdateDesc = nameof(CatWindowsUpdateDesc);
    public const string CatRecycleBinTitle = nameof(CatRecycleBinTitle);
    public const string CatRecycleBinDesc = nameof(CatRecycleBinDesc);
    public const string CatDevCachesTitle = nameof(CatDevCachesTitle);
    public const string CatDevCachesDesc = nameof(CatDevCachesDesc);
}

public static class LocalizationCatalog
{
    private const string ChromiumBrowserCacheDescEn =
        "Disposable media and code caches only. Passwords, logins, cookies, bookmarks, history, and extensions are never touched.";

    private const string ChromiumBrowserCacheDescAr =
        "كاش الصور والملفات المؤقتة للمتصفح فقط. لا يحذف كلمات المرور أو تسجيلات الدخول أو الكوكيز أو المفضلة أو السجل أو الإضافات.";

    public static IReadOnlyDictionary<string, string> English { get; } = CreateEnglishCatalog();

    public static IReadOnlyDictionary<string, string> Arabic { get; } = CreateArabicCatalog();

    public static string Get(PortableLanguage language, string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        IReadOnlyDictionary<string, string> catalog = language == PortableLanguage.Arabic ? Arabic : English;
        if (catalog.TryGetValue(key, out string? localizedText))
        {
            return localizedText;
        }

        throw new KeyNotFoundException($"Localization key '{key}' was not found for language '{language}'.");
    }

    public static string Format(PortableLanguage language, string key, params object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string template = Get(language, key);
        return string.Format(CultureInfo.InvariantCulture, template, args);
    }

    private static FrozenDictionary<string, string> CreateEnglishCatalog() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PortableTextKeys.AppTitle] = "C-Clean Portable",
            [PortableTextKeys.AppSubtitle] = "Safe USB Windows Cleaner",
            [PortableTextKeys.LanguageToggleTooltip] = "Switch language instantly between Arabic and English",
            [PortableTextKeys.ModeStandardBadge] = "Standard Mode",
            [PortableTextKeys.ModeAdminBadge] = "Admin Deep Mode",
            [PortableTextKeys.ElevateButton] = "Restart as Administrator",
            [PortableTextKeys.ElevateTooltip] = "Unlock Windows Temp and Windows Update cache cleanup",
            [PortableTextKeys.ElevateCancelledStatus] = "Administrator elevation was cancelled. Continuing in Standard Mode.",
            [PortableTextKeys.DriveSpaceTitle] = "System Drive Space",
            [PortableTextKeys.DriveFreeLabel] = "Free",
            [PortableTextKeys.DriveUsedLabel] = "Used",
            [PortableTextKeys.DriveTotalLabel] = "Total",
            [PortableTextKeys.SafetyBannerText] = "100% Safe: Never touches personal files, Downloads, Desktop, passwords, browser logins, or Windows system files.",
            [PortableTextKeys.UsbDataWritableBadge] = "USB Portable Mode",
            [PortableTextKeys.UsbDataReadOnlyBadge] = "Read-Only USB (Zero Host Writes)",
            [PortableTextKeys.Step1Label] = "1. Safe Scan",
            [PortableTextKeys.Step2Label] = "2. Review",
            [PortableTextKeys.Step3Label] = "3. Clean",
            [PortableTextKeys.HeroTitle] = "Ready to Safely Free Up Space",
            [PortableTextKeys.HeroBody] = "Scan for temporary files and browser caches without touching any personal files, passwords, or logins.",
            [PortableTextKeys.ScanButton] = "Safe Scan",
            [PortableTextKeys.RescanButton] = "Rescan",
            [PortableTextKeys.CancelButton] = "Cancel",
            [PortableTextKeys.CleanNowButton] = "Clean Now",
            [PortableTextKeys.ScanAgainButton] = "Scan Again",
            [PortableTextKeys.ScanningCategoryFormat] = "Scanning: {0}...",
            [PortableTextKeys.CleaningCategoryFormat] = "Cleaning: {0}...",
            [PortableTextKeys.DiscoveredTotalLabel] = "Reclaimable Found",
            [PortableTextKeys.SelectedTotalLabel] = "Selected to Clean",
            [PortableTextKeys.NothingSelectedHint] = "Select at least one category to clean.",
            [PortableTextKeys.BadgeSafeDefault] = "Safe Default",
            [PortableTextKeys.BadgeOptional] = "Optional",
            [PortableTextKeys.BadgeCloseBrowser] = "Close browser to clean",
            [PortableTextKeys.BadgeRequiresAdmin] = "Requires Admin Mode",
            [PortableTextKeys.BadgeWindowsUpdateActive] = "Windows Update active — skipped",
            [PortableTextKeys.BadgeAlreadyClean] = "Already clean",
            [PortableTextKeys.RecycleBinItemsFormat] = "{0:N0} item(s) inside C:\\ Recycle Bin only",
            [PortableTextKeys.SummaryTitle] = "Cleanup Completed Safely!",
            [PortableTextKeys.SummaryFreedFormat] = "Freed {0} successfully",
            [PortableTextKeys.SummaryFreeNowFormat] = "Free space on C:\\ is now {0}",
            [PortableTextKeys.SummaryDetailsFormat] = "Deleted {0:N0} item(s) · Skipped {1:N0} in-use file(s)",
            [PortableTextKeys.SummaryAuditSavedLabel] = "Audit log saved to USB:",
            [PortableTextKeys.SummaryAuditReadOnly] = "USB drive is read-only — audit kept in memory with zero writes to guest PC.",
            [PortableTextKeys.CatTempFilesTitle] = "Temporary Files",
            [PortableTextKeys.CatTempFilesDesc] = "Stale unlocked temporary files and empty temp folders. Never deletes personal documents or active work.",
            [PortableTextKeys.CatCrashReportsTitle] = "Crash Dumps & Error Reports",
            [PortableTextKeys.CatCrashReportsDesc] = "Old crash dumps and Windows diagnostic reports that are no longer needed.",
            [PortableTextKeys.CatBrowserChromeTitle] = "Google Chrome Cache",
            [PortableTextKeys.CatBrowserChromeDesc] = ChromiumBrowserCacheDescEn,
            [PortableTextKeys.CatBrowserEdgeTitle] = "Microsoft Edge Cache",
            [PortableTextKeys.CatBrowserEdgeDesc] = ChromiumBrowserCacheDescEn,
            [PortableTextKeys.CatBrowserBraveTitle] = "Brave Browser Cache",
            [PortableTextKeys.CatBrowserBraveDesc] = ChromiumBrowserCacheDescEn,
            [PortableTextKeys.CatBrowserFirefoxTitle] = "Mozilla Firefox Cache",
            [PortableTextKeys.CatBrowserFirefoxDesc] = "Disposable cache2 data only. Passwords, logins, cookies, bookmarks, history, and extensions are never touched.",
            [PortableTextKeys.CatAppCachesTitle] = "Common App & Thumbnail Caches",
            [PortableTextKeys.CatAppCachesDesc] = "Regenerable caches from Discord, Spotify, Teams, Adobe Media Cache, and unlocked Explorer thumbnails. Login sessions stay intact.",
            [PortableTextKeys.CatWindowsUpdateTitle] = "Windows Update Download Cache",
            [PortableTextKeys.CatWindowsUpdateDesc] = "Old Windows Update and Delivery Optimization download files (Admin Mode, skipped automatically if updates are installing).",
            [PortableTextKeys.CatRecycleBinTitle] = "C:\\ Recycle Bin",
            [PortableTextKeys.CatRecycleBinDesc] = "Optional: permanently empty deleted items from C:\\ Recycle Bin ONLY. Never touches D:\\, E:\\, or USB drives.",
            [PortableTextKeys.CatDevCachesTitle] = "Developer Package Caches",
            [PortableTextKeys.CatDevCachesDesc] = "Optional: detected NuGet HTTP, npm, or pip download caches. Your source code and project files are never touched."
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static FrozenDictionary<string, string> CreateArabicCatalog() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PortableTextKeys.AppTitle] = "C-Clean Portable",
            [PortableTextKeys.AppSubtitle] = "منظف ويندوز المحمول والآمن",
            [PortableTextKeys.LanguageToggleTooltip] = "التبديل الفوري بين العربية والإنجليزية",
            [PortableTextKeys.ModeStandardBadge] = "الوضع القياسي",
            [PortableTextKeys.ModeAdminBadge] = "وضع المسؤول العميق",
            [PortableTextKeys.ElevateButton] = "تشغيل كمسؤول",
            [PortableTextKeys.ElevateTooltip] = "تفعيل تنظيف الملفات المؤقتة للنظام وكاش تحديثات ويندوز",
            [PortableTextKeys.ElevateCancelledStatus] = "تم إلغاء التشغيل كمسؤول. جاري المتابعة بالوضع القياسي.",
            [PortableTextKeys.DriveSpaceTitle] = "مساحة القرص الرئيسي",
            [PortableTextKeys.DriveFreeLabel] = "المساحة الفاضية",
            [PortableTextKeys.DriveUsedLabel] = "المستخدم",
            [PortableTextKeys.DriveTotalLabel] = "الإجمالي",
            [PortableTextKeys.SafetyBannerText] = "آمن 100%: لا يلمس ملفاتك الشخصية أو التنزيلات أو سطح المكتب أو كلمات المرور أو تسجيلات دخول المتصفح أو ملفات النظام.",
            [PortableTextKeys.UsbDataWritableBadge] = "وضع الفلاشة المحمول",
            [PortableTextKeys.UsbDataReadOnlyBadge] = "فلاشة للقراءة فقط (دون كتابة على الجهاز)",
            [PortableTextKeys.Step1Label] = "1. فحص آمن",
            [PortableTextKeys.Step2Label] = "2. مراجعة",
            [PortableTextKeys.Step3Label] = "3. تنظيف",
            [PortableTextKeys.HeroTitle] = "جاهز لتوفير مساحة بأمان",
            [PortableTextKeys.HeroBody] = "افحص الملفات المؤقتة وكاش المتصفحات دون لمس أي ملفات شخصية أو كلمات مرور أو تسجيلات دخول.",
            [PortableTextKeys.ScanButton] = "فحص آمن للجهاز",
            [PortableTextKeys.RescanButton] = "إعادة الفحص",
            [PortableTextKeys.CancelButton] = "إلغاء",
            [PortableTextKeys.CleanNowButton] = "تنظيف الآن",
            [PortableTextKeys.ScanAgainButton] = "فحص مرة أخرى",
            [PortableTextKeys.ScanningCategoryFormat] = "جاري فحص: {0}...",
            [PortableTextKeys.CleaningCategoryFormat] = "جاري تنظيف: {0}...",
            [PortableTextKeys.DiscoveredTotalLabel] = "المساحة القابلة للتوفير",
            [PortableTextKeys.SelectedTotalLabel] = "المحدد للتنظيف",
            [PortableTextKeys.NothingSelectedHint] = "اختر فئة واحدة على الأقل للتنظيف.",
            [PortableTextKeys.BadgeSafeDefault] = "آمن تلقائياً",
            [PortableTextKeys.BadgeOptional] = "اختياري",
            [PortableTextKeys.BadgeCloseBrowser] = "أغلق المتصفح للتنظيف",
            [PortableTextKeys.BadgeRequiresAdmin] = "يتطلب وضع المسؤول",
            [PortableTextKeys.BadgeWindowsUpdateActive] = "تحديثات ويندوز نشطة — تم التخطي",
            [PortableTextKeys.BadgeAlreadyClean] = "نظيف بالفعل",
            [PortableTextKeys.RecycleBinItemsFormat] = "\u2066{0:N0}\u2069 عنصر داخل سلة محذوفات قرص \u2066C:\\\u2069 فقط",
            [PortableTextKeys.SummaryTitle] = "اكتمل التنظيف بأمان!",
            [PortableTextKeys.SummaryFreedFormat] = "تم توفير \u2066{0}\u2069 بنجاح",
            [PortableTextKeys.SummaryFreeNowFormat] = "المساحة الفاضية الآن على \u2066C:\\\u2069 هي \u2066{0}\u2069",
            [PortableTextKeys.SummaryDetailsFormat] = "تم حذف {0:N0} عنصر · تم تخطي {1:N0} ملف قيد الاستخدام",
            [PortableTextKeys.SummaryAuditSavedLabel] = "تم حفظ سجل التنظيف على الفلاشة:",
            [PortableTextKeys.SummaryAuditReadOnly] = "الفلاشة للقراءة فقط — لم يتم حفظ أي ملفات على جهاز الضيف.",
            [PortableTextKeys.CatTempFilesTitle] = "الملفات المؤقتة",
            [PortableTextKeys.CatTempFilesDesc] = "ملفات مؤقتة قديمة ومجلدات مؤقتة فارغة فقط. لا يحذف أي ملفات شخصية أو أعمال مفتوحة.",
            [PortableTextKeys.CatCrashReportsTitle] = "تقارير الأخطاء وتفريغ الأعطال",
            [PortableTextKeys.CatCrashReportsDesc] = "ملفات تقارير أعطال قديمة وتشخيصات ويندوز لم تعد مطلوبة.",
            [PortableTextKeys.CatBrowserChromeTitle] = "كاش متصفح Google Chrome",
            [PortableTextKeys.CatBrowserChromeDesc] = ChromiumBrowserCacheDescAr,
            [PortableTextKeys.CatBrowserEdgeTitle] = "كاش متصفح Microsoft Edge",
            [PortableTextKeys.CatBrowserEdgeDesc] = ChromiumBrowserCacheDescAr,
            [PortableTextKeys.CatBrowserBraveTitle] = "كاش متصفح Brave",
            [PortableTextKeys.CatBrowserBraveDesc] = ChromiumBrowserCacheDescAr,
            [PortableTextKeys.CatBrowserFirefoxTitle] = "كاش متصفح Mozilla Firefox",
            [PortableTextKeys.CatBrowserFirefoxDesc] = "بيانات الكاش المؤقت cache2 فقط. لا يحذف كلمات المرور أو تسجيلات الدخول أو الكوكيز أو المفضلة أو السجل أو الإضافات.",
            [PortableTextKeys.CatAppCachesTitle] = "كاش التطبيقات والصور المصغرة",
            [PortableTextKeys.CatAppCachesDesc] = "كاش قابل لإعادة البناء من Discord وSpotify وTeams وAdobe والصور المصغرة. تبقى تسجيلات الدخول سليمة.",
            [PortableTextKeys.CatWindowsUpdateTitle] = "كاش تنزيلات تحديثات ويندوز",
            [PortableTextKeys.CatWindowsUpdateDesc] = "ملفات تنزيل تحديثات ويندوز القديمة (يتطلب وضع المسؤول، ويتم تخطيه تلقائياً إذا كانت التحديثات قيد التثبيت).",
            [PortableTextKeys.CatRecycleBinTitle] = "سلة المحذوفات لقرص \u2066C:\\\u2069",
            [PortableTextKeys.CatRecycleBinDesc] = "اختياري: إفراغ سلة المحذوفات لقرص \u2066C:\\\u2069 فقط بشكل نهائي. لا يلمس قرص \u2066D:\\\u2069 أو \u2066E:\\\u2069 أو الفلاشة.",
            [PortableTextKeys.CatDevCachesTitle] = "كاش أدوات المطورين",
            [PortableTextKeys.CatDevCachesDesc] = "اختياري: كاش تنزيلات NuGet أو npm أو pip المكتشفة على الجهاز. لا يلمس الكود أو ملفات المشاريع."
        }.ToFrozenDictionary(StringComparer.Ordinal);
}
