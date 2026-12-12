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
    public const string CatTempClusterLeaksTitle = nameof(CatTempClusterLeaksTitle);
    public const string CatTempClusterLeaksDesc = nameof(CatTempClusterLeaksDesc);
    public const string CatSmartDiscoveredTitle = nameof(CatSmartDiscoveredTitle);
    public const string CatSmartDiscoveredDesc = nameof(CatSmartDiscoveredDesc);
    public const string CatGpuDriverCachesTitle = nameof(CatGpuDriverCachesTitle);
    public const string CatGpuDriverCachesDesc = nameof(CatGpuDriverCachesDesc);
    public const string CatCreatorWorkCachesTitle = nameof(CatCreatorWorkCachesTitle);
    public const string CatCreatorWorkCachesDesc = nameof(CatCreatorWorkCachesDesc);
    public const string CatWindowsOldTitle = nameof(CatWindowsOldTitle);
    public const string CatWindowsOldDesc = nameof(CatWindowsOldDesc);
    public const string CatWindowsOldWarning = nameof(CatWindowsOldWarning);
    public const string CatDismWinSxSTitle = nameof(CatDismWinSxSTitle);
    public const string CatDismWinSxSDesc = nameof(CatDismWinSxSDesc);
    public const string CatEmptyRootOrphansTitle = nameof(CatEmptyRootOrphansTitle);
    public const string CatEmptyRootOrphansDesc = nameof(CatEmptyRootOrphansDesc);
    public const string BadgeHighConfidence = nameof(BadgeHighConfidence);
    public const string BadgeMediumConfidence = nameof(BadgeMediumConfidence);
    public const string BadgeReportOnly = nameof(BadgeReportOnly);
    public const string SubItemsExpandHint = nameof(SubItemsExpandHint);
    public const string TabSafeCleanup = nameof(TabSafeCleanup);
    public const string TabSpaceInsights = nameof(TabSpaceInsights);
    public const string TabDevRelocator = nameof(TabDevRelocator);
    public const string SpaceInsightsHeader = nameof(SpaceInsightsHeader);
    public const string SpaceInsightsSubtitle = nameof(SpaceInsightsSubtitle);
    public const string SpaceInsightsEmpty = nameof(SpaceInsightsEmpty);
    public const string OpenFolderButton = nameof(OpenFolderButton);
    public const string DisableHibernationButton = nameof(DisableHibernationButton);
    public const string DisableHibernationConfirm = nameof(DisableHibernationConfirm);
    public const string DisableHibernationSuccessFormat = nameof(DisableHibernationSuccessFormat);
    public const string DisableHibernationFailed = nameof(DisableHibernationFailed);
    public const string InsightTelegramTitle = nameof(InsightTelegramTitle);
    public const string InsightTelegramDesc = nameof(InsightTelegramDesc);
    public const string InsightWhatsAppTitle = nameof(InsightWhatsAppTitle);
    public const string InsightWhatsAppDesc = nameof(InsightWhatsAppDesc);
    public const string InsightDownloadsTitle = nameof(InsightDownloadsTitle);
    public const string InsightDownloadsDesc = nameof(InsightDownloadsDesc);
    public const string InsightDesktopTitle = nameof(InsightDesktopTitle);
    public const string InsightDesktopDesc = nameof(InsightDesktopDesc);
    public const string InsightAppleBackupTitle = nameof(InsightAppleBackupTitle);
    public const string InsightAppleBackupDesc = nameof(InsightAppleBackupDesc);
    public const string InsightHibernationTitle = nameof(InsightHibernationTitle);
    public const string InsightHibernationDesc = nameof(InsightHibernationDesc);
    public const string InsightDockerWslTitle = nameof(InsightDockerWslTitle);
    public const string InsightDockerWslDesc = nameof(InsightDockerWslDesc);
    public const string InsightAiWorkspaceTitle = nameof(InsightAiWorkspaceTitle);
    public const string InsightAiWorkspaceDesc = nameof(InsightAiWorkspaceDesc);
    public const string InsightLargeFolderTitle = nameof(InsightLargeFolderTitle);
    public const string InsightLargeFolderDesc = nameof(InsightLargeFolderDesc);
    public const string DoctorSectionTitle = nameof(DoctorSectionTitle);
    public const string DoctorVsLeakTitle = nameof(DoctorVsLeakTitle);
    public const string DoctorVsLeakSummaryFormat = nameof(DoctorVsLeakSummaryFormat);
    public const string DoctorVsLeakRecommendation = nameof(DoctorVsLeakRecommendation);
    public const string DoctorCrashLoopTitle = nameof(DoctorCrashLoopTitle);
    public const string DoctorCrashLoopSummaryFormat = nameof(DoctorCrashLoopSummaryFormat);
    public const string DoctorCrashLoopRecommendation = nameof(DoctorCrashLoopRecommendation);
    public const string DoctorDockerLoopTitle = nameof(DoctorDockerLoopTitle);
    public const string DoctorDockerLoopSummaryFormat = nameof(DoctorDockerLoopSummaryFormat);
    public const string DoctorDockerLoopRecommendation = nameof(DoctorDockerLoopRecommendation);
    public const string RelocatorTitle = nameof(RelocatorTitle);
    public const string RelocatorSubtitle = nameof(RelocatorSubtitle);
    public const string RelocatorCurrentSizeLabel = nameof(RelocatorCurrentSizeLabel);
    public const string RelocatorTargetDriveLabel = nameof(RelocatorTargetDriveLabel);
    public const string RelocatorBlockedFormat = nameof(RelocatorBlockedFormat);
    public const string RelocatorActionButton = nameof(RelocatorActionButton);
    public const string RelocatorBusyStatus = nameof(RelocatorBusyStatus);
    public const string RelocatorSuccessFormat = nameof(RelocatorSuccessFormat);
    public const string RelocatorFailedFormat = nameof(RelocatorFailedFormat);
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
            [PortableTextKeys.CatDevCachesDesc] = "Optional: detected NuGet HTTP, npm, or pip download caches. Your source code and project files are never touched.",
            [PortableTextKeys.CatTempClusterLeaksTitle] = "Temp Cluster Leaks",
            [PortableTextKeys.CatTempClusterLeaksDesc] = "Clustered unpacked installer folders (>2h old with no active process) and empty temp directory floods. Active installers are automatically protected.",
            [PortableTextKeys.CatSmartDiscoveredTitle] = "Smart Discovered App Caches",
            [PortableTextKeys.CatSmartDiscoveredDesc] = "Disposable cache folders (>50 MB) automatically discovered across installed apps. Databases, profiles, and logins are never matched.",
            [PortableTextKeys.CatGpuDriverCachesTitle] = "GPU & Driver Leftovers",
            [PortableTextKeys.CatGpuDriverCachesDesc] = "Old NVIDIA/AMD unpacked driver installers and regenerable DirectX/OpenGL shader caches. Installed drivers keep working normally.",
            [PortableTextKeys.CatCreatorWorkCachesTitle] = "Creator & Productivity App Caches",
            [PortableTextKeys.CatCreatorWorkCachesDesc] = "Disposable caches for CapCut, Canva, Zoom, Webex, VS Code, JetBrains, Postman, and old Apple .ipsw downloads. CapCut projects and iPhone backups are never touched.",
            [PortableTextKeys.CatWindowsOldTitle] = "Previous Windows Installation (Windows.old)",
            [PortableTextKeys.CatWindowsOldDesc] = "Optional (Admin): removes leftover previous Windows build files via native Windows cleanup. Often frees 15–30 GB.",
            [PortableTextKeys.CatWindowsOldWarning] = "Warning: deleting Windows.old removes the option to roll back to your previous Windows version.",
            [PortableTextKeys.CatDismWinSxSTitle] = "Windows Component Store Safe Trim (DISM)",
            [PortableTextKeys.CatDismWinSxSDesc] = "Optional (Admin): runs native DISM /StartComponentCleanup to safely reclaim superseded Windows update components.",
            [PortableTextKeys.CatEmptyRootOrphansTitle] = "Empty C:\\ Root Orphan Folders",
            [PortableTextKeys.CatEmptyRootOrphansDesc] = "Optional: removes 100%-empty non-system directories at C:\\ root (0 files, 0 subfolders). Non-empty folders are strictly protected.",
            [PortableTextKeys.BadgeHighConfidence] = "High Confidence",
            [PortableTextKeys.BadgeMediumConfidence] = "Medium — Review",
            [PortableTextKeys.BadgeReportOnly] = "Report Only — Never Auto-Deleted",
            [PortableTextKeys.SubItemsExpandHint] = "Individual discovered apps — uncheck any app you want to skip",
            [PortableTextKeys.TabSafeCleanup] = "Safe Cleanup",
            [PortableTextKeys.TabSpaceInsights] = "Space Insights",
            [PortableTextKeys.TabDevRelocator] = "Dev Cache Relocator",
            [PortableTextKeys.SpaceInsightsHeader] = "Where Did My Space Go? (Review Only — Zero Auto-Delete)",
            [PortableTextKeys.SpaceInsightsSubtitle] = "Large folders (>1 GB) that contain personal data, backups, or system files are never auto-deleted. Inspect them safely below.",
            [PortableTextKeys.SpaceInsightsEmpty] = "No large (>1 GB) non-junk space hogs detected on C:\\.",
            [PortableTextKeys.OpenFolderButton] = "Open Folder",
            [PortableTextKeys.DisableHibernationButton] = "Disable Hibernation (powercfg -h off)",
            [PortableTextKeys.DisableHibernationConfirm] = "Disable Windows Hibernation to delete C:\\hiberfil.sys and reclaim {0}? Sleep mode will still work, but Hibernate will be turned off.",
            [PortableTextKeys.DisableHibernationSuccessFormat] = "Hibernation disabled successfully (reclaimed ~{0}).",
            [PortableTextKeys.DisableHibernationFailed] = "Could not disable hibernation. Ensure Administrator mode is active.",
            [PortableTextKeys.InsightTelegramTitle] = "Telegram Desktop Media",
            [PortableTextKeys.InsightTelegramDesc] = "Cached chats, videos, and downloads inside Telegram Desktop. Clear inside Telegram Settings -> Data and Storage if needed.",
            [PortableTextKeys.InsightWhatsAppTitle] = "WhatsApp Desktop Data",
            [PortableTextKeys.InsightWhatsAppDesc] = "Local media and chat attachments stored by WhatsApp Desktop. Never auto-deleted.",
            [PortableTextKeys.InsightDownloadsTitle] = "Large Downloads Folder",
            [PortableTextKeys.InsightDownloadsDesc] = "Your personal Downloads folder holds large installers, archives, or videos. Review manually before deleting.",
            [PortableTextKeys.InsightDesktopTitle] = "Large Desktop Folder",
            [PortableTextKeys.InsightDesktopDesc] = "Personal files stored directly on your Desktop. Review or move large items to another drive.",
            [PortableTextKeys.InsightAppleBackupTitle] = "Apple iPhone / iPad Backups",
            [PortableTextKeys.InsightAppleBackupDesc] = "Protected Apple MobileSync backups. Never auto-deleted — manage old backups in iTunes or Apple Devices.",
            [PortableTextKeys.InsightHibernationTitle] = "Windows Hibernation File (hiberfil.sys)",
            [PortableTextKeys.InsightHibernationDesc] = "Reserved on C:\\ for Windows Hibernate and Fast Startup. Can be reclaimed safely in Admin Mode by disabling Hibernation.",
            [PortableTextKeys.InsightDockerWslTitle] = "Docker / WSL Virtual Disk on C:\\",
            [PortableTextKeys.InsightDockerWslDesc] = "WSL or Docker .vhdx virtual disk resides directly on C:\\. Consider compacting or relocating it to a secondary internal drive.",
            [PortableTextKeys.InsightAiWorkspaceTitle] = "AI Tool Local State",
            [PortableTextKeys.InsightAiWorkspaceDesc] = "Protected local state for Claude or Antigravity CLI. Never auto-deleted.",
            [PortableTextKeys.InsightLargeFolderTitle] = "Large Installed App / Data Folder",
            [PortableTextKeys.InsightLargeFolderDesc] = "One of the largest folders in AppData or Program Files on C:\\. Inspect before uninstalling or moving data.",
            [PortableTextKeys.DoctorSectionTitle] = "Root-Cause Health Doctor",
            [PortableTextKeys.DoctorVsLeakTitle] = "Visual Studio Installer Background Leak Detected",
            [PortableTextKeys.DoctorVsLeakSummaryFormat] = "Detected {0} Visual Studio Installer temp folders ({1}) in %TEMP%.",
            [PortableTextKeys.DoctorVsLeakRecommendation] = "Open Visual Studio Installer once so it updates itself (or disable automatic background downloads) to stop recurring 3-hour temp leaks.",
            [PortableTextKeys.DoctorCrashLoopTitle] = "Repeated Application Crash Loop Detected",
            [PortableTextKeys.DoctorCrashLoopSummaryFormat] = "'{0}' crashed {1} times, generating {2} of crash dumps.",
            [PortableTextKeys.DoctorCrashLoopRecommendation] = "Update or repair this application, or check Windows Event Viewer for the recurring fault.",
            [PortableTextKeys.DoctorDockerLoopTitle] = "Docker Container Restart Loop Detected",
            [PortableTextKeys.DoctorDockerLoopSummaryFormat] = "Container '{0}' has restarted {1} times, wasting CPU and disk logs.",
            [PortableTextKeys.DoctorDockerLoopRecommendation] = "Inspect 'docker logs {0}' and fix the container configuration or stop it manually when idle.",
            [PortableTextKeys.RelocatorTitle] = "Relocate Developer Caches to Secondary Internal Drive",
            [PortableTextKeys.RelocatorSubtitle] = "Move NuGet, npm, and pip caches permanently off C:\\ onto a verified internal fixed drive. USB flash drives and external USB disks are automatically excluded.",
            [PortableTextKeys.RelocatorCurrentSizeLabel] = "Detected C:\\ Dev Caches",
            [PortableTextKeys.RelocatorTargetDriveLabel] = "Target Internal Drive",
            [PortableTextKeys.RelocatorBlockedFormat] = "Close active dev tools first before relocating: {0}",
            [PortableTextKeys.RelocatorActionButton] = "Relocate Dev Caches Now",
            [PortableTextKeys.RelocatorBusyStatus] = "Relocating developer caches and updating environment variables...",
            [PortableTextKeys.RelocatorSuccessFormat] = "Relocated dev caches to {0} and freed {1} on C:\\. Restart open terminals/IDEs to use the new cache paths.",
            [PortableTextKeys.RelocatorFailedFormat] = "Relocation could not complete: {0}"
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
            [PortableTextKeys.CatDevCachesDesc] = "اختياري: كاش تنزيلات NuGet أو npm أو pip المكتشفة على الجهاز. لا يلمس الكود أو ملفات المشاريع.",
            [PortableTextKeys.CatTempClusterLeaksTitle] = "تجمعات الملفات المؤقتة المتسربة",
            [PortableTextKeys.CatTempClusterLeaksDesc] = "مجلدات التثبيت المتكررة الأقدم من ساعتين بدون برنامج نشط وتجمعات المجلدات المؤقتة الفارغة. تتم حماية المثبتات النشطة تلقائياً.",
            [PortableTextKeys.CatSmartDiscoveredTitle] = "كاش البرامج المكتشف تلقائياً",
            [PortableTextKeys.CatSmartDiscoveredDesc] = "مجلدات كاش مؤقتة (أكبر من \u206650 MB\u2069) تم اكتشافها تلقائياً عبر البرامج المثبتة. لا يلمس قواعد البيانات أو الملفات الشخصية أو تسجيلات الدخول.",
            [PortableTextKeys.CatGpuDriverCachesTitle] = "بقايا كرت الشاشة والتعريفات",
            [PortableTextKeys.CatGpuDriverCachesDesc] = "ملفات تثبيت تعريفات NVIDIA وAMD القديمة وكاش الشيدرز القابل لإعادة البناء. تبقى التعريفات المثبتة تعمل بشكل طبيعي.",
            [PortableTextKeys.CatCreatorWorkCachesTitle] = "كاش برامج المونتاج والعمل",
            [PortableTextKeys.CatCreatorWorkCachesDesc] = "كاش مؤقت لبرامج CapCut وCanva وZoom وWebex وVS Code وJetBrains وPostman وتنزيلات Apple .ipsw القديمة. لا يلمس مشاريع CapCut ولا نسخ الآيفون الاحتياطية.",
            [PortableTextKeys.CatWindowsOldTitle] = "نسخة ويندوز السابقة (\u2066Windows.old\u2069)",
            [PortableTextKeys.CatWindowsOldDesc] = "اختياري (مسؤول): يحذف بقايا إصدار ويندوز السابق عبر أداة ويندوز الرسمية. غالباً يوفر \u206615–30 GB\u2069.",
            [PortableTextKeys.CatWindowsOldWarning] = "تحذير: حذف \u2066Windows.old\u2069 يلغي إمكانية الرجوع لإصدار ويندوز السابق.",
            [PortableTextKeys.CatDismWinSxSTitle] = "ضغط وتنظيف مخزن مكونات ويندوز (DISM)",
            [PortableTextKeys.CatDismWinSxSDesc] = "اختياري (مسؤول): يشغّل أداة ويندوز الرسمية DISM لتنظيف المكونات القديمة للتحديثات بأمان.",
            [PortableTextKeys.CatEmptyRootOrphansTitle] = "مجلدات فارغة تماماً على جذر \u2066C:\\\u2069",
            [PortableTextKeys.CatEmptyRootOrphansDesc] = "اختياري: يزيل المجلدات الفارغة تماماً على جذر \u2066C:\\\u2069 (صفر ملفات ومجلدات). المجلدات التي تحتوي على أي ملفات محمية بالكامل.",
            [PortableTextKeys.BadgeHighConfidence] = "ثقة عالية",
            [PortableTextKeys.BadgeMediumConfidence] = "ثقة متوسطة — راجع",
            [PortableTextKeys.BadgeReportOnly] = "للعرض فقط — لا يُحذف تلقائياً",
            [PortableTextKeys.SubItemsExpandHint] = "البرامج المكتشفة فردياً — يمكنك إلغاء تحديد أي برنامج لتخطيه",
            [PortableTextKeys.TabSafeCleanup] = "التنظيف الآمن",
            [PortableTextKeys.TabSpaceInsights] = "حيتان المساحة",
            [PortableTextKeys.TabDevRelocator] = "نقل كاش المطورين",
            [PortableTextKeys.SpaceInsightsHeader] = "أين ذهبت المساحة؟ (للمراجعة فقط — بدون حذف تلقائي)",
            [PortableTextKeys.SpaceInsightsSubtitle] = "المجلدات الكبيرة (أكبر من \u20661 GB\u2069) التي تحتوي ملفات شخصية أو نسخ احتياطية أو ملفات نظام لا تُحذف تلقائياً أبداً. راجعها بأمان أدناه.",
            [PortableTextKeys.SpaceInsightsEmpty] = "لم يتم رصد مجلدات ضخمة (أكبر من \u20661 GB\u2069) غير مؤقتة على \u2066C:\\\u2069.",
            [PortableTextKeys.OpenFolderButton] = "فتح المجلد",
            [PortableTextKeys.DisableHibernationButton] = "إيقاف الإسبات (powercfg -h off)",
            [PortableTextKeys.DisableHibernationConfirm] = "هل تريد إيقاف وضع الإسبات لحذف ملف \u2066hiberfil.sys\u2069 على \u2066C:\\\u2069 وتوفير \u2066{0}\u2069؟ سيبقى وضع السكون Sleep يعمل بشكل طبيعي.",
            [PortableTextKeys.DisableHibernationSuccessFormat] = "تم إيقاف وضع الإسبات بنجاح (تم توفير نحو \u2066{0}\u2069).",
            [PortableTextKeys.DisableHibernationFailed] = "تعذر إيقاف وضع الإسبات. تأكد من تشغيل البرنامج بوضع المسؤول.",
            [PortableTextKeys.InsightTelegramTitle] = "وسائط Telegram Desktop",
            [PortableTextKeys.InsightTelegramDesc] = "فيديوهات وملفات محمّلة داخل Telegram Desktop. يمكنك تفريغ الكاش بأمان من إعدادات تليجرام -> البيانات والتخزين.",
            [PortableTextKeys.InsightWhatsAppTitle] = "بيانات WhatsApp Desktop",
            [PortableTextKeys.InsightWhatsAppDesc] = "وسائط ومرفقات محادثات واتساب على الجهاز. لا تُحذف تلقائياً أبداً.",
            [PortableTextKeys.InsightDownloadsTitle] = "مجلد التنزيلات كبير الحجم",
            [PortableTextKeys.InsightDownloadsDesc] = "مجلد التنزيلات الشخصي يحتوي ملفات تثبيت أو مضغوطة أو فيديوهات كبيرة. راجعه يدوياً قبل الحذف.",
            [PortableTextKeys.InsightDesktopTitle] = "مجلد سطح المكتب كبير الحجم",
            [PortableTextKeys.InsightDesktopDesc] = "ملفات شخصية محفوظة على سطح المكتب. راجعها أو انقل الملفات الضخمة لقرص آخر.",
            [PortableTextKeys.InsightAppleBackupTitle] = "نسخ الآيفون والآيباد الاحتياطية",
            [PortableTextKeys.InsightAppleBackupDesc] = "نسخ احتياطية محمية لهواتف آيفون وآيباد. لا تُحذف تلقائياً أبداً — يمكنك إدارتها عبر iTunes أو Apple Devices.",
            [PortableTextKeys.InsightHibernationTitle] = "ملف الإسبات للنظام (hiberfil.sys)",
            [PortableTextKeys.InsightHibernationDesc] = "مساحة محجوزة على \u2066C:\\\u2069 لوضع الإسبات. يمكن استعادتها بأمان في وضع المسؤول بإيقاف الإسبات.",
            [PortableTextKeys.InsightDockerWslTitle] = "قرص Docker / WSL الافتراضي على \u2066C:\\\u2069",
            [PortableTextKeys.InsightDockerWslDesc] = "القرص الافتراضي .vhdx الخاص بـ Docker أو WSL موجود على \u2066C:\\\u2069. يُنصح بضغطه أو نقله لهارد داخلي آخر.",
            [PortableTextKeys.InsightAiWorkspaceTitle] = "بيانات أدوات الذكاء الاصطناعي المحلية",
            [PortableTextKeys.InsightAiWorkspaceDesc] = "بيانات محلية محمية لأدوات Claude أو Antigravity. لا تُحذف تلقائياً أبداً.",
            [PortableTextKeys.InsightLargeFolderTitle] = "مجلد برنامج أو بيانات ضخم",
            [PortableTextKeys.InsightLargeFolderDesc] = "أحد أكبر المجلدات داخل AppData أو Program Files على \u2066C:\\\u2069. افحصه قبل إزالة أي برنامج.",
            [PortableTextKeys.DoctorSectionTitle] = "التشخيص الذكي لمصادر امتلاء القرص",
            [PortableTextKeys.DoctorVsLeakTitle] = "تم رصد تسريب متكرر من مثبت Visual Studio",
            [PortableTextKeys.DoctorVsLeakSummaryFormat] = "تم رصد \u2066{0}\u2069 مجلدات مؤقتة لمثبت Visual Studio بحجم \u2066{1}\u2069 داخل %TEMP%.",
            [PortableTextKeys.DoctorVsLeakRecommendation] = "افتح Visual Studio Installer مرة واحدة ليحدث نفسه (أو عطّل التنزيل التلقائي بالخلفية) لإيقاف هذا التسريب نهائياً.",
            [PortableTextKeys.DoctorCrashLoopTitle] = "تم رصد تعطل متكرر لأحد البرامج",
            [PortableTextKeys.DoctorCrashLoopSummaryFormat] = "تعطل برنامج '\u2066{0}\u2069' عدد \u2066{1}\u2069 مرات مخلفاً \u2066{2}\u2069 من ملفات الأعطال.",
            [PortableTextKeys.DoctorCrashLoopRecommendation] = "حدّث هذا البرنامج أو أصلحه، أو راجع Event Viewer لمعرفة سبب العطل المتكرر.",
            [PortableTextKeys.DoctorDockerLoopTitle] = "تم رصد حاوية Docker في حلقة إعادة تشغيل",
            [PortableTextKeys.DoctorDockerLoopSummaryFormat] = "أُعيد تشغيل الحاوية '\u2066{0}\u2069' عدد \u2066{1}\u2069 مرة مما يستهلك المعالج ومساحة السجلات.",
            [PortableTextKeys.DoctorDockerLoopRecommendation] = "افحص السجلات عبر 'docker logs \u2066{0}\u2069' وأصلح إعداد الحاوية أو أوقفها يدوياً.",
            [PortableTextKeys.RelocatorTitle] = "نقل كاش المطورين إلى هارد داخلي آخر",
            [PortableTextKeys.RelocatorSubtitle] = "انقل كاش NuGet وnpm وpip نهائياً خارج \u2066C:\\\u2069 إلى هارد داخلي ثابت ومعتمد. يتم استبعاد الفلاشات والهاردات الخارجية عبر USB تلقائياً.",
            [PortableTextKeys.RelocatorCurrentSizeLabel] = "حجم كاش المطورين على \u2066C:\\\u2069",
            [PortableTextKeys.RelocatorTargetDriveLabel] = "الهارد الداخلي المستهدف",
            [PortableTextKeys.RelocatorBlockedFormat] = "أغلق أدوات التطوير المفتوحة أولاً قبل النقل: \u2066{0}\u2069",
            [PortableTextKeys.RelocatorActionButton] = "نقل كاش المطورين الآن",
            [PortableTextKeys.RelocatorBusyStatus] = "جاري نقل كاش المطورين وتحديث متغيرات البيئة...",
            [PortableTextKeys.RelocatorSuccessFormat] = "تم نقل كاش المطورين إلى \u2066{0}\u2069 وتوفير \u2066{1}\u2069 على \u2066C:\\\u2069. أعد تشغيل الطرفيات أو بيئات التطوير لتفعيل المسار الجديد.",
            [PortableTextKeys.RelocatorFailedFormat] = "تعذر إكمال النقل: \u2066{0}\u2069"
        }.ToFrozenDictionary(StringComparer.Ordinal);
}
