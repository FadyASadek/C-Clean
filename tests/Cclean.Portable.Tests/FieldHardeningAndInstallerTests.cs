using System.IO;
using System.Reflection;
using System.Windows;
using System.Xml.Linq;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Xunit;
using CcleanInstaller = Cclean.Installer;

namespace Cclean.Portable.Tests;

public sealed class FieldHardeningAndInstallerTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    private static readonly string[] V41AndDualModeLocalizationKeys =
    [
        PortableTextKeys.CatBrowserOperaTitle,
        PortableTextKeys.CatBrowserOperaDesc,
        PortableTextKeys.CatBrowserOperaGxTitle,
        PortableTextKeys.CatBrowserOperaGxDesc,
        PortableTextKeys.CatBrowserVivaldiTitle,
        PortableTextKeys.CatBrowserVivaldiDesc,
        PortableTextKeys.ModeInstalledDesktopBadge,
        PortableTextKeys.NotifyLowSpaceTitle,
        PortableTextKeys.NotifyLowSpaceBodyFormat,
        PortableTextKeys.NotifyDriftGrowthTitle,
        PortableTextKeys.NotifyDriftGrowthBodyFormat,
        PortableTextKeys.NotifyLowSpaceAndDriftBodyFormat
    ];

    private static readonly (string Key, object[] Args, string[] ExpectedTokens)[] NotificationFormatCases =
    [
        (PortableTextKeys.NotifyLowSpaceBodyFormat, ["8.50 GB", "3.4%"], ["8.50 GB", "3.4%"]),
        (PortableTextKeys.NotifyDriftGrowthBodyFormat, ["2.75 GB"], ["2.75 GB"]),
        (PortableTextKeys.NotifyLowSpaceAndDriftBodyFormat, ["6.20 GB", "3.10 GB"], ["6.20 GB", "3.10 GB"])
    ];

    [Fact]
    public async Task SingleInstanceGuard_AcquireContentionReleaseAndHandoffTimeout_BehavesDeterministically()
    {
        string mutexName = $"Local\\CCleanTest-{Guid.NewGuid():N}";
        const string expectedWindowTitle = "C-Clean Portable Test Window";
        SpyExistingWindowActivator spyActivator = new(activationResult: true);

        SingleInstanceGuard? guard1 = null;
        SingleInstanceGuard? guard2 = null;
        SingleInstanceGuard? guard3 = null;

        try
        {
            guard1 = SingleInstanceGuard.TryAcquire(
                mutexName: mutexName,
                acquireTimeout: TimeSpan.Zero,
                windowActivator: spyActivator,
                windowTitle: expectedWindowTitle);

            Assert.True(guard1.IsPrimaryInstance);
            Assert.False(guard1.ActivatedExistingInstance);
            Assert.Equal(0, spyActivator.CallCount);

            // Win32 named mutexes are re-entrant on the owning thread, so contention and handoff must run on distinct threads.
            guard2 = RunOnDedicatedThread(() => SingleInstanceGuard.TryAcquire(
                mutexName: mutexName,
                acquireTimeout: TimeSpan.Zero,
                windowActivator: spyActivator,
                windowTitle: expectedWindowTitle));

            Assert.False(guard2.IsPrimaryInstance);
            Assert.True(guard2.ActivatedExistingInstance);
            Assert.Equal(1, spyActivator.CallCount);
            Assert.Equal(expectedWindowTitle, spyActivator.LastWindowTitle);

            using ManualResetEventSlim guard3Started = new(initialState: false);
            Task<SingleInstanceGuard> guard3Task = Task.Factory.StartNew(
                () =>
                {
                    guard3Started.Set();
                    return SingleInstanceGuard.TryAcquire(
                        mutexName: mutexName,
                        acquireTimeout: TimeSpan.FromSeconds(2),
                        windowActivator: spyActivator,
                        windowTitle: expectedWindowTitle);
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            Assert.True(guard3Started.Wait(TimeSpan.FromSeconds(2)));
            Thread.Sleep(150);
            guard1.Release();

            guard3 = await guard3Task.WaitAsync(TimeSpan.FromSeconds(3));

            Assert.True(guard3.IsPrimaryInstance);
            Assert.False(guard3.ActivatedExistingInstance);
            Assert.Equal(1, spyActivator.CallCount);
        }
        finally
        {
            guard3?.Dispose();
            guard2?.Dispose();
            guard1?.Dispose();
        }
    }

    [Fact]
    public void WindowsElevationLauncher_BuildElevationArguments_QuotesValidProfileAndSidAndRejectsInjection()
    {
        string localUserArgs = WindowsElevationLauncher.BuildElevationArguments(
            @"C:\Users\Ahmed",
            "S-1-5-21-100-200-300-1001");
        Assert.Equal(
            "--target-profile \"C:\\Users\\Ahmed\" --target-sid \"S-1-5-21-100-200-300-1001\"",
            localUserArgs);

        string entraUserWithSpacesArgs = WindowsElevationLauncher.BuildElevationArguments(
            @"C:\Users\Fady Ashraf",
            "S-1-12-1-1-2-3-4");
        Assert.Equal(
            "--target-profile \"C:\\Users\\Fady Ashraf\" --target-sid \"S-1-12-1-1-2-3-4\"",
            entraUserWithSpacesArgs);

        string invalidSidArgs = WindowsElevationLauncher.BuildElevationArguments(
            @"C:\Users\Ahmed",
            "S-1-5-18");
        Assert.Equal("--target-profile \"C:\\Users\\Ahmed\"", invalidSidArgs);
        Assert.DoesNotContain("--target-sid", invalidSidArgs, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            string.Empty,
            WindowsElevationLauncher.BuildElevationArguments("C:\\Users\\A\" --evil", "S-1-5-21-100-200-300-1001"));
        Assert.Equal(
            string.Empty,
            WindowsElevationLauncher.BuildElevationArguments("C:\\Users\\Ahmed\n--evil", "S-1-5-21-100-200-300-1001"));
        Assert.Equal(
            string.Empty,
            WindowsElevationLauncher.BuildElevationArguments("C:\\Users\\Ahmed\r--evil", "S-1-5-21-100-200-300-1001"));
        Assert.Equal(
            string.Empty,
            WindowsElevationLauncher.BuildElevationArguments("C:\\Users\\Ahmed\0evil", "S-1-5-21-100-200-300-1001"));
    }

    [Fact]
    public void PortableStartupOptions_Parse_HandlesSmokeTestBackgroundCheckDataDirAndTargetProfile()
    {
        PortableStartupOptions smokeTest = PortableStartupOptions.Parse(["--smoke-test"]);
        Assert.True(smokeTest.IsSmokeTest);
        Assert.False(smokeTest.IsBackgroundCheck);
        Assert.False(smokeTest.ForceBackgroundCheck);
        Assert.Null(smokeTest.ExplicitDataDirectory);
        Assert.Null(smokeTest.RawTargetProfilePath);
        Assert.Null(smokeTest.RawTargetUserSid);

        PortableStartupOptions backgroundCheck = PortableStartupOptions.Parse(
            ["--background-check", "--data-dir", @"E:\sandbox\data"]);
        Assert.False(backgroundCheck.IsSmokeTest);
        Assert.True(backgroundCheck.IsBackgroundCheck);
        Assert.False(backgroundCheck.ForceBackgroundCheck);
        Assert.Equal(@"E:\sandbox\data", backgroundCheck.ExplicitDataDirectory);
        Assert.Null(backgroundCheck.RawTargetProfilePath);
        Assert.Null(backgroundCheck.RawTargetUserSid);

        PortableStartupOptions forcedBackgroundCheck = PortableStartupOptions.Parse(
            ["--BACKGROUND-CHECK", "--FORCE", "--data-dir", @"E:\sandbox\data"]);
        Assert.False(forcedBackgroundCheck.IsSmokeTest);
        Assert.True(forcedBackgroundCheck.IsBackgroundCheck);
        Assert.True(forcedBackgroundCheck.ForceBackgroundCheck);
        Assert.Equal(@"E:\sandbox\data", forcedBackgroundCheck.ExplicitDataDirectory);

        PortableStartupOptions inlineDataDir = PortableStartupOptions.Parse(
            [@"--data-dir=E:\sandbox\data"]);
        Assert.False(inlineDataDir.IsSmokeTest);
        Assert.False(inlineDataDir.IsBackgroundCheck);
        Assert.False(inlineDataDir.ForceBackgroundCheck);
        Assert.Equal(@"E:\sandbox\data", inlineDataDir.ExplicitDataDirectory);

        PortableStartupOptions targetProfile = PortableStartupOptions.Parse(
            ["--target-profile", @"C:\Users\Ahmed", "--target-sid", "S-1-5-21-1-2-3-1001"]);
        Assert.False(targetProfile.IsSmokeTest);
        Assert.False(targetProfile.IsBackgroundCheck);
        Assert.False(targetProfile.ForceBackgroundCheck);
        Assert.Null(targetProfile.ExplicitDataDirectory);
        Assert.Equal(@"C:\Users\Ahmed", targetProfile.RawTargetProfilePath);
        Assert.Equal("S-1-5-21-1-2-3-1001", targetProfile.RawTargetUserSid);

        PortableStartupOptions missingDataDirValue = PortableStartupOptions.Parse(
            ["--data-dir", "--background-check"]);
        Assert.True(missingDataDirValue.IsBackgroundCheck);
        Assert.False(missingDataDirValue.ForceBackgroundCheck);
        Assert.Null(missingDataDirValue.ExplicitDataDirectory);

        PortableStartupOptions forceNotConsumedAsDataDir = PortableStartupOptions.Parse(
            ["--data-dir", "--force"]);
        Assert.False(forceNotConsumedAsDataDir.IsBackgroundCheck);
        Assert.True(forceNotConsumedAsDataDir.ForceBackgroundCheck);
        Assert.Null(forceNotConsumedAsDataDir.ExplicitDataDirectory);
    }

    [Fact]
    public async Task MainViewModel_InstalledDesktopModeBadgeAndOperaVivaldiBrowserRetry_LocalizeLiveInEnglishAndArabic()
    {
        using FieldHardeningSandbox sandbox = new();
        string baseDir = sandbox.CreateSubPath("installed-app");
        string sandboxDataDir = sandbox.CreateSubPath("installed-data");
        Directory.CreateDirectory(baseDir);

        PortableStorageManager storageManager = PortableStorageManager.CreateAutoDetected(
            baseDir,
            explicitDataDirectory: sandboxDataDir);

        DriveSpaceSnapshot initialSpace = new(@"C:\", TotalBytes: 500 * GiB, FreeBytes: 80 * GiB);
        FakeBrowserRetryCleanupEngine engine = new(initialSpace, sandbox.CreateAuditLogPath())
        {
            Categories =
            [
                CreateTempFilesCategory(reclaimableBytes: 100 * MiB, itemCount: 25, isSelectable: true),
                CreateBrowserCategory(
                    PortableCategoryIds.BrowserOpera,
                    PortableTextKeys.CatBrowserOperaTitle,
                    PortableTextKeys.CatBrowserOperaDesc,
                    processName: "opera",
                    reclaimableBytes: 120 * MiB,
                    isRunning: true),
                CreateBrowserCategory(
                    PortableCategoryIds.BrowserVivaldi,
                    PortableTextKeys.CatBrowserVivaldiTitle,
                    PortableTextKeys.CatBrowserVivaldiDesc,
                    processName: "vivaldi",
                    reclaimableBytes: 80 * MiB,
                    isRunning: true)
            ]
        };

        MainViewModel viewModel = new(
            engine,
            storageManager,
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: false),
            new StubConfirmationPrompt(result: true));

        Assert.True(storageManager.IsInstalledDesktopMode);
        Assert.True(viewModel.IsInstalledDesktopMode);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.ModeInstalledDesktopBadge),
            viewModel.UsbStorageBadgeText);

        await viewModel.SmartCleanCommand.ExecuteAsync();

        Assert.Equal(1, engine.CleanCallCount);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(PortableCategoryIds.TempFiles, Assert.Single(engine.LastCleanedCategoryIds));
        Assert.Equal(PortableWorkflowStep.Summary, viewModel.CurrentStep);
        Assert.True(viewModel.HasBlockedBrowsersAfterClean);
        Assert.True(viewModel.RetryBlockedBrowsersCommand.CanExecute(null));
        Assert.Equal(200 * MiB, viewModel.BlockedBrowserEstimatedBytes);

        string formattedBlockedSize = DriftAnalyzer.FormatBytes(200 * MiB);
        string expectedEnglishBrowserNames =
            $"{LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.CatBrowserOperaTitle)}, "
            + $"{LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.CatBrowserVivaldiTitle)}";
        Assert.Contains("Opera", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Contains("Vivaldi", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.BrowserRetryBannerFormat,
                formattedBlockedSize,
                expectedEnglishBrowserNames),
            viewModel.BrowserRetryBannerText);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(FlowDirection.RightToLeft, viewModel.Loc.RootFlowDirection);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.ModeInstalledDesktopBadge),
            viewModel.UsbStorageBadgeText);
        Assert.True(File.Exists(storageManager.SettingsFilePath));

        string expectedArabicBrowserNames =
            $"{LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.CatBrowserOperaTitle)}, "
            + $"{LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.CatBrowserVivaldiTitle)}";
        Assert.Contains("Opera", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Contains("Vivaldi", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.BrowserRetryBannerFormat,
                formattedBlockedSize,
                expectedArabicBrowserNames),
            viewModel.BrowserRetryBannerText);

        viewModel.SetEnglishCommand.Execute(null);
        Assert.Equal(FlowDirection.LeftToRight, viewModel.Loc.RootFlowDirection);

        engine.Categories =
        [
            CreateTempFilesCategory(reclaimableBytes: 0L, itemCount: 0, isSelectable: false),
            CreateBrowserCategory(
                PortableCategoryIds.BrowserOpera,
                PortableTextKeys.CatBrowserOperaTitle,
                PortableTextKeys.CatBrowserOperaDesc,
                processName: "opera",
                reclaimableBytes: 120 * MiB,
                isRunning: false),
            CreateBrowserCategory(
                PortableCategoryIds.BrowserVivaldi,
                PortableTextKeys.CatBrowserVivaldiTitle,
                PortableTextKeys.CatBrowserVivaldiDesc,
                processName: "vivaldi",
                reclaimableBytes: 80 * MiB,
                isRunning: false)
        ];

        await viewModel.RetryBlockedBrowsersCommand.ExecuteAsync();

        Assert.Equal(2, engine.CleanCallCount);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(2, engine.LastCleanedCategoryIds.Count);
        Assert.Contains(PortableCategoryIds.BrowserOpera, engine.LastCleanedCategoryIds);
        Assert.Contains(PortableCategoryIds.BrowserVivaldi, engine.LastCleanedCategoryIds);
        Assert.Equal(PortableWorkflowStep.Summary, viewModel.CurrentStep);
        Assert.False(viewModel.HasBlockedBrowsersAfterClean);
        Assert.Equal(0L, viewModel.BlockedBrowserEstimatedBytes);
        Assert.Equal(string.Empty, viewModel.BrowserRetryBannerText);
        Assert.False(viewModel.RetryBlockedBrowsersCommand.CanExecute(null));
        Assert.Equal(300 * MiB, viewModel.SummaryTotalBytesFreed);
        Assert.Equal(initialSpace.FreeBytes, viewModel.FreeSpaceBeforeBytes);
        Assert.Equal(initialSpace.FreeBytes + (300 * MiB), viewModel.FreeSpaceAfterBytes);
    }

    [Fact]
    public void PackagingMetadata_PortableCsprojAndPublishUsbScript_DeclarePeMetadataZeroExtractAndPortableMarker()
    {
        string repoRoot = LocateRepositoryRoot();
        string portableCsprojPath = Path.Combine(repoRoot, "src", "Cclean.Portable", "Cclean.Portable.csproj");
        string publishScriptPath = Path.Combine(repoRoot, "scripts", "publish-usb.ps1");

        Assert.True(File.Exists(portableCsprojPath), $"Expected project file at '{portableCsprojPath}'.");
        Assert.True(File.Exists(publishScriptPath), $"Expected publish script at '{publishScriptPath}'.");

        XDocument projectDocument = XDocument.Load(portableCsprojPath);
        XElement? projectRoot = projectDocument.Root;
        Assert.NotNull(projectRoot);

        Assert.Equal("4.1.1", ReadRequiredXmlElementValue(projectRoot, "Version"));
        Assert.Equal("C-Clean Portable", ReadRequiredXmlElementValue(projectRoot, "Product"));
        Assert.Equal("Fady Ashraf", ReadRequiredXmlElementValue(projectRoot, "Company"));
        Assert.False(string.IsNullOrWhiteSpace(ReadRequiredXmlElementValue(projectRoot, "Description")));
        Assert.False(string.IsNullOrWhiteSpace(ReadRequiredXmlElementValue(projectRoot, "Copyright")));

        string publishScriptContent = File.ReadAllText(publishScriptPath);
        Assert.Contains("-p:IncludeNativeLibrariesForSelfExtract=false", publishScriptContent, StringComparison.Ordinal);
        Assert.Contains("portable.marker", publishScriptContent, StringComparison.Ordinal);
        Assert.Contains(".sha256", publishScriptContent, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalizationCatalog_AllV41AndDualModeKeys_Have100PercentEnArParity()
    {
        string[] definedTextKeys = typeof(PortableTextKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.True(definedTextKeys.Length >= 176);
        Assert.Equal(definedTextKeys.Length, definedTextKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(definedTextKeys.Length, LocalizationCatalog.English.Count);
        Assert.Equal(LocalizationCatalog.English.Count, LocalizationCatalog.Arabic.Count);

        Assert.All(definedTextKeys, key =>
        {
            Assert.True(LocalizationCatalog.English.TryGetValue(key, out string? englishText), $"Missing English key: {key}");
            Assert.True(LocalizationCatalog.Arabic.TryGetValue(key, out string? arabicText), $"Missing Arabic key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty English value for key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(arabicText), $"Empty Arabic value for key: {key}");
        });

        Assert.All(V41AndDualModeLocalizationKeys, key =>
        {
            string englishText = LocalizationCatalog.Get(PortableLanguage.English, key);
            string arabicText = LocalizationCatalog.Get(PortableLanguage.Arabic, key);
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty v4.1 English value for key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(arabicText), $"Empty v4.1 Arabic value for key: {key}");
            Assert.Equal(LocalizationCatalog.English[key], englishText);
            Assert.Equal(LocalizationCatalog.Arabic[key], arabicText);
        });

        foreach ((string key, object[] args, string[] expectedTokens) in NotificationFormatCases)
        {
            foreach (PortableLanguage language in new[] { PortableLanguage.English, PortableLanguage.Arabic })
            {
                string formatted = LocalizationCatalog.Format(language, key, args);
                Assert.False(string.IsNullOrWhiteSpace(formatted));
                Assert.DoesNotContain("{0", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2", formatted, StringComparison.Ordinal);

                foreach (string expectedToken in expectedTokens)
                {
                    Assert.Contains(expectedToken, formatted, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void InstallerCliOptions_Parse_HandlesAllSilentInstallUninstallShortcutAndSandboxFlags()
    {
        CcleanInstaller.InstallerCliOptions silentOptions = CcleanInstaller.InstallerCliOptions.Parse(
            [
                "--silent",
                "--install-dir", @"E:\sb\app",
                "--data-dir", @"E:\sb\data",
                "--no-desktop-shortcut",
                "--skip-shortcuts",
                "--skip-task",
                "--skip-registry"
            ],
            currentExecutablePath: @"E:\sb\C-Clean-Setup.exe");

        Assert.True(silentOptions.Silent);
        Assert.False(silentOptions.IsUninstall);
        Assert.False(silentOptions.PurgeData);
        Assert.Equal(@"E:\sb\app", silentOptions.InstallDirectory);
        Assert.Equal(@"E:\sb\data", silentOptions.DataDirectory);
        Assert.True(silentOptions.NoDesktopShortcut);
        Assert.True(silentOptions.SkipShortcuts);
        Assert.True(silentOptions.SkipTask);
        Assert.True(silentOptions.SkipRegistry);

        CcleanInstaller.InstallerOptions mappedOptions = silentOptions.ToInstallerOptions(@"E:\sb\C-Clean-Setup.exe");
        Assert.Equal(Path.GetFullPath(@"E:\sb\app"), mappedOptions.InstallDirectory);
        Assert.Equal(Path.GetFullPath(@"E:\sb\data"), mappedOptions.DataDirectory);
        Assert.False(mappedOptions.CreateDesktopShortcut);
        Assert.False(mappedOptions.RegisterScheduledTask);
        Assert.True(mappedOptions.SkipShortcuts);
        Assert.True(mappedOptions.SkipScheduledTask);
        Assert.True(mappedOptions.SkipRegistry);
        Assert.False(mappedOptions.PurgeUserDataOnUninstall);
        Assert.Equal(Path.GetFullPath(@"E:\sb\C-Clean-Setup.exe"), mappedOptions.CurrentInstallerExecutablePath);

        CcleanInstaller.InstallerCliOptions desktopOverride = CcleanInstaller.InstallerCliOptions.Parse(
            ["--no-desktop-shortcut", "--desktop-shortcut"],
            currentExecutablePath: @"E:\sb\C-Clean-Setup.exe");
        Assert.False(desktopOverride.NoDesktopShortcut);

        CcleanInstaller.InstallerCliOptions uninstallWithPurge = CcleanInstaller.InstallerCliOptions.Parse(
            ["--uninstall", "--purge-data"],
            currentExecutablePath: @"E:\sb\C-Clean-Setup.exe");
        Assert.True(uninstallWithPurge.IsUninstall);
        Assert.True(uninstallWithPurge.PurgeData);
        Assert.False(uninstallWithPurge.Silent);

        CcleanInstaller.InstallerCliOptions autoDetectedUninstall = CcleanInstaller.InstallerCliOptions.Parse(
            [],
            currentExecutablePath: @"E:\sb\app\Uninstall-CClean.exe");
        Assert.True(autoDetectedUninstall.IsUninstall);
        Assert.False(autoDetectedUninstall.PurgeData);
    }

    [Theory]
    [InlineData(@"E:\Apps\CClean\CClean.exe", "\"E:\\Apps\\CClean\\CClean.exe\" --background-check")]
    [InlineData(@"E:\Users\Fady Ashraf\AppData\Local\Programs\CClean\CClean.exe", "\"E:\\Users\\Fady Ashraf\\AppData\\Local\\Programs\\CClean\\CClean.exe\" --background-check")]
    public void InstallerEngine_BuildAutoStartRunCommand_QuotesExecutablePathWithBackgroundCheckArgument(
        string installedExePath,
        string expectedCommandLine)
    {
        string commandLine = CcleanInstaller.InstallerEngine.BuildAutoStartRunCommand(installedExePath);
        Assert.Equal(expectedCommandLine, commandLine);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("E:\\Apps\\A\"\\CClean.exe")]
    [InlineData("E:\\Apps\\CClean.exe\r--evil")]
    [InlineData("E:\\Apps\\CClean.exe\n--evil")]
    [InlineData("E:\\Apps\\CClean.exe\0evil")]
    public void InstallerEngine_BuildAutoStartRunCommand_RejectsEmptyQuotesAndControlCharacters(
        string? invalidExePath)
    {
        Assert.Throws<ArgumentException>(() => CcleanInstaller.InstallerEngine.BuildAutoStartRunCommand(invalidExePath!));
    }

    [Fact]
    public async Task InstallerEngine_InstallAsync_ExtractsPayloadRemovesStaleMarkerCreatesShortcutsRegistersHkcuRunAndTimeOnlyTask()
    {
        using FieldHardeningSandbox sandbox = new();
        string installDir = sandbox.CreateSubPath(@"Programs\CClean");
        string dataDir = sandbox.CreateSubPath("CCleanData");
        string startMenuShortcutPath = sandbox.CreateSubPath(@"StartMenu\C-Clean.lnk");
        string desktopShortcutPath = sandbox.CreateSubPath(@"Desktop\C-Clean.lnk");
        string installerSourceExePath = sandbox.CreateStubFile(@"source\C-Clean-Setup.exe", "stub-installer-binary");

        Directory.CreateDirectory(installDir);
        string staleMarkerPath = Path.Combine(installDir, CcleanInstaller.InstallerEngine.PortableMarkerFileName);
        File.WriteAllBytes(staleMarkerPath, []);

        FakePayloadProvider payloadProvider = new("stub-cclean-payload-executable"u8.ToArray());
        SpyUninstallRegistryBoundary registry = new();
        SpyShortcutBoundary shortcuts = new();
        SpyUserRunRegistryBoundary userRunRegistry = new();
        SpyScheduledTaskBoundary scheduledTasks = new();

        CcleanInstaller.InstallerEngine engine = CreateInstallerEngine(
            payloadProvider,
            registry,
            shortcuts,
            userRunRegistry,
            scheduledTasks);
        CcleanInstaller.InstallerOptions options = new()
        {
            InstallDirectory = installDir,
            DataDirectory = dataDir,
            StartMenuShortcutPath = startMenuShortcutPath,
            DesktopShortcutPath = desktopShortcutPath,
            CreateDesktopShortcut = true,
            RegisterScheduledTask = true,
            CurrentInstallerExecutablePath = installerSourceExePath
        };

        CcleanInstaller.InstallOperationResult result = await engine.InstallAsync(options);

        string expectedExePath = Path.Combine(installDir, CcleanInstaller.InstallerEngine.InstalledAppExecutableName);
        string expectedUninstallerPath = Path.Combine(installDir, CcleanInstaller.InstallerEngine.UninstallerExecutableName);
        string expectedRunCommand = $"\"{expectedExePath}\" --background-check";

        Assert.True(result.Succeeded);
        Assert.Equal(expectedExePath, result.InstalledExecutablePath);
        Assert.True(result.ShortcutsCreated);
        Assert.True(result.RegistryRegistered);
        Assert.True(result.AutoStartRunRegistered);
        Assert.True(result.ScheduledTaskRegistered);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.HkcuRunAndScheduledTask, result.AutoTrackingMode);
        Assert.False(result.DataPurged);
        Assert.True(File.Exists(expectedExePath));
        Assert.True(File.Exists(expectedUninstallerPath));
        Assert.False(File.Exists(staleMarkerPath));
        Assert.Equal(PortableRuntimeMode.InstalledDesktop, PortableStorageManager.DetectRuntimeMode(installDir));

        Assert.Equal(2, shortcuts.Created.Count);
        RecordedShortcut startMenuShortcut = Assert.Single(
            shortcuts.Created,
            item => string.Equals(item.ShortcutPath, startMenuShortcutPath, StringComparison.OrdinalIgnoreCase));
        RecordedShortcut desktopShortcut = Assert.Single(
            shortcuts.Created,
            item => string.Equals(item.ShortcutPath, desktopShortcutPath, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expectedExePath, startMenuShortcut.TargetExePath);
        Assert.Equal(installDir, startMenuShortcut.WorkingDirectory);
        Assert.Equal($"{expectedExePath},0", startMenuShortcut.IconPath);
        Assert.Equal(expectedExePath, desktopShortcut.TargetExePath);
        Assert.Equal(installDir, desktopShortcut.WorkingDirectory);
        Assert.Equal($"{expectedExePath},0", desktopShortcut.IconPath);

        RecordedUserRunCommand registeredRun = Assert.Single(userRunRegistry.Registered);
        Assert.Equal("CClean-AutoHealthCheck", registeredRun.ValueName);
        Assert.Equal(expectedRunCommand, registeredRun.CommandLine);
        Assert.True(userRunRegistry.IsRunCommandRegistered("CClean-AutoHealthCheck"));

        CcleanInstaller.UninstallRegistrationInfo registration = Assert.Single(registry.Registered);
        Assert.Equal("CClean", registration.AppKeyName);
        Assert.Equal("C-Clean", registration.DisplayName);
        Assert.Equal("Fady Ashraf", registration.Publisher);
        Assert.Equal("4.1.1", registration.DisplayVersion);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.HkcuRunAndScheduledTask, registration.AutoTrackingMode);
        Assert.Equal(installDir, registration.InstallLocation);
        Assert.Equal($"{expectedExePath},0", registration.DisplayIcon);
        Assert.Contains("--uninstall", registration.UninstallString, StringComparison.Ordinal);
        Assert.Contains(expectedUninstallerPath, registration.UninstallString, StringComparison.OrdinalIgnoreCase);

        RecordedScheduledTask registeredTask = Assert.Single(scheduledTasks.Registered);
        Assert.Equal("CClean-AutoHealthCheck", registeredTask.TaskName);

        XDocument taskDocument = XDocument.Parse(registeredTask.TaskXmlContent);
        XNamespace taskNs = CcleanInstaller.InstallerEngine.ScheduledTaskNamespace;
        Assert.Equal(expectedExePath, Assert.Single(taskDocument.Descendants(taskNs + "Command")).Value);
        Assert.Equal("--background-check", Assert.Single(taskDocument.Descendants(taskNs + "Arguments")).Value);
        Assert.Empty(taskDocument.Descendants(taskNs + "LogonTrigger"));
        XElement timeTrigger = Assert.Single(taskDocument.Descendants(taskNs + "TimeTrigger"));
        Assert.Equal("P3D", Assert.Single(timeTrigger.Descendants(taskNs + "Interval")).Value);
        Assert.Equal("false", Assert.Single(timeTrigger.Descendants(taskNs + "StopAtDurationEnd")).Value);
        Assert.Equal("2026-01-01T00:00:00", Assert.Single(timeTrigger.Descendants(taskNs + "StartBoundary")).Value);
        Assert.Equal("true", Assert.Single(timeTrigger.Descendants(taskNs + "Enabled")).Value);
        Assert.Equal("true", Assert.Single(taskDocument.Descendants(taskNs + "Hidden")).Value);
        Assert.Equal("LeastPrivilege", Assert.Single(taskDocument.Descendants(taskNs + "RunLevel")).Value);
    }

    [Fact]
    public async Task InstallerEngine_InstallAsync_WhenSchtasksAccessDenied_SucceedsWithoutRollbackAndFallsBackToHkcuRun()
    {
        // Regression test for unelevated standard-user installs where schtasks.exe fails with "ERROR: Access is denied."
        using FieldHardeningSandbox sandbox = new();
        string installDir = sandbox.CreateSubPath(@"standard-user\Programs\CClean");
        string dataDir = sandbox.CreateSubPath(@"standard-user\CCleanData");
        string startMenuShortcutPath = sandbox.CreateSubPath(@"standard-user\StartMenu\C-Clean.lnk");
        string desktopShortcutPath = sandbox.CreateSubPath(@"standard-user\Desktop\C-Clean.lnk");
        string installerSourceExePath = sandbox.CreateStubFile(@"standard-user\source\C-Clean-Setup.exe", "stub-installer-binary");

        FakePayloadProvider payloadProvider = new("stub-cclean-payload-executable"u8.ToArray());
        SpyUninstallRegistryBoundary registry = new();
        SpyShortcutBoundary shortcuts = new();
        SpyUserRunRegistryBoundary userRunRegistry = new();
        SpyScheduledTaskBoundary deniedTasks = new()
        {
            RegisterException = new InvalidOperationException(
                "Failed to register scheduled task 'CClean-AutoHealthCheck' (exit code 1): ERROR: Access is denied."),
            UnregisterException = new InvalidOperationException(
                "Failed to remove scheduled task 'CClean-AutoHealthCheck' (exit code 1): ERROR: Access is denied.")
        };

        CcleanInstaller.InstallerEngine engine = CreateInstallerEngine(
            payloadProvider,
            registry,
            shortcuts,
            userRunRegistry,
            deniedTasks);
        CcleanInstaller.InstallerOptions options = new()
        {
            InstallDirectory = installDir,
            DataDirectory = dataDir,
            StartMenuShortcutPath = startMenuShortcutPath,
            DesktopShortcutPath = desktopShortcutPath,
            CreateDesktopShortcut = true,
            RegisterScheduledTask = true,
            CurrentInstallerExecutablePath = installerSourceExePath
        };

        CcleanInstaller.InstallOperationResult installResult = await engine.InstallAsync(options);

        string expectedExePath = Path.Combine(installDir, CcleanInstaller.InstallerEngine.InstalledAppExecutableName);
        string expectedUninstallerPath = Path.Combine(installDir, CcleanInstaller.InstallerEngine.UninstallerExecutableName);
        string expectedRunCommand = $"\"{expectedExePath}\" --background-check";

        Assert.True(installResult.Succeeded);
        Assert.Null(installResult.ErrorMessage);
        Assert.True(installResult.AutoStartRunRegistered);
        Assert.False(installResult.ScheduledTaskRegistered);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.HkcuRun, installResult.AutoTrackingMode);
        Assert.True(File.Exists(expectedExePath));
        Assert.True(File.Exists(expectedUninstallerPath));
        Assert.Equal(2, shortcuts.Created.Count);
        Assert.Empty(shortcuts.Deleted);
        Assert.Empty(registry.RemovedKeys);
        Assert.Empty(userRunRegistry.RemovedValues);
        Assert.Empty(deniedTasks.Registered);

        CcleanInstaller.UninstallRegistrationInfo registration = Assert.Single(registry.Registered);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.HkcuRun, registration.AutoTrackingMode);

        RecordedUserRunCommand registeredRun = Assert.Single(userRunRegistry.Registered);
        Assert.Equal("CClean-AutoHealthCheck", registeredRun.ValueName);
        Assert.Equal(expectedRunCommand, registeredRun.CommandLine);
        Assert.True(userRunRegistry.IsRunCommandRegistered("CClean-AutoHealthCheck"));

        CcleanInstaller.InstallOperationResult uninstallResult = await engine.UninstallAsync(
            options with { CurrentInstallerExecutablePath = null });

        Assert.True(uninstallResult.Succeeded);
        Assert.Null(uninstallResult.ErrorMessage);
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(userRunRegistry.RemovedValues));
        Assert.False(userRunRegistry.IsRunCommandRegistered("CClean-AutoHealthCheck"));
        Assert.Equal("CClean", Assert.Single(registry.RemovedKeys));
        Assert.Equal(2, shortcuts.Deleted.Count);
        Assert.False(File.Exists(expectedExePath));
        Assert.False(File.Exists(expectedUninstallerPath));
    }

    [Fact]
    public async Task InstallerEngine_InstallAsync_WhenAutoTrackingDisabled_SkipsUserRunAndScheduledTaskWithModeNone()
    {
        using FieldHardeningSandbox sandbox = new();
        string installDir = sandbox.CreateSubPath(@"no-autotracking\Programs\CClean");
        string dataDir = sandbox.CreateSubPath(@"no-autotracking\CCleanData");
        string startMenuShortcutPath = sandbox.CreateSubPath(@"no-autotracking\StartMenu\C-Clean.lnk");
        string desktopShortcutPath = sandbox.CreateSubPath(@"no-autotracking\Desktop\C-Clean.lnk");

        FakePayloadProvider payloadProvider = new("stub-cclean-payload-executable"u8.ToArray());
        SpyUninstallRegistryBoundary registry = new();
        SpyShortcutBoundary shortcuts = new();
        SpyUserRunRegistryBoundary userRunRegistry = new();
        SpyScheduledTaskBoundary scheduledTasks = new();

        CcleanInstaller.InstallerEngine engine = CreateInstallerEngine(
            payloadProvider,
            registry,
            shortcuts,
            userRunRegistry,
            scheduledTasks);
        CcleanInstaller.InstallerOptions options = new()
        {
            InstallDirectory = installDir,
            DataDirectory = dataDir,
            StartMenuShortcutPath = startMenuShortcutPath,
            DesktopShortcutPath = desktopShortcutPath,
            RegisterScheduledTask = false
        };

        CcleanInstaller.InstallOperationResult result = await engine.InstallAsync(options);

        Assert.True(result.Succeeded);
        Assert.False(result.AutoStartRunRegistered);
        Assert.False(result.ScheduledTaskRegistered);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.None, result.AutoTrackingMode);
        Assert.Empty(userRunRegistry.Registered);
        Assert.Empty(scheduledTasks.Registered);
        Assert.Equal(CcleanInstaller.AutoTrackingModes.None, Assert.Single(registry.Registered).AutoTrackingMode);
    }

    [Fact]
    public async Task InstallerEngine_InstallAsync_WhenUninstallRegistryFails_RollsBackFilesShortcutsUserRunAndScheduledTaskCleanly()
    {
        using FieldHardeningSandbox sandbox = new();
        string installDir = sandbox.CreateSubPath(@"rollback\Programs\CClean");
        string dataDir = sandbox.CreateSubPath(@"rollback\CCleanData");
        string startMenuShortcutPath = sandbox.CreateSubPath(@"rollback\StartMenu\C-Clean.lnk");
        string desktopShortcutPath = sandbox.CreateSubPath(@"rollback\Desktop\C-Clean.lnk");
        string installerSourceExePath = sandbox.CreateStubFile(@"rollback\source\C-Clean-Setup.exe", "stub-installer-binary");

        FakePayloadProvider payloadProvider = new("stub-cclean-payload-executable"u8.ToArray());
        SpyUninstallRegistryBoundary failingRegistry = new()
        {
            RegisterException = new InvalidOperationException("Simulated HKCU Uninstall registry failure.")
        };
        SpyShortcutBoundary shortcuts = new();
        SpyUserRunRegistryBoundary userRunRegistry = new();
        SpyScheduledTaskBoundary scheduledTasks = new();

        CcleanInstaller.InstallerEngine engine = CreateInstallerEngine(
            payloadProvider,
            failingRegistry,
            shortcuts,
            userRunRegistry,
            scheduledTasks);
        CcleanInstaller.InstallerOptions options = new()
        {
            InstallDirectory = installDir,
            DataDirectory = dataDir,
            StartMenuShortcutPath = startMenuShortcutPath,
            DesktopShortcutPath = desktopShortcutPath,
            CreateDesktopShortcut = true,
            RegisterScheduledTask = true,
            CurrentInstallerExecutablePath = installerSourceExePath
        };

        CcleanInstaller.InstallOperationResult result = await engine.InstallAsync(options);

        Assert.False(result.Succeeded);
        Assert.Contains("Simulated HKCU Uninstall registry failure.", result.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(scheduledTasks.Unregistered));
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(userRunRegistry.RemovedValues));
        Assert.False(userRunRegistry.IsRunCommandRegistered("CClean-AutoHealthCheck"));
        Assert.Equal(2, shortcuts.Deleted.Count);
        Assert.Contains(startMenuShortcutPath, shortcuts.Deleted);
        Assert.Contains(desktopShortcutPath, shortcuts.Deleted);
        Assert.False(File.Exists(Path.Combine(installDir, CcleanInstaller.InstallerEngine.InstalledAppExecutableName)));
        Assert.False(File.Exists(Path.Combine(installDir, CcleanInstaller.InstallerEngine.UninstallerExecutableName)));
        Assert.False(Directory.Exists(installDir));
        Assert.False(Directory.Exists(dataDir));
    }

    [Fact]
    public async Task InstallerEngine_UninstallAsync_PreservesUserDataByDefaultAndPurgesOnlyWhenRequested()
    {
        using FieldHardeningSandbox sandbox = new();
        string installDir = sandbox.CreateSubPath(@"uninstall\Programs\CClean");
        string dataDir = sandbox.CreateSubPath(@"uninstall\CCleanData");
        string startMenuShortcutPath = sandbox.CreateSubPath(@"uninstall\StartMenu\C-Clean.lnk");
        string desktopShortcutPath = sandbox.CreateSubPath(@"uninstall\Desktop\C-Clean.lnk");

        string installedExePath = sandbox.CreateStubFile(@"uninstall\Programs\CClean\CClean.exe", "installed-exe");
        string uninstallerExePath = sandbox.CreateStubFile(@"uninstall\Programs\CClean\Uninstall-CClean.exe", "uninstaller-exe");
        string dbPath = sandbox.CreateStubFile(@"uninstall\CCleanData\cclean.db", "sqlite-snapshot-payload");

        FakePayloadProvider payloadProvider = new("unused"u8.ToArray());
        SpyUninstallRegistryBoundary preserveRegistry = new();
        SpyShortcutBoundary preserveShortcuts = new();
        SpyUserRunRegistryBoundary preserveUserRun = new();
        SpyScheduledTaskBoundary preserveTasks = new();

        CcleanInstaller.InstallerEngine preserveEngine = CreateInstallerEngine(
            payloadProvider,
            preserveRegistry,
            preserveShortcuts,
            preserveUserRun,
            preserveTasks);
        CcleanInstaller.InstallerOptions preserveOptions = new()
        {
            InstallDirectory = installDir,
            DataDirectory = dataDir,
            StartMenuShortcutPath = startMenuShortcutPath,
            DesktopShortcutPath = desktopShortcutPath,
            PurgeUserDataOnUninstall = false
        };

        CcleanInstaller.InstallOperationResult preserveResult = await preserveEngine.UninstallAsync(preserveOptions);

        Assert.True(preserveResult.Succeeded);
        Assert.False(preserveResult.DataPurged);
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(preserveUserRun.RemovedValues));
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(preserveTasks.Unregistered));
        Assert.Equal(2, preserveShortcuts.Deleted.Count);
        Assert.Contains(startMenuShortcutPath, preserveShortcuts.Deleted);
        Assert.Contains(desktopShortcutPath, preserveShortcuts.Deleted);
        Assert.Equal("CClean", Assert.Single(preserveRegistry.RemovedKeys));
        Assert.False(File.Exists(installedExePath));
        Assert.False(File.Exists(uninstallerExePath));
        Assert.True(File.Exists(dbPath));
        Assert.Equal("sqlite-snapshot-payload", File.ReadAllText(dbPath));

        sandbox.CreateStubFile(@"uninstall\Programs\CClean\CClean.exe", "installed-exe");
        sandbox.CreateStubFile(@"uninstall\Programs\CClean\Uninstall-CClean.exe", "uninstaller-exe");

        SpyUninstallRegistryBoundary purgeRegistry = new();
        SpyShortcutBoundary purgeShortcuts = new();
        SpyUserRunRegistryBoundary purgeUserRun = new();
        SpyScheduledTaskBoundary purgeTasks = new();
        CcleanInstaller.InstallerEngine purgeEngine = CreateInstallerEngine(
            payloadProvider,
            purgeRegistry,
            purgeShortcuts,
            purgeUserRun,
            purgeTasks);

        CcleanInstaller.InstallOperationResult purgeResult = await purgeEngine.UninstallAsync(
            preserveOptions with { PurgeUserDataOnUninstall = true });

        Assert.True(purgeResult.Succeeded);
        Assert.True(purgeResult.DataPurged);
        Assert.Equal("CClean-AutoHealthCheck", Assert.Single(purgeUserRun.RemovedValues));
        Assert.False(File.Exists(installedExePath));
        Assert.False(File.Exists(uninstallerExePath));
        Assert.False(Directory.Exists(dataDir));
        Assert.False(File.Exists(dbPath));

        SpyUninstallRegistryBoundary driveRootRegistry = new();
        SpyShortcutBoundary driveRootShortcuts = new();
        SpyUserRunRegistryBoundary driveRootUserRun = new();
        SpyScheduledTaskBoundary driveRootTasks = new();
        CcleanInstaller.InstallerEngine driveRootEngine = CreateInstallerEngine(
            payloadProvider,
            driveRootRegistry,
            driveRootShortcuts,
            driveRootUserRun,
            driveRootTasks);

        CcleanInstaller.InstallOperationResult driveRootResult = await driveRootEngine.UninstallAsync(
            new CcleanInstaller.InstallerOptions
            {
                InstallDirectory = installDir,
                DataDirectory = @"E:\",
                StartMenuShortcutPath = startMenuShortcutPath,
                DesktopShortcutPath = desktopShortcutPath,
                PurgeUserDataOnUninstall = true
            });

        Assert.False(driveRootResult.Succeeded);
        Assert.False(driveRootResult.DataPurged);
        Assert.Contains("drive root", driveRootResult.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(driveRootUserRun.RemovedValues);
        Assert.Empty(driveRootTasks.Unregistered);
        Assert.Empty(driveRootShortcuts.Deleted);
        Assert.Empty(driveRootRegistry.RemovedKeys);
    }

    private static CcleanInstaller.InstallerEngine CreateInstallerEngine(
        CcleanInstaller.IPayloadProvider payloadProvider,
        CcleanInstaller.IUninstallRegistryBoundary registryBoundary,
        CcleanInstaller.IShortcutBoundary shortcutBoundary,
        CcleanInstaller.IUserRunRegistryBoundary userRunRegistryBoundary,
        CcleanInstaller.IScheduledTaskBoundary scheduledTaskBoundary) =>
        new(new CcleanInstaller.InstallerBoundaries(
            payloadProvider,
            registryBoundary,
            shortcutBoundary,
            userRunRegistryBoundary,
            scheduledTaskBoundary));

    private static T RunOnDedicatedThread<T>(Func<T> action) =>
        Task.Factory.StartNew(
                action,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)
            .GetAwaiter()
            .GetResult();

    private static string ReadRequiredXmlElementValue(XElement root, string localName)
    {
        XElement? element = root
            .Descendants()
            .FirstOrDefault(candidate => string.Equals(candidate.Name.LocalName, localName, StringComparison.Ordinal));
        Assert.NotNull(element);
        return element.Value.Trim();
    }

    private static string LocateRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "cclean.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing 'cclean.sln' starting from '{AppContext.BaseDirectory}'.");
    }

    private static PortableCategoryScanItem CreateTempFilesCategory(
        long reclaimableBytes,
        long itemCount,
        bool isSelectable) =>
        new()
        {
            Id = PortableCategoryIds.TempFiles,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatTempFilesTitle,
            DescriptionKey = PortableTextKeys.CatTempFilesDesc,
            CheckedByDefault = true,
            IsVisible = true,
            IsSelectable = isSelectable,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = true
        };

    private static PortableCategoryScanItem CreateBrowserCategory(
        string id,
        string titleKey,
        string descriptionKey,
        string processName,
        long reclaimableBytes,
        bool isRunning) =>
        new()
        {
            Id = id,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = titleKey,
            DescriptionKey = descriptionKey,
            CheckedByDefault = true,
            IsVisible = true,
            IsSelectable = !isRunning,
            BlockReason = isRunning ? PortableCategoryBlockReason.BrowserRunning : PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = isRunning ? [processName] : [],
            RequiredClosedProcesses = [processName],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = 40,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = true
        };

    private sealed class SpyExistingWindowActivator(bool activationResult) : IExistingWindowActivator
    {
        private int _callCount;
        private string? _lastWindowTitle;

        public int CallCount => Volatile.Read(ref _callCount);

        public string? LastWindowTitle => Volatile.Read(ref _lastWindowTitle);

        public bool TryActivateExistingWindow(string windowTitle)
        {
            Interlocked.Increment(ref _callCount);
            Volatile.Write(ref _lastWindowTitle, windowTitle);
            return activationResult;
        }
    }

    private sealed class StubElevationLauncher(bool succeeds) : IElevationLauncher
    {
        public bool TryRestartElevated() => succeeds;
    }

    private sealed class StubConfirmationPrompt(bool result) : IUserConfirmationPrompt
    {
        public bool Confirm(string title, string message) => result;
    }

    private sealed class FakeBrowserRetryCleanupEngine(
        DriveSpaceSnapshot initialDriveSpace,
        string expectedAuditPath) : IPortableCleanupEngine
    {
        private DriveSpaceSnapshot _currentDriveSpace = initialDriveSpace;

        public required IReadOnlyList<PortableCategoryScanItem> Categories { get; set; }

        public bool IsElevated => false;

        public bool IsReadOnlyUsbFallback => false;

        public string TargetDrive => _currentDriveSpace.DriveRoot;

        public string MachineName => "FIELD-HARDENING-TEST-PC";

        public int CleanCallCount { get; private set; }

        public HashSet<string>? LastCleanedCategoryIds { get; private set; }

        public DriveSpaceSnapshot GetCurrentDriveSpace() => _currentDriveSpace;

        public Task<PortableScanResult> ScanAsync(
            IProgress<PortableScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long totalReclaimable = Categories
                .Where(item => item.IsVisible)
                .Sum(item => item.ReclaimableBytes);
            long safeDefaultReclaimable = Categories
                .Where(item => item.IsVisible && item.IsSelectable && item.CheckedByDefault)
                .Sum(item => item.ReclaimableBytes);

            progress?.Report(new PortableScanProgress(
                CompletedCategories: Categories.Count,
                TotalCategories: Categories.Count,
                CurrentCategoryTitleKey: PortableTextKeys.CatTempFilesTitle,
                DiscoveredBytesSoFar: totalReclaimable));

            return Task.FromResult(new PortableScanResult
            {
                ScannedAtUtc = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                IsElevated = IsElevated,
                IsWindowsUpdateActive = false,
                DriveSpace = _currentDriveSpace,
                Categories = Categories,
                TotalReclaimableBytes = totalReclaimable,
                SafeDefaultReclaimableBytes = safeDefaultReclaimable
            });
        }

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            ExecuteClean(scanResult, selectedCategoryIds, progress, cancellationToken);

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IReadOnlySet<string>? selectedSubItemIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            ExecuteClean(scanResult, selectedCategoryIds, progress, cancellationToken);

        private Task<PortableCleanResult> ExecuteClean(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IProgress<PortableCleanProgress>? progress,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CleanCallCount++;
            LastCleanedCategoryIds = selectedCategoryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<PortableCategoryAuditEntry> outcomes = [];
            long bytesFreed = 0L;
            int totalDeleted = 0;

            foreach (PortableCategoryScanItem category in scanResult.Categories)
            {
                if (!LastCleanedCategoryIds.Contains(category.Id))
                {
                    outcomes.Add(new PortableCategoryAuditEntry
                    {
                        CategoryId = category.Id,
                        Status = PortableCategoryCleanStatus.SkippedUnselected,
                        BytesFreed = 0L,
                        DeletedCount = 0,
                        LockedSkippedCount = 0,
                        GuardrailRejectedCount = 0,
                        Details = "Unselected"
                    });
                    continue;
                }

                bytesFreed += category.ReclaimableBytes;
                totalDeleted += (int)category.ItemCount;
                outcomes.Add(new PortableCategoryAuditEntry
                {
                    CategoryId = category.Id,
                    Status = PortableCategoryCleanStatus.Cleaned,
                    BytesFreed = category.ReclaimableBytes,
                    DeletedCount = (int)category.ItemCount,
                    LockedSkippedCount = 0,
                    GuardrailRejectedCount = 0,
                    Details = "Cleaned"
                });
            }

            DriveSpaceSnapshot updatedDriveSpace = _currentDriveSpace with
            {
                FreeBytes = _currentDriveSpace.FreeBytes + bytesFreed
            };
            _currentDriveSpace = updatedDriveSpace;

            progress?.Report(new PortableCleanProgress(
                CompletedCategories: LastCleanedCategoryIds.Count,
                TotalCategories: LastCleanedCategoryIds.Count,
                CurrentCategoryTitleKey: PortableTextKeys.CatTempFilesTitle,
                BytesFreedSoFar: bytesFreed));

            PortableCleanAuditReport auditReport = new()
            {
                SchemaVersion = 1,
                CleanedAtUtc = new DateTime(2026, 12, 13, 12, 5, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                WasElevated = IsElevated,
                TotalBytesFreed = bytesFreed,
                FreeSpaceBeforeBytes = scanResult.DriveSpace.FreeBytes,
                FreeSpaceAfterBytes = updatedDriveSpace.FreeBytes,
                TotalDeletedCount = totalDeleted,
                TotalLockedSkippedCount = 0,
                TotalGuardrailRejectedCount = 0,
                CategoryOutcomes = outcomes
            };

            return Task.FromResult(new PortableCleanResult
            {
                AuditReport = auditReport,
                UpdatedDriveSpace = updatedDriveSpace,
                AuditLogPath = expectedAuditPath,
                SavedAuditToUsb = true,
                IsReadOnlyFallback = false
            });
        }
    }

    private sealed class FakePayloadProvider(byte[] payloadBytes) : CcleanInstaller.IPayloadProvider
    {
        public async Task ExtractAppExecutableAsync(string destinationExePath, CancellationToken cancellationToken)
        {
            FieldHardeningSandbox.ThrowIfOnSystemDriveC(destinationExePath);
            string? parentDirectory = Path.GetDirectoryName(destinationExePath);
            if (!string.IsNullOrWhiteSpace(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            await File.WriteAllBytesAsync(destinationExePath, payloadBytes, cancellationToken);
        }
    }

    private sealed record RecordedShortcut(
        string ShortcutPath,
        string TargetExePath,
        string WorkingDirectory,
        string Description,
        string IconPath);

    private sealed class SpyShortcutBoundary : CcleanInstaller.IShortcutBoundary
    {
        public List<RecordedShortcut> Created { get; } = [];

        public List<string> Deleted { get; } = [];

        public void CreateShortcut(
            string shortcutPath,
            string targetExePath,
            string workingDirectory,
            string description,
            string iconPath)
        {
            FieldHardeningSandbox.ThrowIfOnSystemDriveC(shortcutPath);
            Created.Add(new RecordedShortcut(shortcutPath, targetExePath, workingDirectory, description, iconPath));
        }

        public void DeleteShortcut(string shortcutPath)
        {
            FieldHardeningSandbox.ThrowIfOnSystemDriveC(shortcutPath);
            Deleted.Add(shortcutPath);
        }
    }

    private sealed class SpyUninstallRegistryBoundary : CcleanInstaller.IUninstallRegistryBoundary
    {
        public Exception? RegisterException { get; init; }

        public List<CcleanInstaller.UninstallRegistrationInfo> Registered { get; } = [];

        public List<string> RemovedKeys { get; } = [];

        public void RegisterPerUserUninstall(CcleanInstaller.UninstallRegistrationInfo registration)
        {
            if (RegisterException is not null)
            {
                throw RegisterException;
            }

            Registered.Add(registration);
        }

        public void RemovePerUserUninstall(string appKeyName) =>
            RemovedKeys.Add(appKeyName);
    }

    private sealed record RecordedUserRunCommand(string ValueName, string CommandLine);

    private sealed class SpyUserRunRegistryBoundary : CcleanInstaller.IUserRunRegistryBoundary
    {
        private readonly Dictionary<string, string> _activeValues = new(StringComparer.OrdinalIgnoreCase);

        public List<RecordedUserRunCommand> Registered { get; } = [];

        public List<string> RemovedValues { get; } = [];

        public void RegisterRunCommand(string valueName, string commandLine)
        {
            _activeValues[valueName] = commandLine;
            Registered.Add(new RecordedUserRunCommand(valueName, commandLine));
        }

        public void RemoveRunCommand(string valueName)
        {
            _activeValues.Remove(valueName);
            RemovedValues.Add(valueName);
        }

        public bool IsRunCommandRegistered(string valueName) =>
            _activeValues.TryGetValue(valueName, out string? commandLine)
            && !string.IsNullOrWhiteSpace(commandLine);
    }

    private sealed record RecordedScheduledTask(string TaskName, string TaskXmlContent);

    private sealed class SpyScheduledTaskBoundary : CcleanInstaller.IScheduledTaskBoundary
    {
        public Exception? RegisterException { get; init; }

        public Exception? UnregisterException { get; init; }

        public List<RecordedScheduledTask> Registered { get; } = [];

        public List<string> Unregistered { get; } = [];

        public void RegisterTask(string taskName, string taskXmlContent)
        {
            if (RegisterException is not null)
            {
                throw RegisterException;
            }

            Registered.Add(new RecordedScheduledTask(taskName, taskXmlContent));
        }

        public void UnregisterTask(string taskName)
        {
            if (UnregisterException is not null)
            {
                throw UnregisterException;
            }

            Unregistered.Add(taskName);
        }

        public bool IsTaskRegistered(string taskName) =>
            Registered.Any(task => string.Equals(task.TaskName, taskName, StringComparison.OrdinalIgnoreCase))
            && !Unregistered.Contains(taskName, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FieldHardeningSandbox : IDisposable
    {
        private static readonly string SandboxesRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, ".field-hardening-installer-test-sandboxes"));

        private bool _disposed;

        public FieldHardeningSandbox()
        {
            RootPath = Path.GetFullPath(Path.Combine(SandboxesRoot, Guid.NewGuid().ToString("N")));
            ThrowIfOnSystemDriveC(RootPath);
            Directory.CreateDirectory(RootPath);
        }

        public string RootPath { get; }

        public string CreateSubPath(string relativePath)
        {
            string fullPath = Path.GetFullPath(Path.Combine(RootPath, relativePath));
            ThrowIfOnSystemDriveC(fullPath);
            return fullPath;
        }

        public string CreateStubFile(string relativePath, string content)
        {
            string fullPath = CreateSubPath(relativePath);
            string? parentDirectory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            File.WriteAllText(fullPath, content);
            return fullPath;
        }

        public string CreateAuditLogPath() =>
            CreateSubPath(Path.Combine("installed-data", "logs", "audit-field-hardening.json"));

        public static void ThrowIfOnSystemDriveC(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith("C:/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing to touch C:\\ path in test sandbox: {fullPath}");
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ThrowIfOnSystemDriveC(RootPath);

            if (Directory.Exists(RootPath))
            {
                ClearReadOnlyAttributes(RootPath);
                Directory.Delete(RootPath, recursive: true);
            }

            TryDeleteEmptyParentRoot();
        }

        private static void ClearReadOnlyAttributes(string rootDirectory)
        {
            foreach (string filePath in Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories))
            {
                FileAttributes attributes = File.GetAttributes(filePath);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(filePath, FileAttributes.Normal);
                }
            }
        }

        private static void TryDeleteEmptyParentRoot()
        {
            try
            {
                if (Directory.Exists(SandboxesRoot))
                {
                    Directory.Delete(SandboxesRoot, recursive: false);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
