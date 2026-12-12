using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Safety;

namespace Cclean.Portable;

public static class PortableCategoryIds
{
    public const string TempFiles = "temp-files";
    public const string CrashReports = "crash-reports";
    public const string BrowserChrome = "browser-chrome";
    public const string BrowserEdge = "browser-edge";
    public const string BrowserBrave = "browser-brave";
    public const string BrowserFirefox = "browser-firefox";
    public const string AppCaches = "app-caches";
    public const string WindowsUpdateCache = "windows-update-cache";
    public const string RecycleBin = "recycle-bin";
    public const string DevCaches = "dev-caches";
}

public sealed class PortableCatalogBuilder(
    IFileSystemBoundary fileSystem,
    ISystemEnvironmentBoundary systemEnvironment)
{
    private const double StaleTempMinAgeHours = 24;
    private const double VsInstallerMinAgeHours = 6;
    private const double CrashDumpMinAgeHours = 24;
    private const string VsInstallerDirNameRegex = @"^[a-z0-9]{8}\.[a-z0-9]{3}$";
    private const string VsInstallerRequiredChildFile = "vs_installer.exe";
    private const string ChromiumDefaultProfileName = "Default";
    private const string ChromiumProfilePrefix = "Profile ";
    private const string MsixTeamsWebViewDefaultRelativePath =
        @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default";
    private const string NetworkServiceDeliveryOptRelativePath =
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache";

    private static readonly string[] CrashDumpGlobs = ["*.dmp", "*.hdmp", "*.mdmp"];
    private static readonly string[] ExplorerThumbnailGlobs = ["thumbcache_*.db", "iconcache_*.db"];

    private static readonly CacheLeafSpec[] ChromiumCacheLeaves =
    [
        new(@"Cache\Cache_Data", "cache-data"),
        new("Code Cache", "code-cache"),
        new("GPUCache", "gpu-cache"),
        new(@"Service Worker\CacheStorage", "sw-cache-storage"),
        new("DawnCache", "dawn-cache"),
        new("DawnGraphiteCache", "dawn-graphite-cache"),
        new("DawnWebGPUCache", "dawn-webgpu-cache")
    ];

    private static readonly CacheLeafSpec[] DiscordCacheLeaves =
    [
        new(@"Cache\Cache_Data", "cache-data"),
        new("Code Cache", "code-cache"),
        new("GPUCache", "gpu-cache"),
        new("DawnCache", "dawn-cache")
    ];

    private static readonly CacheLeafSpec[] ClassicTeamsCacheLeaves =
    [
        new("Cache", "classic-cache"),
        new("Code Cache", "classic-code-cache"),
        new("GPUCache", "classic-gpu-cache")
    ];

    private static readonly CacheLeafSpec[] MsixTeamsCacheLeaves =
    [
        new(@"Cache\Cache_Data", "msix-cache-data"),
        new("Code Cache", "msix-code-cache"),
        new("GPUCache", "msix-gpu-cache")
    ];

    private static readonly CacheLeafSpec[] AdobeCacheLeaves =
    [
        new("Media Cache Files", "media-cache-files"),
        new("Media Cache", "media-cache"),
        new("Peak Files", "peak-files")
    ];

    private static readonly ChromiumBrowserSpec[] ChromiumBrowsers =
    [
        new(
            PortableCategoryIds.BrowserChrome,
            PortableTextKeys.CatBrowserChromeTitle,
            PortableTextKeys.CatBrowserChromeDesc,
            @"Google\Chrome\User Data",
            "chrome"),
        new(
            PortableCategoryIds.BrowserEdge,
            PortableTextKeys.CatBrowserEdgeTitle,
            PortableTextKeys.CatBrowserEdgeDesc,
            @"Microsoft\Edge\User Data",
            "msedge"),
        new(
            PortableCategoryIds.BrowserBrave,
            PortableTextKeys.CatBrowserBraveTitle,
            PortableTextKeys.CatBrowserBraveDesc,
            @"BraveSoftware\Brave-Browser\User Data",
            "brave")
    ];

    private readonly IFileSystemBoundary _fileSystem = fileSystem
        ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly ISystemEnvironmentBoundary _systemEnvironment = systemEnvironment
        ?? throw new ArgumentNullException(nameof(systemEnvironment));

    public IReadOnlyList<PortableCategoryDefinition> BuildCatalog(string targetDrive, bool isElevated)
    {
        string normalizedTargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        CatalogEnvironment environment = ResolveEnvironment(normalizedTargetDrive, isElevated);

        return
        [
            BuildTempFilesCategory(environment),
            BuildCrashReportsCategory(environment),
            BuildChromiumCategory(ChromiumBrowsers[0], environment),
            BuildChromiumCategory(ChromiumBrowsers[1], environment),
            BuildChromiumCategory(ChromiumBrowsers[2], environment),
            BuildFirefoxCategory(environment),
            BuildAppCachesCategory(environment),
            BuildWindowsUpdateCategory(environment),
            BuildRecycleBinCategory(),
            BuildDevCachesCategory(environment)
        ];
    }

    private CatalogEnvironment ResolveEnvironment(string targetDrive, bool isElevated)
    {
        string? userProfile = ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Local");
        string? appData = ReadTrimmedEnvironmentVariable("APPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Roaming");
        string? temp = ReadTrimmedEnvironmentVariable("TEMP")
            ?? ReadTrimmedEnvironmentVariable("TMP")
            ?? CombineIfBasePresent(localAppData, "Temp");
        string winDir = ReadTrimmedEnvironmentVariable("WINDIR")
            ?? ReadTrimmedEnvironmentVariable("SystemRoot")
            ?? Path.Combine(targetDrive, "Windows");
        string programData = ReadTrimmedEnvironmentVariable("ProgramData")
            ?? ReadTrimmedEnvironmentVariable("ALLUSERSPROFILE")
            ?? Path.Combine(targetDrive, "ProgramData");

        return new CatalogEnvironment
        {
            TargetDrive = targetDrive,
            IsElevated = isElevated,
            Temp = temp,
            LocalAppData = localAppData,
            AppData = appData,
            WinDir = winDir,
            ProgramData = programData
        };
    }

    private PortableCategoryDefinition BuildTempFilesCategory(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = CollectTempRules(environment);
        IReadOnlyList<PortableCategoryRuleGroup> ruleGroups = WrapSingleRuleGroup(PortableCategoryIds.TempFiles, rules);

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.TempFiles,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatTempFilesTitle,
            DescriptionKey = PortableTextKeys.CatTempFilesDesc,
            CheckedByDefault = true,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = false,
            BlockingProcessNames = [],
            RuleGroups = ruleGroups,
            DetectedOnMachine = HasAnyExistingRuleRoot(ruleGroups)
        };
    }

    private List<ResolvedAgeDeleteRule> CollectTempRules(CatalogEnvironment environment)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<ResolvedAgeDeleteRule> rules = [];

        string?[] userTempCandidates = [environment.Temp, CombineIfBasePresent(environment.LocalAppData, "Temp")];
        foreach (string? candidate in userTempCandidates)
        {
            string? normalizedRoot = TryNormalizeSafeRuleRoot(candidate, environment.TargetDrive);
            if (normalizedRoot is not null && seenRoots.Add(normalizedRoot))
            {
                rules.AddRange(BuildUserTempRules($"temp-user-{seenRoots.Count}", normalizedRoot));
            }
        }

        if (environment.IsElevated)
        {
            string? windowsTempRoot = TryNormalizeSafeRuleRoot(Path.Combine(environment.WinDir, "Temp"), environment.TargetDrive);
            if (windowsTempRoot is not null && seenRoots.Add(windowsTempRoot))
            {
                rules.AddRange(BuildWindowsTempRules(windowsTempRoot));
            }
        }

        return rules;
    }

    private static IReadOnlyList<ResolvedAgeDeleteRule> BuildUserTempRules(string prefix, string normalizedRoot) =>
    [
        CreateSimpleRule($"{prefix}-files", normalizedRoot, TargetEntryKind.File, StaleTempMinAgeHours),
        CreateEmptyDirectoryRule($"{prefix}-empty-dirs", normalizedRoot, StaleTempMinAgeHours),
        new ResolvedAgeDeleteRule
        {
            Id = $"{prefix}-vs-installer-dirs",
            Tier = RuleTier.Safe,
            ResolvedRoot = normalizedRoot,
            TargetKind = TargetEntryKind.Directory,
            NameRegex = VsInstallerDirNameRegex,
            RequiredChildFile = VsInstallerRequiredChildFile,
            EmptyOnly = false,
            GlobPatterns = [],
            MinAgeHours = VsInstallerMinAgeHours
        }
    ];

    private static IReadOnlyList<ResolvedAgeDeleteRule> BuildWindowsTempRules(string normalizedRoot) =>
    [
        CreateSimpleRule("temp-windows-files", normalizedRoot, TargetEntryKind.File, StaleTempMinAgeHours),
        CreateEmptyDirectoryRule("temp-windows-empty-dirs", normalizedRoot, StaleTempMinAgeHours)
    ];

    private PortableCategoryDefinition BuildCrashReportsCategory(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = CollectCrashReportRules(environment);
        IReadOnlyList<PortableCategoryRuleGroup> ruleGroups = WrapSingleRuleGroup(PortableCategoryIds.CrashReports, rules);

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.CrashReports,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatCrashReportsTitle,
            DescriptionKey = PortableTextKeys.CatCrashReportsDesc,
            CheckedByDefault = true,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = false,
            BlockingProcessNames = [],
            RuleGroups = ruleGroups,
            DetectedOnMachine = HasAnyExistingRuleRoot(ruleGroups)
        };
    }

    private List<ResolvedAgeDeleteRule> CollectCrashReportRules(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        string? crashDumpsRoot = TryNormalizeSafeRuleRoot(
            CombineIfBasePresent(environment.LocalAppData, "CrashDumps"),
            environment.TargetDrive);

        if (crashDumpsRoot is not null)
        {
            rules.Add(CreateGlobFileRule("crash-dumps-files", crashDumpsRoot, CrashDumpGlobs, CrashDumpMinAgeHours));
        }

        rules.AddRange(BuildWerRules(
            "wer-local",
            CombineIfBasePresent(environment.LocalAppData, "Microsoft", "Windows", "WER"),
            environment.TargetDrive));

        if (environment.IsElevated)
        {
            rules.AddRange(BuildWerRules(
                "wer-programdata",
                Path.Combine(environment.ProgramData, "Microsoft", "Windows", "WER"),
                environment.TargetDrive));
        }

        return rules;
    }

    private List<ResolvedAgeDeleteRule> BuildWerRules(string idPrefix, string? werBasePath, string targetDrive)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
            $"{idPrefix}-archive",
            CombineIfBasePresent(werBasePath, "ReportArchive"),
            targetDrive));
        rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
            $"{idPrefix}-queue",
            CombineIfBasePresent(werBasePath, "ReportQueue"),
            targetDrive));
        return rules;
    }

    private PortableCategoryDefinition BuildChromiumCategory(
        ChromiumBrowserSpec browserSpec,
        CatalogEnvironment environment)
    {
        string? userDataRoot = TryNormalizeExistingSafeDirectory(
            CombineIfBasePresent(environment.LocalAppData, browserSpec.RelativeUserDataPath),
            environment.TargetDrive);

        bool detected = userDataRoot is not null;
        List<ResolvedAgeDeleteRule> rules = detected
            ? DiscoverChromiumCacheRules(browserSpec.CategoryId, userDataRoot!, environment.TargetDrive)
            : [];

        return new PortableCategoryDefinition
        {
            Id = browserSpec.CategoryId,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = browserSpec.TitleKey,
            DescriptionKey = browserSpec.DescriptionKey,
            CheckedByDefault = true,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = true,
            BlockingProcessNames = [browserSpec.ProcessName],
            RuleGroups = WrapSingleRuleGroup(browserSpec.CategoryId, rules),
            DetectedOnMachine = detected
        };
    }

    private List<ResolvedAgeDeleteRule> DiscoverChromiumCacheRules(
        string categoryId,
        string userDataRoot,
        string targetDrive)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        foreach (DirectoryEntrySnapshot profileDir in EnumerateSafeSubdirectories(userDataRoot))
        {
            if (IsChromiumProfileDirectoryName(profileDir.Name))
            {
                rules.AddRange(DiscoverChromiumProfileLeaves(categoryId, profileDir, targetDrive));
            }
        }

        return rules;
    }

    private List<ResolvedAgeDeleteRule> DiscoverChromiumProfileLeaves(
        string categoryId,
        DirectoryEntrySnapshot profileDir,
        string targetDrive)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        string profileToken = SanitizeRuleIdToken(profileDir.Name);

        foreach (CacheLeafSpec leaf in ChromiumCacheLeaves)
        {
            string? leafRoot = TryNormalizeExistingSafeDirectory(
                Path.Combine(profileDir.FullPath, leaf.RelativePath),
                targetDrive);
            if (leafRoot is not null)
            {
                rules.AddRange(BuildFileAndDirectoryRules($"{categoryId}-{profileToken}-{leaf.RuleToken}", leafRoot));
            }
        }

        return rules;
    }

    private PortableCategoryDefinition BuildFirefoxCategory(CatalogEnvironment environment)
    {
        string? profilesRoot = TryNormalizeExistingSafeDirectory(
            CombineIfBasePresent(environment.LocalAppData, "Mozilla", "Firefox", "Profiles"),
            environment.TargetDrive);

        bool detected = profilesRoot is not null;
        List<ResolvedAgeDeleteRule> rules = detected
            ? DiscoverFirefoxCacheRules(profilesRoot!, environment.TargetDrive)
            : [];

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.BrowserFirefox,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatBrowserFirefoxTitle,
            DescriptionKey = PortableTextKeys.CatBrowserFirefoxDesc,
            CheckedByDefault = true,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = true,
            BlockingProcessNames = ["firefox"],
            RuleGroups = WrapSingleRuleGroup(PortableCategoryIds.BrowserFirefox, rules),
            DetectedOnMachine = detected
        };
    }

    private List<ResolvedAgeDeleteRule> DiscoverFirefoxCacheRules(string profilesRoot, string targetDrive)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        foreach (DirectoryEntrySnapshot profileDir in EnumerateSafeSubdirectories(profilesRoot))
        {
            string? cache2Root = TryNormalizeExistingSafeDirectory(
                Path.Combine(profileDir.FullPath, "cache2"),
                targetDrive);
            if (cache2Root is not null)
            {
                string profileToken = SanitizeRuleIdToken(profileDir.Name);
                rules.AddRange(BuildFileAndDirectoryRules(
                    $"{PortableCategoryIds.BrowserFirefox}-{profileToken}-cache2",
                    cache2Root));
            }
        }

        return rules;
    }

    private PortableCategoryDefinition BuildAppCachesCategory(CatalogEnvironment environment)
    {
        PortableCategoryRuleGroup[] candidates =
        [
            BuildDiscordRuleGroup(environment),
            BuildSpotifyRuleGroup(environment),
            BuildTeamsRuleGroup(environment),
            BuildAdobeRuleGroup(environment),
            BuildExplorerThumbnailsRuleGroup(environment)
        ];
        List<PortableCategoryRuleGroup> populatedGroups = candidates.Where(group => group.Rules.Count > 0).ToList();

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.AppCaches,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatAppCachesTitle,
            DescriptionKey = PortableTextKeys.CatAppCachesDesc,
            CheckedByDefault = true,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = false,
            BlockingProcessNames = [],
            RuleGroups = populatedGroups,
            DetectedOnMachine = HasAnyExistingRuleRoot(populatedGroups)
        };
    }

    private PortableCategoryRuleGroup BuildDiscordRuleGroup(CatalogEnvironment environment) =>
        new()
        {
            GroupId = "discord",
            Rules = BuildLeafRules(
                "app-discord",
                CombineIfBasePresent(environment.AppData, "discord"),
                DiscordCacheLeaves,
                environment.TargetDrive),
            RequiredClosedProcesses = ["Discord", "DiscordCanary", "DiscordPTB"]
        };

    private PortableCategoryRuleGroup BuildSpotifyRuleGroup(CatalogEnvironment environment) =>
        new()
        {
            GroupId = "spotify",
            Rules = BuildFileAndDirectoryRulesForSafeRoot(
                "app-spotify-data",
                CombineIfBasePresent(environment.LocalAppData, "Spotify", "Data"),
                environment.TargetDrive),
            RequiredClosedProcesses = ["Spotify"]
        };

    private PortableCategoryRuleGroup BuildTeamsRuleGroup(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = BuildLeafRules(
            "app-teams",
            CombineIfBasePresent(environment.AppData, "Microsoft", "Teams"),
            ClassicTeamsCacheLeaves,
            environment.TargetDrive);
        rules.AddRange(BuildLeafRules(
            "app-teams",
            CombineIfBasePresent(environment.LocalAppData, MsixTeamsWebViewDefaultRelativePath),
            MsixTeamsCacheLeaves,
            environment.TargetDrive));

        return new PortableCategoryRuleGroup
        {
            GroupId = "teams",
            Rules = rules,
            RequiredClosedProcesses = ["Teams", "ms-teams"]
        };
    }

    private PortableCategoryRuleGroup BuildAdobeRuleGroup(CatalogEnvironment environment) =>
        new()
        {
            GroupId = "adobe",
            Rules = BuildLeafRules(
                "app-adobe",
                CombineIfBasePresent(environment.AppData, "Adobe", "Common"),
                AdobeCacheLeaves,
                environment.TargetDrive),
            RequiredClosedProcesses = ["AfterFX", "Adobe Premiere Pro", "Adobe Media Encoder", "Photoshop"]
        };

    private PortableCategoryRuleGroup BuildExplorerThumbnailsRuleGroup(CatalogEnvironment environment)
    {
        string? explorerRoot = TryNormalizeSafeRuleRoot(
            CombineIfBasePresent(environment.LocalAppData, "Microsoft", "Windows", "Explorer"),
            environment.TargetDrive);

        IReadOnlyList<ResolvedAgeDeleteRule> rules = explorerRoot is null
            ? []
            : [CreateGlobFileRule("app-explorer-thumbnails", explorerRoot, ExplorerThumbnailGlobs, minAgeHours: 0)];

        return new PortableCategoryRuleGroup
        {
            GroupId = "explorer-thumbnails",
            Rules = rules,
            RequiredClosedProcesses = []
        };
    }

    private PortableCategoryDefinition BuildWindowsUpdateCategory(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = CollectWindowsUpdateRules(environment);
        IReadOnlyList<PortableCategoryRuleGroup> ruleGroups = WrapSingleRuleGroup(
            PortableCategoryIds.WindowsUpdateCache,
            rules);

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.WindowsUpdateCache,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatWindowsUpdateTitle,
            DescriptionKey = PortableTextKeys.CatWindowsUpdateDesc,
            CheckedByDefault = environment.IsElevated,
            RequiresElevation = true,
            RequiresWindowsUpdateIdle = true,
            HideWhenAbsent = false,
            BlockingProcessNames = [],
            RuleGroups = ruleGroups,
            DetectedOnMachine = HasAnyExistingRuleRoot(ruleGroups)
        };
    }

    private List<ResolvedAgeDeleteRule> CollectWindowsUpdateRules(CatalogEnvironment environment)
    {
        List<ResolvedAgeDeleteRule> rules = [];
        rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
            "wu-software-distribution",
            Path.Combine(environment.WinDir, "SoftwareDistribution", "Download"),
            environment.TargetDrive));
        rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
            "wu-delivery-opt-network-service",
            Path.Combine(environment.WinDir, NetworkServiceDeliveryOptRelativePath),
            environment.TargetDrive));
        rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
            "wu-delivery-opt-programdata",
            Path.Combine(environment.ProgramData, "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
            environment.TargetDrive));
        return rules;
    }

    private static PortableCategoryDefinition BuildRecycleBinCategory() =>
        new()
        {
            Id = PortableCategoryIds.RecycleBin,
            Kind = PortableCategoryKind.RecycleBin,
            TitleKey = PortableTextKeys.CatRecycleBinTitle,
            DescriptionKey = PortableTextKeys.CatRecycleBinDesc,
            CheckedByDefault = false,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = false,
            BlockingProcessNames = [],
            RuleGroups = [],
            DetectedOnMachine = true
        };

    private PortableCategoryDefinition BuildDevCachesCategory(CatalogEnvironment environment)
    {
        PortableCategoryRuleGroup[] candidates =
        [
            BuildExistingDevCacheGroup(
                "nuget-http-cache",
                ["dotnet", "devenv", "rider64"],
                [CombineIfBasePresent(environment.LocalAppData, "NuGet", "v3-cache")],
                environment.TargetDrive),
            BuildExistingDevCacheGroup(
                "npm-cache",
                ["node", "Code"],
                [
                    CombineIfBasePresent(environment.LocalAppData, "npm-cache"),
                    CombineIfBasePresent(environment.AppData, "npm-cache")
                ],
                environment.TargetDrive),
            BuildExistingDevCacheGroup(
                "pip-cache",
                ["python", "pythonw", "pip"],
                [CombineIfBasePresent(environment.LocalAppData, "pip", "cache")],
                environment.TargetDrive)
        ];
        List<PortableCategoryRuleGroup> detectedGroups = candidates.Where(group => group.Rules.Count > 0).ToList();

        return new PortableCategoryDefinition
        {
            Id = PortableCategoryIds.DevCaches,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatDevCachesTitle,
            DescriptionKey = PortableTextKeys.CatDevCachesDesc,
            CheckedByDefault = false,
            RequiresElevation = false,
            RequiresWindowsUpdateIdle = false,
            HideWhenAbsent = true,
            BlockingProcessNames = [],
            RuleGroups = detectedGroups,
            DetectedOnMachine = detectedGroups.Count > 0
        };
    }

    private PortableCategoryRuleGroup BuildExistingDevCacheGroup(
        string groupId,
        IReadOnlyList<string> requiredClosedProcesses,
        IReadOnlyList<string?> candidatePaths,
        string targetDrive)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<ResolvedAgeDeleteRule> rules = [];

        foreach (string? candidatePath in candidatePaths)
        {
            string? existingRoot = TryNormalizeExistingSafeDirectory(candidatePath, targetDrive);
            if (existingRoot is not null && seenRoots.Add(existingRoot))
            {
                rules.AddRange(BuildFileAndDirectoryRules($"dev-{groupId}-{seenRoots.Count}", existingRoot));
            }
        }

        return new PortableCategoryRuleGroup
        {
            GroupId = groupId,
            Rules = rules,
            RequiredClosedProcesses = requiredClosedProcesses
        };
    }

    private List<ResolvedAgeDeleteRule> BuildLeafRules(
        string ruleIdPrefix,
        string? basePath,
        IReadOnlyList<CacheLeafSpec> leafSpecs,
        string targetDrive)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return [];
        }

        List<ResolvedAgeDeleteRule> rules = [];
        foreach (CacheLeafSpec leaf in leafSpecs)
        {
            rules.AddRange(BuildFileAndDirectoryRulesForSafeRoot(
                $"{ruleIdPrefix}-{leaf.RuleToken}",
                Path.Combine(basePath, leaf.RelativePath),
                targetDrive));
        }

        return rules;
    }

    private IReadOnlyList<ResolvedAgeDeleteRule> BuildFileAndDirectoryRulesForSafeRoot(
        string ruleIdPrefix,
        string? candidatePath,
        string targetDrive)
    {
        string? normalizedRoot = TryNormalizeSafeRuleRoot(candidatePath, targetDrive);
        return normalizedRoot is null
            ? []
            : BuildFileAndDirectoryRules(ruleIdPrefix, normalizedRoot);
    }

    private static IReadOnlyList<ResolvedAgeDeleteRule> BuildFileAndDirectoryRules(
        string ruleIdPrefix,
        string normalizedRoot) =>
    [
        CreateSimpleRule($"{ruleIdPrefix}-files", normalizedRoot, TargetEntryKind.File, minAgeHours: 0),
        CreateSimpleRule($"{ruleIdPrefix}-dirs", normalizedRoot, TargetEntryKind.Directory, minAgeHours: 0)
    ];

    private static ResolvedAgeDeleteRule CreateSimpleRule(
        string id,
        string normalizedRoot,
        TargetEntryKind targetKind,
        double minAgeHours) =>
        new()
        {
            Id = id,
            Tier = RuleTier.Safe,
            ResolvedRoot = normalizedRoot,
            TargetKind = targetKind,
            EmptyOnly = false,
            GlobPatterns = [],
            MinAgeHours = minAgeHours
        };

    private static ResolvedAgeDeleteRule CreateEmptyDirectoryRule(
        string id,
        string normalizedRoot,
        double minAgeHours) =>
        new()
        {
            Id = id,
            Tier = RuleTier.Safe,
            ResolvedRoot = normalizedRoot,
            TargetKind = TargetEntryKind.Directory,
            EmptyOnly = true,
            GlobPatterns = [],
            MinAgeHours = minAgeHours
        };

    private static ResolvedAgeDeleteRule CreateGlobFileRule(
        string id,
        string normalizedRoot,
        IReadOnlyList<string> globPatterns,
        double minAgeHours) =>
        new()
        {
            Id = id,
            Tier = RuleTier.Safe,
            ResolvedRoot = normalizedRoot,
            TargetKind = TargetEntryKind.File,
            EmptyOnly = false,
            GlobPatterns = globPatterns,
            MinAgeHours = minAgeHours
        };

    private string? TryNormalizeSafeRuleRoot(string? rawPath, string targetDrive)
    {
        string? normalizedPath = TryNormalizeTargetDriveSubpath(rawPath, targetDrive);
        if (normalizedPath is null || HasReparseOrCloudAncestor(normalizedPath))
        {
            return null;
        }

        if (_fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
            && !IsSafeDirectoryAttributes(rawAttributes))
        {
            return null;
        }

        return normalizedPath;
    }

    private string? TryNormalizeExistingSafeDirectory(string? rawPath, string targetDrive)
    {
        string? normalizedPath = TryNormalizeTargetDriveSubpath(rawPath, targetDrive);
        if (normalizedPath is null || HasReparseOrCloudAncestor(normalizedPath))
        {
            return null;
        }

        if (!_fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
            || !IsSafeDirectoryAttributes(rawAttributes))
        {
            return null;
        }

        return normalizedPath;
    }

    private string? TryNormalizeTargetDriveSubpath(string? rawPath, string targetDrive)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !PathNormalization.HasValidDriveRootPrefix(rawPath))
        {
            return null;
        }

        string normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(rawPath));
        if (!PathNormalization.HasValidDriveRootPrefix(normalized) || PathNormalization.IsDriveRoot(normalized))
        {
            return null;
        }

        string rootDrive = PathNormalization.NormalizeDriveRoot(normalized[..3]);
        return string.Equals(rootDrive, targetDrive, StringComparison.OrdinalIgnoreCase)
            ? normalized
            : null;
    }

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<DirectoryEntrySnapshot> EnumerateSafeSubdirectories(string directoryPath)
    {
        try
        {
            return _fileSystem.EnumerateEntriesSkippingReparse(directoryPath)
                .Where(entry => entry.IsDirectory && IsSafeDirectoryAttributes(entry.RawAttributes))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private bool HasAnyExistingRuleRoot(IReadOnlyList<PortableCategoryRuleGroup> ruleGroups)
    {
        foreach (PortableCategoryRuleGroup group in ruleGroups)
        {
            foreach (ResolvedAgeDeleteRule rule in group.Rules)
            {
                if (_fileSystem.TryGetRawAttributes(rule.ResolvedRoot, out int rawAttributes)
                    && IsSafeDirectoryAttributes(rawAttributes))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? value = _systemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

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

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool IsChromiumProfileDirectoryName(string directoryName) =>
        string.Equals(directoryName, ChromiumDefaultProfileName, StringComparison.OrdinalIgnoreCase)
        || directoryName.StartsWith(ChromiumProfilePrefix, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<PortableCategoryRuleGroup> WrapSingleRuleGroup(
        string groupId,
        IReadOnlyList<ResolvedAgeDeleteRule> rules) =>
        rules.Count == 0
            ? []
            :
            [
                new PortableCategoryRuleGroup
                {
                    GroupId = groupId,
                    Rules = rules,
                    RequiredClosedProcesses = []
                }
            ];

    private static string SanitizeRuleIdToken(string rawName)
    {
        char[] buffer = new char[rawName.Length];
        for (int index = 0; index < rawName.Length; index++)
        {
            char character = rawName[index];
            buffer[index] = char.IsAsciiLetterOrDigit(character)
                ? char.ToLowerInvariant(character)
                : '-';
        }

        return new string(buffer);
    }

    private sealed record CacheLeafSpec(string RelativePath, string RuleToken);

    private sealed record ChromiumBrowserSpec(
        string CategoryId,
        string TitleKey,
        string DescriptionKey,
        string RelativeUserDataPath,
        string ProcessName);

    private sealed class CatalogEnvironment
    {
        public required string TargetDrive { get; init; }
        public required bool IsElevated { get; init; }
        public string? Temp { get; init; }
        public string? LocalAppData { get; init; }
        public string? AppData { get; init; }
        public required string WinDir { get; init; }
        public required string ProgramData { get; init; }
    }
}
