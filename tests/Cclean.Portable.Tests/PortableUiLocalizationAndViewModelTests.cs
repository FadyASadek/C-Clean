using System.Collections;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Cclean.Serialization;
using Xunit;

namespace Cclean.Portable.Tests;

public sealed class PortableUiLocalizationAndViewModelTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    [Fact]
    public void LocalizationService_ToggleLanguage_SwitchesBetweenLtrEnglishAndRtlArabicLive()
    {
        LocalizationService loc = new(PortableLanguage.English);
        List<string?> changedProperties = [];
        int languageChangedCount = 0;

        loc.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        loc.LanguageChanged += (_, _) => languageChangedCount++;

        Assert.Equal(PortableLanguage.English, loc.CurrentLanguage);
        Assert.True(loc.IsEnglish);
        Assert.False(loc.IsArabic);
        Assert.Equal(FlowDirection.LeftToRight, loc.RootFlowDirection);
        Assert.Equal(LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.ScanButton), loc[PortableTextKeys.ScanButton]);

        loc.SetLanguage(PortableLanguage.English);
        Assert.Empty(changedProperties);
        Assert.Equal(0, languageChangedCount);

        loc.ToggleLanguage();

        Assert.Equal(PortableLanguage.Arabic, loc.CurrentLanguage);
        Assert.True(loc.IsArabic);
        Assert.False(loc.IsEnglish);
        Assert.Equal(FlowDirection.RightToLeft, loc.RootFlowDirection);
        Assert.Contains(Binding.IndexerName, changedProperties);
        Assert.Contains(nameof(LocalizationService.RootFlowDirection), changedProperties);
        Assert.Equal(1, languageChangedCount);
        Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.ScanButton), loc[PortableTextKeys.ScanButton]);
        Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.SafetyBannerText), loc[PortableTextKeys.SafetyBannerText]);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.SummaryFreedFormat, "160.0 MB"),
            loc.Format(PortableTextKeys.SummaryFreedFormat, "160.0 MB"));

        changedProperties.Clear();
        loc.ToggleLanguage();

        Assert.Equal(PortableLanguage.English, loc.CurrentLanguage);
        Assert.True(loc.IsEnglish);
        Assert.False(loc.IsArabic);
        Assert.Equal(FlowDirection.LeftToRight, loc.RootFlowDirection);
        Assert.Contains(Binding.IndexerName, changedProperties);
        Assert.Contains(nameof(LocalizationService.RootFlowDirection), changedProperties);
        Assert.Equal(2, languageChangedCount);
        Assert.Equal(LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.ScanButton), loc[PortableTextKeys.ScanButton]);
    }

    [Fact]
    public async Task MainViewModel_LiveArabicSwitchOnReview_ClampsBlockedSelectionsRelocalizesCardsAndPersistsUsbSettings()
    {
        using PortableTestSandbox sandbox = new();
        FakePortableCleanupEngine engine = CreateStandardScanEngine(sandbox);
        PortableStorageManager storageManager = new(sandbox.RootPath);
        LocalizationService loc = new(PortableLanguage.English);
        StubElevationLauncher elevationLauncher = new(succeeds: false);
        MainViewModel viewModel = new(engine, storageManager, loc, elevationLauncher);

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.Equal(PortableWorkflowStep.Review, viewModel.CurrentStep);
        Assert.True(viewModel.IsReview);
        Assert.Equal(5, viewModel.Categories.Count);
        Assert.DoesNotContain(viewModel.Categories, card => card.Id == PortableCategoryIds.BrowserFirefox);

        CategoryCardViewModel tempCard = FindCard(viewModel, PortableCategoryIds.TempFiles);
        CategoryCardViewModel chromeCard = FindCard(viewModel, PortableCategoryIds.BrowserChrome);
        CategoryCardViewModel windowsUpdateCard = FindCard(viewModel, PortableCategoryIds.WindowsUpdateCache);
        CategoryCardViewModel recycleBinCard = FindCard(viewModel, PortableCategoryIds.RecycleBin);
        CategoryCardViewModel devCachesCard = FindCard(viewModel, PortableCategoryIds.DevCaches);

        Assert.True(tempCard.IsSelected);
        Assert.False(recycleBinCard.IsSelected);
        Assert.False(devCachesCard.IsSelected);
        Assert.False(chromeCard.IsSelected);
        Assert.False(windowsUpdateCard.IsSelected);
        Assert.Equal("Amber", chromeCard.BadgeVisualKind);
        Assert.Equal("Info", windowsUpdateCard.BadgeVisualKind);
        Assert.True(recycleBinCard.HasRecycleBinSubtitle);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.RecycleBinItemsFormat, 7L),
            recycleBinCard.RecycleBinSubtitle);

        string selectedTotalBeforeClamp = viewModel.SelectedTotalText;
        chromeCard.IsSelected = true;
        windowsUpdateCard.IsSelected = true;

        Assert.False(chromeCard.IsSelected);
        Assert.False(windowsUpdateCard.IsSelected);
        Assert.Equal(selectedTotalBeforeClamp, viewModel.SelectedTotalText);

        List<string?> cardChangedProperties = [];
        recycleBinCard.PropertyChanged += (_, args) => cardChangedProperties.Add(args.PropertyName);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(FlowDirection.RightToLeft, viewModel.Loc.RootFlowDirection);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.ModeStandardBadge),
            viewModel.ModeBadgeText);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.UsbDataWritableBadge),
            viewModel.UsbStorageBadgeText);
        Assert.False(viewModel.IsReadOnlyUsbFallback);

        AssertCategoryCardLocalized(tempCard, PortableLanguage.Arabic, PortableTextKeys.CatTempFilesTitle, PortableTextKeys.CatTempFilesDesc, PortableTextKeys.BadgeSafeDefault);
        AssertCategoryCardLocalized(chromeCard, PortableLanguage.Arabic, PortableTextKeys.CatBrowserChromeTitle, PortableTextKeys.CatBrowserChromeDesc, PortableTextKeys.BadgeCloseBrowser);
        AssertCategoryCardLocalized(windowsUpdateCard, PortableLanguage.Arabic, PortableTextKeys.CatWindowsUpdateTitle, PortableTextKeys.CatWindowsUpdateDesc, PortableTextKeys.BadgeRequiresAdmin);
        AssertCategoryCardLocalized(recycleBinCard, PortableLanguage.Arabic, PortableTextKeys.CatRecycleBinTitle, PortableTextKeys.CatRecycleBinDesc, PortableTextKeys.BadgeOptional);
        AssertCategoryCardLocalized(devCachesCard, PortableLanguage.Arabic, PortableTextKeys.CatDevCachesTitle, PortableTextKeys.CatDevCachesDesc, PortableTextKeys.BadgeOptional);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.RecycleBinItemsFormat, 7L),
            recycleBinCard.RecycleBinSubtitle);
        Assert.Contains(nameof(CategoryCardViewModel.Title), cardChangedProperties);
        Assert.Contains(nameof(CategoryCardViewModel.Description), cardChangedProperties);
        Assert.Contains(nameof(CategoryCardViewModel.StatusBadgeText), cardChangedProperties);
        Assert.Contains(nameof(CategoryCardViewModel.RecycleBinSubtitle), cardChangedProperties);

        string settingsPath = Path.Combine(sandbox.RootPath, "C-Clean-Data", "settings.json");
        PortableTestSandbox.ThrowIfOnSystemDriveC(settingsPath);
        Assert.True(File.Exists(settingsPath));

        string rawJson = File.ReadAllText(settingsPath);
        Assert.Contains("\"languageCode\": \"ar\"", rawJson, StringComparison.Ordinal);

        PortableSettings? persisted = JsonSerializer.Deserialize(rawJson, CcleanJsonContext.Default.PortableSettings);
        Assert.NotNull(persisted);
        Assert.Equal("ar", persisted.LanguageCode);
        Assert.Equal(1, persisted.SchemaVersion);
    }

    [Fact]
    public async Task MainViewModel_FullScanReviewCleanSummaryLifecycle_GatesSelectionCleansOnlySelectedAndRelocalizesSummaryLive()
    {
        using PortableTestSandbox sandbox = new();
        FakePortableCleanupEngine engine = CreateStandardScanEngine(sandbox);
        PortableStorageManager storageManager = new(sandbox.RootPath);
        LocalizationService loc = new(PortableLanguage.English);
        MainViewModel viewModel = new(engine, storageManager, loc, new StubElevationLauncher(succeeds: false));

        Assert.True(viewModel.IsReadyToScan);
        Assert.False(viewModel.CleanCommand.CanExecute(null));

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.True(viewModel.IsReview);
        Assert.Equal("Completed", viewModel.Step1State);
        Assert.Equal("Active", viewModel.Step2State);
        Assert.Equal("Pending", viewModel.Step3State);

        CategoryCardViewModel tempCard = FindCard(viewModel, PortableCategoryIds.TempFiles);
        CategoryCardViewModel recycleBinCard = FindCard(viewModel, PortableCategoryIds.RecycleBin);

        tempCard.IsSelected = false;

        Assert.False(viewModel.CanCleanNow);
        Assert.True(viewModel.ShowNothingSelectedHint);
        Assert.False(viewModel.CleanCommand.CanExecute(null));
        Assert.Equal(DriftAnalyzer.FormatBytes(0), viewModel.SelectedTotalText);

        tempCard.IsSelected = true;
        recycleBinCard.IsSelected = true;

        long expectedSelectedBytes = (128 * MiB) + (32 * MiB);
        Assert.Equal(DriftAnalyzer.FormatBytes(expectedSelectedBytes), viewModel.SelectedTotalText);
        Assert.True(viewModel.CanCleanNow);
        Assert.False(viewModel.ShowNothingSelectedHint);
        Assert.True(viewModel.CleanCommand.CanExecute(null));

        await viewModel.CleanCommand.ExecuteAsync();

        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(2, engine.LastCleanedCategoryIds.Count);
        Assert.Contains(PortableCategoryIds.TempFiles, engine.LastCleanedCategoryIds);
        Assert.Contains(PortableCategoryIds.RecycleBin, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.DevCaches, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.BrowserChrome, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.WindowsUpdateCache, engine.LastCleanedCategoryIds);

        Assert.Equal(PortableWorkflowStep.Summary, viewModel.CurrentStep);
        Assert.True(viewModel.IsSummary);
        Assert.Equal("Completed", viewModel.Step1State);
        Assert.Equal("Completed", viewModel.Step2State);
        Assert.Equal("Completed", viewModel.Step3State);

        long expectedUpdatedFreeBytes = 90 * GiB + expectedSelectedBytes;
        Assert.Equal(DriftAnalyzer.FormatBytes(expectedUpdatedFreeBytes), viewModel.DriveFreeText);
        Assert.Equal(engine.ExpectedAuditPath, viewModel.SummaryAuditPath);
        Assert.True(viewModel.HasAuditPath);

        AssertSummaryLocalized(
            viewModel,
            PortableLanguage.English,
            expectedSelectedBytes,
            expectedUpdatedFreeBytes,
            deletedCount: 42,
            lockedSkippedCount: 3);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(FlowDirection.RightToLeft, viewModel.Loc.RootFlowDirection);
        AssertSummaryLocalized(
            viewModel,
            PortableLanguage.Arabic,
            expectedSelectedBytes,
            expectedUpdatedFreeBytes,
            deletedCount: 42,
            lockedSkippedCount: 3);
        Assert.Equal(engine.ExpectedAuditPath, viewModel.SummaryAuditPath);

        viewModel.SetEnglishCommand.Execute(null);

        Assert.Equal(FlowDirection.LeftToRight, viewModel.Loc.RootFlowDirection);
        AssertSummaryLocalized(
            viewModel,
            PortableLanguage.English,
            expectedSelectedBytes,
            expectedUpdatedFreeBytes,
            deletedCount: 42,
            lockedSkippedCount: 3);
    }

    [Fact]
    public void MainViewModel_ElevationCancelled_ShowsLiveLocalizedNoticeWithoutShutdown()
    {
        using PortableTestSandbox sandbox = new();
        FakePortableCleanupEngine engine = CreateStandardScanEngine(sandbox);
        MainViewModel viewModel = new(
            engine,
            new PortableStorageManager(sandbox.RootPath),
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: false));

        int shutdownCount = 0;
        viewModel.RequestShutdown += (_, _) => shutdownCount++;

        Assert.True(viewModel.ShowElevateButton);
        Assert.True(viewModel.ElevateCommand.CanExecute(null));

        viewModel.ElevateCommand.Execute(null);

        Assert.Equal(0, shutdownCount);
        Assert.True(viewModel.HasTransientNotice);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.ElevateCancelledStatus),
            viewModel.TransientNoticeText);

        viewModel.SetArabicCommand.Execute(null);

        Assert.True(viewModel.HasTransientNotice);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.ElevateCancelledStatus),
            viewModel.TransientNoticeText);
    }

    [Fact]
    public void MainViewModel_ElevationSucceeded_RaisesShutdownAndAdminModeHidesElevateButton()
    {
        using PortableTestSandbox sandbox = new();
        FakePortableCleanupEngine standardEngine = CreateStandardScanEngine(sandbox, isElevated: false);
        MainViewModel standardViewModel = new(
            standardEngine,
            new PortableStorageManager(sandbox.RootPath),
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: true));

        int shutdownCount = 0;
        standardViewModel.RequestShutdown += (_, _) => shutdownCount++;

        standardViewModel.ElevateCommand.Execute(null);

        Assert.Equal(1, shutdownCount);
        Assert.False(standardViewModel.HasTransientNotice);
        Assert.Equal(string.Empty, standardViewModel.TransientNoticeText);

        FakePortableCleanupEngine elevatedEngine = CreateStandardScanEngine(sandbox, isElevated: true);
        MainViewModel elevatedViewModel = new(
            elevatedEngine,
            new PortableStorageManager(sandbox.RootPath),
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: true));

        Assert.False(elevatedViewModel.ShowElevateButton);
        Assert.False(elevatedViewModel.ElevateCommand.CanExecute(null));
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.ModeAdminBadge),
            elevatedViewModel.ModeBadgeText);

        elevatedViewModel.SetArabicCommand.Execute(null);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.ModeAdminBadge),
            elevatedViewModel.ModeBadgeText);
    }

    [Fact]
    public void MainViewModel_ReadOnlyUsbStorage_SetsFallbackIndicatorAndUpdatesBadgeLiveWithoutThrowing()
    {
        using PortableTestSandbox sandbox = new();
        string blockedDataPath = Path.Combine(sandbox.RootPath, "C-Clean-Data");
        PortableTestSandbox.ThrowIfOnSystemDriveC(blockedDataPath);
        File.WriteAllText(blockedDataPath, "occupies-data-folder-path-to-force-io-failure");

        PortableStorageManager storageManager = new(sandbox.RootPath);
        MainViewModel viewModel = new(
            CreateStandardScanEngine(sandbox),
            storageManager,
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: false));

        Assert.False(viewModel.IsReadOnlyUsbFallback);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.UsbDataWritableBadge),
            viewModel.UsbStorageBadgeText);

        viewModel.ToggleLanguageCommand.Execute(null);

        Assert.Equal(PortableLanguage.Arabic, viewModel.Loc.CurrentLanguage);
        Assert.True(viewModel.IsReadOnlyUsbFallback);
        Assert.True(storageManager.IsReadOnlyFallback);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.UsbDataReadOnlyBadge),
            viewModel.UsbStorageBadgeText);

        viewModel.ToggleLanguageCommand.Execute(null);

        Assert.Equal(PortableLanguage.English, viewModel.Loc.CurrentLanguage);
        Assert.True(viewModel.IsReadOnlyUsbFallback);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.UsbDataReadOnlyBadge),
            viewModel.UsbStorageBadgeText);
    }

    [Fact]
    public void MainWindow_LiveLanguageSwitchOnStaThread_FlipsFlowDirectionAndPreservesLtrPinnedElements()
    {
        using PortableTestSandbox sandbox = new();

        RunOnStaThread(() =>
        {
            EnsureWpfThemeResourcesLoaded();

            FakePortableCleanupEngine engine = CreateStandardScanEngine(sandbox);
            MainViewModel viewModel = new(
                engine,
                new PortableStorageManager(sandbox.RootPath),
                new LocalizationService(PortableLanguage.English),
                new StubElevationLauncher(succeeds: false));

            MainWindow window = new(viewModel);
            try
            {
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.AppTitle),
                    window.Title);

                TextBlock heroTitleBlock = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[HeroSimpleTitle]");
                TextBlock safetyBannerBlock = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[SafetyBannerText]");
                Border languageSwitcherBorder = FindRequiredBoundElement<Border>(window, FrameworkElement.ToolTipProperty, "Loc[LanguageToggleTooltip]");
                TextBox auditPathBox = FindRequiredBoundElement<TextBox>(window, TextBox.TextProperty, nameof(MainViewModel.SummaryAuditPath));

                string[] ltrPinnedTextBlockPaths =
                [
                    "Loc[AppTitle]",
                    nameof(MainViewModel.DriveRoot),
                    nameof(MainViewModel.DriveUsedPercentText),
                    nameof(MainViewModel.DriveFreeText),
                    nameof(MainViewModel.DriveUsedText),
                    nameof(MainViewModel.DriveTotalText),
                    nameof(MainViewModel.ProgressPercentText),
                    nameof(MainViewModel.DiscoveredTotalText),
                    nameof(MainViewModel.CleaningFreedSoFarText),
                    nameof(MainViewModel.SelectedTotalText)
                ];

                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.HeroSimpleTitle),
                    heroTitleBlock.Text);

                viewModel.SetArabicCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, heroTitleBlock.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, safetyBannerBlock.FlowDirection);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.HeroSimpleTitle),
                    heroTitleBlock.Text);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.SafetyBannerText),
                    safetyBannerBlock.Text);

                Assert.Equal(FlowDirection.LeftToRight, languageSwitcherBorder.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, auditPathBox.FlowDirection);
                foreach (string bindingPath in ltrPinnedTextBlockPaths)
                {
                    IReadOnlyList<TextBlock> matchingBlocks = FindAllBoundElements<TextBlock>(window, TextBlock.TextProperty, bindingPath);
                    Assert.NotEmpty(matchingBlocks);
                    Assert.All(matchingBlocks, block => Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection));
                }

                viewModel.SetEnglishCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, heroTitleBlock.FlowDirection);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.HeroSimpleTitle),
                    heroTitleBlock.Text);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.SafetyBannerText),
                    safetyBannerBlock.Text);
            }
            finally
            {
                window.Close();
                window.DataContext = null;
            }
        });
    }

    private static FakePortableCleanupEngine CreateStandardScanEngine(
        PortableTestSandbox sandbox,
        bool isElevated = false)
    {
        DriveSpaceSnapshot initialSpace = new(@"C:\", TotalBytes: 500 * GiB, FreeBytes: 90 * GiB);
        PortableCategoryScanItem[] categories =
        [
            new()
            {
                Id = PortableCategoryIds.TempFiles,
                Kind = PortableCategoryKind.FileRules,
                TitleKey = PortableTextKeys.CatTempFilesTitle,
                DescriptionKey = PortableTextKeys.CatTempFilesDesc,
                CheckedByDefault = true,
                IsVisible = true,
                IsSelectable = true,
                BlockReason = PortableCategoryBlockReason.None,
                ActiveBlockingProcesses = [],
                RequiredClosedProcesses = [],
                ReclaimableBytes = 128 * MiB,
                ItemCount = 35,
                LockedSkippedDuringScan = 1
            },
            new()
            {
                Id = PortableCategoryIds.BrowserChrome,
                Kind = PortableCategoryKind.FileRules,
                TitleKey = PortableTextKeys.CatBrowserChromeTitle,
                DescriptionKey = PortableTextKeys.CatBrowserChromeDesc,
                CheckedByDefault = true,
                IsVisible = true,
                IsSelectable = false,
                BlockReason = PortableCategoryBlockReason.BrowserRunning,
                ActiveBlockingProcesses = ["chrome"],
                RequiredClosedProcesses = ["chrome"],
                ReclaimableBytes = 64 * MiB,
                ItemCount = 18,
                LockedSkippedDuringScan = 0
            },
            new()
            {
                Id = PortableCategoryIds.BrowserFirefox,
                Kind = PortableCategoryKind.FileRules,
                TitleKey = PortableTextKeys.CatBrowserFirefoxTitle,
                DescriptionKey = PortableTextKeys.CatBrowserFirefoxDesc,
                CheckedByDefault = true,
                IsVisible = false,
                IsSelectable = false,
                BlockReason = PortableCategoryBlockReason.None,
                ActiveBlockingProcesses = [],
                RequiredClosedProcesses = ["firefox"],
                ReclaimableBytes = 0,
                ItemCount = 0,
                LockedSkippedDuringScan = 0
            },
            new()
            {
                Id = PortableCategoryIds.WindowsUpdateCache,
                Kind = PortableCategoryKind.FileRules,
                TitleKey = PortableTextKeys.CatWindowsUpdateTitle,
                DescriptionKey = PortableTextKeys.CatWindowsUpdateDesc,
                CheckedByDefault = false,
                IsVisible = true,
                IsSelectable = false,
                BlockReason = PortableCategoryBlockReason.RequiresElevation,
                ActiveBlockingProcesses = [],
                RequiredClosedProcesses = [],
                ReclaimableBytes = 512 * MiB,
                ItemCount = 4,
                LockedSkippedDuringScan = 0
            },
            new()
            {
                Id = PortableCategoryIds.RecycleBin,
                Kind = PortableCategoryKind.RecycleBin,
                TitleKey = PortableTextKeys.CatRecycleBinTitle,
                DescriptionKey = PortableTextKeys.CatRecycleBinDesc,
                CheckedByDefault = false,
                IsVisible = true,
                IsSelectable = true,
                BlockReason = PortableCategoryBlockReason.None,
                ActiveBlockingProcesses = [],
                RequiredClosedProcesses = [],
                ReclaimableBytes = 32 * MiB,
                ItemCount = 7,
                LockedSkippedDuringScan = 0
            },
            new()
            {
                Id = PortableCategoryIds.DevCaches,
                Kind = PortableCategoryKind.FileRules,
                TitleKey = PortableTextKeys.CatDevCachesTitle,
                DescriptionKey = PortableTextKeys.CatDevCachesDesc,
                CheckedByDefault = false,
                IsVisible = true,
                IsSelectable = true,
                BlockReason = PortableCategoryBlockReason.None,
                ActiveBlockingProcesses = [],
                RequiredClosedProcesses = ["dotnet"],
                ReclaimableBytes = 256 * MiB,
                ItemCount = 120,
                LockedSkippedDuringScan = 0
            }
        ];

        string auditPath = Path.Combine(sandbox.RootPath, "C-Clean-Data", "logs", "audit-20261212-120000.json");
        PortableTestSandbox.ThrowIfOnSystemDriveC(auditPath);

        return new FakePortableCleanupEngine(
            initialSpace,
            categories,
            auditPath,
            isElevated);
    }

    private static CategoryCardViewModel FindCard(MainViewModel viewModel, string categoryId) =>
        Assert.Single(viewModel.Categories, card => string.Equals(card.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    private static void AssertCategoryCardLocalized(
        CategoryCardViewModel card,
        PortableLanguage language,
        string titleKey,
        string descriptionKey,
        string badgeKey)
    {
        Assert.Equal(LocalizationCatalog.Get(language, titleKey), card.Title);
        Assert.Equal(LocalizationCatalog.Get(language, descriptionKey), card.Description);
        Assert.Equal(LocalizationCatalog.Get(language, badgeKey), card.StatusBadgeText);
    }

    private static void AssertSummaryLocalized(
        MainViewModel viewModel,
        PortableLanguage language,
        long freedBytes,
        long updatedFreeBytes,
        int deletedCount,
        int lockedSkippedCount)
    {
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.SummaryFreedFormat, DriftAnalyzer.FormatBytes(freedBytes)),
            viewModel.SummaryFreedHeadline);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.SummaryFreeNowFormat, DriftAnalyzer.FormatBytes(updatedFreeBytes)),
            viewModel.SummaryFreeNowText);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.SummaryDetailsFormat, deletedCount, lockedSkippedCount),
            viewModel.SummaryDetailsText);
        Assert.Equal(
            LocalizationCatalog.Get(language, PortableTextKeys.SummaryAuditSavedLabel),
            viewModel.SummaryAuditStatusText);
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? capturedException = null;
        Thread staThread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                capturedException = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        capturedException?.Throw();
    }

    private static void FlushWpfDispatcher()
    {
        DispatcherFrame frame = new();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void EnsureWpfThemeResourcesLoaded()
    {
        // MainWindow.xaml resolves StaticResource brushes/styles inside InitializeComponent before callers can attach window-local resources.
        Application app = Application.Current ?? new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };

        Uri darkThemeUri = new("pack://application:,,,/C-Clean-Portable;component/Themes/DarkTheme.xaml", UriKind.Absolute);
        bool alreadyLoaded = app.Resources.MergedDictionaries.Any(dict => dict.Source == darkThemeUri);
        if (alreadyLoaded)
        {
            return;
        }

        ResourceDictionary darkTheme = new() { Source = darkThemeUri };
        foreach (DictionaryEntry entry in darkTheme)
        {
            if (entry.Value is Freezable freezable && freezable.CanFreeze)
            {
                freezable.Freeze();
            }
        }

        app.Resources.MergedDictionaries.Add(darkTheme);
    }

    private static TElement FindRequiredBoundElement<TElement>(
        DependencyObject root,
        DependencyProperty property,
        string bindingPath)
        where TElement : DependencyObject
    {
        IReadOnlyList<TElement> matches = FindAllBoundElements<TElement>(root, property, bindingPath);
        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                $"Could not find {typeof(TElement).Name} with binding path '{bindingPath}' on {property.Name}.");
        }

        return matches[0];
    }

    private static IReadOnlyList<TElement> FindAllBoundElements<TElement>(
        DependencyObject root,
        DependencyProperty property,
        string bindingPath)
        where TElement : DependencyObject
    {
        List<TElement> matches = [];
        foreach (DependencyObject node in EnumerateLogicalTree(root))
        {
            if (node is not TElement candidate)
            {
                continue;
            }

            BindingExpression? expression = BindingOperations.GetBindingExpression(candidate, property);
            if (string.Equals(expression?.ParentBinding.Path?.Path, bindingPath, StringComparison.Ordinal))
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    private static IEnumerable<DependencyObject> EnumerateLogicalTree(DependencyObject root)
    {
        Queue<DependencyObject> pending = new();
        pending.Enqueue(root);

        while (pending.Count > 0)
        {
            DependencyObject current = pending.Dequeue();
            yield return current;

            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyChild)
                {
                    pending.Enqueue(dependencyChild);
                }
            }
        }
    }

    private sealed class StubElevationLauncher(bool succeeds) : IElevationLauncher
    {
        public bool TryRestartElevated() => succeeds;
    }

    private sealed class FakePortableCleanupEngine(
        DriveSpaceSnapshot initialDriveSpace,
        IReadOnlyList<PortableCategoryScanItem> categories,
        string expectedAuditPath,
        bool isElevated) : IPortableCleanupEngine
    {
        private DriveSpaceSnapshot _currentDriveSpace = initialDriveSpace;

        public bool IsElevated => isElevated;

        public bool IsReadOnlyUsbFallback => false;

        public string TargetDrive => _currentDriveSpace.DriveRoot;

        public string MachineName => "PORTABLE-TEST-PC";

        public string ExpectedAuditPath => expectedAuditPath;

        public HashSet<string>? LastCleanedCategoryIds { get; private set; }

        public DriveSpaceSnapshot GetCurrentDriveSpace() => _currentDriveSpace;

        public Task<PortableScanResult> ScanAsync(
            IProgress<PortableScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long totalReclaimable = categories.Where(item => item.IsVisible).Sum(item => item.ReclaimableBytes);
            long safeDefaultReclaimable = categories
                .Where(item => item.IsVisible && item.IsSelectable && item.CheckedByDefault)
                .Sum(item => item.ReclaimableBytes);

            progress?.Report(new PortableScanProgress(
                CompletedCategories: categories.Count,
                TotalCategories: categories.Count,
                CurrentCategoryTitleKey: PortableTextKeys.CatTempFilesTitle,
                DiscoveredBytesSoFar: totalReclaimable));

            PortableScanResult result = new()
            {
                ScannedAtUtc = new DateTime(2026, 12, 12, 11, 30, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                IsElevated = IsElevated,
                IsWindowsUpdateActive = false,
                DriveSpace = _currentDriveSpace,
                Categories = categories,
                TotalReclaimableBytes = totalReclaimable,
                SafeDefaultReclaimableBytes = safeDefaultReclaimable
            };

            return Task.FromResult(result);
        }

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LastCleanedCategoryIds = selectedCategoryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<PortableCategoryAuditEntry> outcomes = [];
            long bytesFreed = 0;
            int totalDeleted = 0;

            foreach (PortableCategoryScanItem category in scanResult.Categories)
            {
                if (!LastCleanedCategoryIds.Contains(category.Id))
                {
                    outcomes.Add(new PortableCategoryAuditEntry
                    {
                        CategoryId = category.Id,
                        Status = PortableCategoryCleanStatus.SkippedUnselected,
                        BytesFreed = 0,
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
                CurrentCategoryTitleKey: PortableTextKeys.CatRecycleBinTitle,
                BytesFreedSoFar: bytesFreed));

            PortableCleanAuditReport auditReport = new()
            {
                SchemaVersion = 1,
                CleanedAtUtc = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                WasElevated = IsElevated,
                TotalBytesFreed = bytesFreed,
                FreeSpaceBeforeBytes = scanResult.DriveSpace.FreeBytes,
                FreeSpaceAfterBytes = updatedDriveSpace.FreeBytes,
                TotalDeletedCount = totalDeleted,
                TotalLockedSkippedCount = 3,
                TotalGuardrailRejectedCount = 0,
                CategoryOutcomes = outcomes
            };

            PortableCleanResult result = new()
            {
                AuditReport = auditReport,
                UpdatedDriveSpace = updatedDriveSpace,
                AuditLogPath = expectedAuditPath,
                SavedAuditToUsb = true,
                IsReadOnlyFallback = false
            };

            return Task.FromResult(result);
        }
    }

    private sealed class PortableTestSandbox : IDisposable
    {
        private static readonly string SandboxesRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, ".portable-ui-test-sandboxes"));

        private bool _disposed;

        public PortableTestSandbox()
        {
            RootPath = Path.GetFullPath(Path.Combine(SandboxesRoot, Guid.NewGuid().ToString("N")));
            ThrowIfOnSystemDriveC(RootPath);
            Directory.CreateDirectory(RootPath);
        }

        public string RootPath { get; }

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
