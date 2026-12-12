using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Xunit;

// WPF Application.Current and its merged ResourceDictionary are a process-wide singleton; concurrent STA test classes race inside ThemeManager.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Cclean.Portable.Tests;

public sealed class PortableV3UiTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    private static readonly string[] AllV3LocalizationKeys =
    [
        PortableTextKeys.CatTempClusterLeaksTitle,
        PortableTextKeys.CatTempClusterLeaksDesc,
        PortableTextKeys.CatSmartDiscoveredTitle,
        PortableTextKeys.CatSmartDiscoveredDesc,
        PortableTextKeys.CatGpuDriverCachesTitle,
        PortableTextKeys.CatGpuDriverCachesDesc,
        PortableTextKeys.CatCreatorWorkCachesTitle,
        PortableTextKeys.CatCreatorWorkCachesDesc,
        PortableTextKeys.CatWindowsOldTitle,
        PortableTextKeys.CatWindowsOldDesc,
        PortableTextKeys.CatWindowsOldWarning,
        PortableTextKeys.CatDismWinSxSTitle,
        PortableTextKeys.CatDismWinSxSDesc,
        PortableTextKeys.CatEmptyRootOrphansTitle,
        PortableTextKeys.CatEmptyRootOrphansDesc,
        PortableTextKeys.BadgeHighConfidence,
        PortableTextKeys.BadgeMediumConfidence,
        PortableTextKeys.BadgeReportOnly,
        PortableTextKeys.SubItemsExpandHint,
        PortableTextKeys.TabSafeCleanup,
        PortableTextKeys.TabSpaceInsights,
        PortableTextKeys.TabDevRelocator,
        PortableTextKeys.SpaceInsightsHeader,
        PortableTextKeys.SpaceInsightsSubtitle,
        PortableTextKeys.SpaceInsightsEmpty,
        PortableTextKeys.OpenFolderButton,
        PortableTextKeys.DisableHibernationButton,
        PortableTextKeys.DisableHibernationConfirm,
        PortableTextKeys.DisableHibernationSuccessFormat,
        PortableTextKeys.DisableHibernationFailed,
        PortableTextKeys.InsightTelegramTitle,
        PortableTextKeys.InsightTelegramDesc,
        PortableTextKeys.InsightWhatsAppTitle,
        PortableTextKeys.InsightWhatsAppDesc,
        PortableTextKeys.InsightDownloadsTitle,
        PortableTextKeys.InsightDownloadsDesc,
        PortableTextKeys.InsightDesktopTitle,
        PortableTextKeys.InsightDesktopDesc,
        PortableTextKeys.InsightAppleBackupTitle,
        PortableTextKeys.InsightAppleBackupDesc,
        PortableTextKeys.InsightHibernationTitle,
        PortableTextKeys.InsightHibernationDesc,
        PortableTextKeys.InsightDockerWslTitle,
        PortableTextKeys.InsightDockerWslDesc,
        PortableTextKeys.InsightAiWorkspaceTitle,
        PortableTextKeys.InsightAiWorkspaceDesc,
        PortableTextKeys.InsightLargeFolderTitle,
        PortableTextKeys.InsightLargeFolderDesc,
        PortableTextKeys.DoctorSectionTitle,
        PortableTextKeys.DoctorVsLeakTitle,
        PortableTextKeys.DoctorVsLeakSummaryFormat,
        PortableTextKeys.DoctorVsLeakRecommendation,
        PortableTextKeys.DoctorCrashLoopTitle,
        PortableTextKeys.DoctorCrashLoopSummaryFormat,
        PortableTextKeys.DoctorCrashLoopRecommendation,
        PortableTextKeys.DoctorDockerLoopTitle,
        PortableTextKeys.DoctorDockerLoopSummaryFormat,
        PortableTextKeys.DoctorDockerLoopRecommendation,
        PortableTextKeys.RelocatorTitle,
        PortableTextKeys.RelocatorSubtitle,
        PortableTextKeys.RelocatorCurrentSizeLabel,
        PortableTextKeys.RelocatorTargetDriveLabel,
        PortableTextKeys.RelocatorBlockedFormat,
        PortableTextKeys.RelocatorActionButton,
        PortableTextKeys.RelocatorBusyStatus,
        PortableTextKeys.RelocatorSuccessFormat,
        PortableTextKeys.RelocatorFailedFormat
    ];

    private static readonly (string Key, object[] Args)[] V3FormatCases =
    [
        (PortableTextKeys.DisableHibernationConfirm, ["6.40 GB"]),
        (PortableTextKeys.DisableHibernationSuccessFormat, ["6.40 GB"]),
        (PortableTextKeys.DoctorVsLeakSummaryFormat, ["14", "2.10 GB"]),
        (PortableTextKeys.DoctorCrashLoopSummaryFormat, ["CrashApp.exe", "12", "1.45 GB"]),
        (PortableTextKeys.DoctorDockerLoopSummaryFormat, ["api-worker", "38"]),
        (PortableTextKeys.DoctorDockerLoopRecommendation, ["api-worker"]),
        (PortableTextKeys.RelocatorBlockedFormat, ["dotnet, node"]),
        (PortableTextKeys.RelocatorSuccessFormat, [@"E:\DevCaches", "4.80 GB"]),
        (PortableTextKeys.RelocatorFailedFormat, ["Insufficient disk space"])
    ];

    [Fact]
    public void LocalizationCatalog_AllV3Keys_ExistNonEmptyAndFormatCleanlyInEnglishAndArabic()
    {
        string[] definedTextKeys = typeof(PortableTextKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(LocalizationCatalog.English.Count, LocalizationCatalog.Arabic.Count);
        Assert.Equal(definedTextKeys.Length, LocalizationCatalog.English.Count);
        Assert.All(definedTextKeys, key =>
        {
            Assert.True(LocalizationCatalog.English.ContainsKey(key), $"Missing English key: {key}");
            Assert.True(LocalizationCatalog.Arabic.ContainsKey(key), $"Missing Arabic key: {key}");
        });

        Assert.All(AllV3LocalizationKeys, key =>
        {
            Assert.True(LocalizationCatalog.English.TryGetValue(key, out string? englishText), $"Missing v3 English key: {key}");
            Assert.True(LocalizationCatalog.Arabic.TryGetValue(key, out string? arabicText), $"Missing v3 Arabic key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty v3 English value for key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(arabicText), $"Empty v3 Arabic value for key: {key}");
            Assert.Equal(englishText, LocalizationCatalog.Get(PortableLanguage.English, key));
            Assert.Equal(arabicText, LocalizationCatalog.Get(PortableLanguage.Arabic, key));
        });

        foreach ((string key, object[] args) in V3FormatCases)
        {
            foreach (PortableLanguage language in new[] { PortableLanguage.English, PortableLanguage.Arabic })
            {
                string formatted = LocalizationCatalog.Format(language, key, args);
                Assert.False(string.IsNullOrWhiteSpace(formatted));
                Assert.DoesNotContain("{0", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2", formatted, StringComparison.Ordinal);

                foreach (object arg in args)
                {
                    Assert.Contains(arg.ToString()!, formatted, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public async Task MainViewModel_ReviewTabNavigation_HidesUnavailableDevRelocatorAndResetsActiveTabOnRescan()
    {
        using PortableTestSandbox sandbox = new();
        FakeV3PortableCleanupEngine engine = new(
            CreateDefaultDriveSpace(),
            sandbox.CreateAuditLogPath(),
            isElevated: false)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories: [CreateWindowsOldCategory()],
                SpaceInsights: [CreateTelegramInsight(sandbox)],
                HealthDiagnostics: [],
                DevRelocation: null)
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new StubConfirmationPrompt(true));

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.True(viewModel.IsReview);
        Assert.Equal(PortableReviewTab.SafeCleanup, viewModel.ActiveReviewTab);
        Assert.True(viewModel.IsSafeCleanupTabActive);
        Assert.False(viewModel.IsSpaceInsightsTabActive);
        Assert.False(viewModel.IsDevRelocatorTabActive);
        Assert.False(viewModel.HasDevRelocationOpportunity);
        Assert.False(viewModel.SelectDevRelocatorTabCommand.CanExecute(null));
        Assert.Empty(viewModel.EligibleRelocationDrives);

        viewModel.SelectSpaceInsightsTabCommand.Execute(null);

        Assert.Equal(PortableReviewTab.SpaceInsights, viewModel.ActiveReviewTab);
        Assert.True(viewModel.IsSpaceInsightsTabActive);
        Assert.False(viewModel.IsSafeCleanupTabActive);
        Assert.False(viewModel.IsDevRelocatorTabActive);

        viewModel.SelectSafeCleanupTabCommand.Execute(null);

        Assert.Equal(PortableReviewTab.SafeCleanup, viewModel.ActiveReviewTab);
        Assert.True(viewModel.IsSafeCleanupTabActive);
        Assert.False(viewModel.IsSpaceInsightsTabActive);

        DevRelocationOpportunity availableOpportunity = CreateDevRelocationOpportunity(sandbox, blockingProcesses: []);
        Assert.True(availableOpportunity.IsAvailable);
        engine.ScanPayload = engine.ScanPayload with { DevRelocation = availableOpportunity };

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.True(viewModel.HasDevRelocationOpportunity);
        Assert.True(viewModel.SelectDevRelocatorTabCommand.CanExecute(null));

        viewModel.SelectDevRelocatorTabCommand.Execute(null);

        Assert.Equal(PortableReviewTab.DevRelocator, viewModel.ActiveReviewTab);
        Assert.True(viewModel.IsDevRelocatorTabActive);
        Assert.False(viewModel.IsSafeCleanupTabActive);
        Assert.False(viewModel.IsSpaceInsightsTabActive);

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.Equal(PortableReviewTab.SafeCleanup, viewModel.ActiveReviewTab);
        Assert.True(viewModel.IsSafeCleanupTabActive);
        Assert.False(viewModel.IsDevRelocatorTabActive);
    }

    [Fact]
    public async Task MainViewModel_HeuristicSubItemSelection_SyncsParentAndTotalsAndForwardsOnlySelectedSubItemIds()
    {
        using PortableTestSandbox sandbox = new();
        PortableCategoryScanItem heuristicCategory = CreateHeuristicCategoryWithThreeSubItems(sandbox);
        FakeV3PortableCleanupEngine engine = new(
            CreateDefaultDriveSpace(),
            sandbox.CreateAuditLogPath(),
            isElevated: false)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories: [heuristicCategory],
                SpaceInsights: [],
                HealthDiagnostics: [],
                DevRelocation: null)
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new StubConfirmationPrompt(true));

        await viewModel.ScanCommand.ExecuteAsync();

        CategoryCardViewModel card = Assert.Single(viewModel.Categories);
        Assert.Equal(PortableCategoryKind.HeuristicAppCaches, card.Kind);
        Assert.True(card.HasSubItems);
        Assert.Equal(3, card.SubItems.Count);

        DiscoveredSubItemViewModel highSub = FindSubItem(card, "sub-high-electron");
        DiscoveredSubItemViewModel mediumSub = FindSubItem(card, "sub-medium-design");
        DiscoveredSubItemViewModel blockedSub = FindSubItem(card, "sub-blocked-slack");

        Assert.True(card.IsSelected);
        Assert.True(highSub.IsSelected);
        Assert.False(mediumSub.IsSelected);
        Assert.False(blockedSub.IsSelected);
        Assert.True(blockedSub.HasBlockingProcesses);
        Assert.Equal("Slack", blockedSub.BlockingProcessesText);

        blockedSub.IsSelected = true;

        Assert.False(blockedSub.IsSelected);
        Assert.Equal(100 * MiB, card.SelectedReclaimableBytes);
        Assert.Equal(DriftAnalyzer.FormatBytes(100 * MiB), viewModel.SelectedTotalText);
        Assert.NotEqual(DriftAnalyzer.FormatBytes(240 * MiB), viewModel.SelectedTotalText);
        Assert.Equal(DriftAnalyzer.FormatBytes(100 * MiB), card.SizeText);

        mediumSub.IsSelected = true;

        Assert.True(card.IsSelected);
        Assert.Equal(180 * MiB, card.SelectedReclaimableBytes);
        Assert.Equal(DriftAnalyzer.FormatBytes(180 * MiB), viewModel.SelectedTotalText);

        highSub.IsSelected = false;

        Assert.True(card.IsSelected);
        Assert.Equal(80 * MiB, card.SelectedReclaimableBytes);
        Assert.Equal(DriftAnalyzer.FormatBytes(80 * MiB), viewModel.SelectedTotalText);

        mediumSub.IsSelected = false;

        Assert.False(card.IsSelected);
        Assert.Equal(0L, card.SelectedReclaimableBytes);
        Assert.Equal(DriftAnalyzer.FormatBytes(0L), viewModel.SelectedTotalText);
        Assert.False(viewModel.CanCleanNow);
        Assert.True(viewModel.ShowNothingSelectedHint);

        card.IsSelected = true;

        Assert.True(card.IsSelected);
        Assert.True(highSub.IsSelected);
        Assert.True(mediumSub.IsSelected);
        Assert.False(blockedSub.IsSelected);
        Assert.Equal(DriftAnalyzer.FormatBytes(180 * MiB), viewModel.SelectedTotalText);

        mediumSub.IsSelected = false;

        Assert.True(card.IsSelected);
        Assert.True(highSub.IsSelected);
        Assert.False(mediumSub.IsSelected);
        Assert.False(blockedSub.IsSelected);
        Assert.Equal(DriftAnalyzer.FormatBytes(100 * MiB), viewModel.SelectedTotalText);

        await viewModel.CleanCommand.ExecuteAsync();

        Assert.True(engine.UsedFiveArgCleanOverload);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(PortableCategoryIds.SmartDiscoveredAppCaches, Assert.Single(engine.LastCleanedCategoryIds));
        Assert.NotNull(engine.LastCleanedSubItemIds);
        Assert.Equal(highSub.Id, Assert.Single(engine.LastCleanedSubItemIds));
        Assert.DoesNotContain(mediumSub.Id, engine.LastCleanedSubItemIds);
        Assert.DoesNotContain(blockedSub.Id, engine.LastCleanedSubItemIds);
    }

    [Fact]
    public async Task MainViewModel_V3FullPayloadLiveLanguageToggle_RelocalizesWarningsSubItemsInsightsDoctorAndRelocator()
    {
        using PortableTestSandbox sandbox = new();
        string dockerAffectedPath = sandbox.CreateSubPath(@"docker\containers\api-worker");
        string crashAffectedPath = sandbox.CreateSubPath(@"crash-dumps\CrashApp");

        FakeV3PortableCleanupEngine engine = new(
            CreateDefaultDriveSpace(),
            sandbox.CreateAuditLogPath(),
            isElevated: false)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories:
                [
                    CreateWindowsOldCategory(),
                    CreateHeuristicCategoryWithThreeSubItems(sandbox)
                ],
                SpaceInsights:
                [
                    CreateTelegramInsight(sandbox),
                    CreateHibernationInsight()
                ],
                HealthDiagnostics:
                [
                    CreateVsLeakDiagnostic(),
                    CreateCrashLoopDiagnostic(crashAffectedPath),
                    CreateDockerLoopDiagnostic(dockerAffectedPath)
                ],
                DevRelocation: CreateDevRelocationOpportunity(sandbox, blockingProcesses: ["dotnet", "node"]))
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new StubConfirmationPrompt(true));

        await viewModel.ScanCommand.ExecuteAsync();

        CategoryCardViewModel windowsOldCard = FindCategory(viewModel, PortableCategoryIds.WindowsOld);
        CategoryCardViewModel heuristicCard = FindCategory(viewModel, PortableCategoryIds.SmartDiscoveredAppCaches);
        SpaceInsightViewModel telegramInsight = FindInsight(viewModel, SpaceInsightKind.TelegramMedia);
        SpaceInsightViewModel hibernationInsight = FindInsight(viewModel, SpaceInsightKind.HibernationFile);
        HealthDiagnosticViewModel vsLeakDiagnostic = FindDiagnostic(viewModel, "doctor-vs-leak");
        HealthDiagnosticViewModel crashLoopDiagnostic = FindDiagnostic(viewModel, "doctor-crash-loop");
        HealthDiagnosticViewModel dockerLoopDiagnostic = FindDiagnostic(viewModel, "doctor-docker-loop");

        Assert.True(windowsOldCard.HasWarningNote);
        Assert.True(dockerLoopDiagnostic.HasAffectedPath);
        Assert.True(dockerLoopDiagnostic.OpenFolderCommand.CanExecute(null));
        Assert.False(vsLeakDiagnostic.HasAffectedPath);
        Assert.False(vsLeakDiagnostic.OpenFolderCommand.CanExecute(null));

        dockerLoopDiagnostic.OpenFolderCommand.Execute(null);
        Assert.Equal(dockerAffectedPath, Assert.Single(engine.OpenedFolders));

        AssertV3ReviewLocalized(
            viewModel,
            windowsOldCard,
            heuristicCard,
            telegramInsight,
            hibernationInsight,
            vsLeakDiagnostic,
            crashLoopDiagnostic,
            dockerLoopDiagnostic,
            PortableLanguage.English);

        List<string?> windowsOldChanged = [];
        List<string?> subItemChanged = [];
        List<string?> insightChanged = [];
        List<string?> diagnosticChanged = [];
        List<string?> viewModelChanged = [];

        windowsOldCard.PropertyChanged += (_, args) => windowsOldChanged.Add(args.PropertyName);
        FindSubItem(heuristicCard, "sub-high-electron").PropertyChanged += (_, args) => subItemChanged.Add(args.PropertyName);
        telegramInsight.PropertyChanged += (_, args) => insightChanged.Add(args.PropertyName);
        dockerLoopDiagnostic.PropertyChanged += (_, args) => diagnosticChanged.Add(args.PropertyName);
        viewModel.PropertyChanged += (_, args) => viewModelChanged.Add(args.PropertyName);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(FlowDirection.RightToLeft, viewModel.Loc.RootFlowDirection);
        Assert.Contains(nameof(CategoryCardViewModel.WarningNoteText), windowsOldChanged);
        Assert.Contains(nameof(DiscoveredSubItemViewModel.ConfidenceBadgeText), subItemChanged);
        Assert.Contains(nameof(SpaceInsightViewModel.Title), insightChanged);
        Assert.Contains(nameof(SpaceInsightViewModel.ReportOnlyBadgeText), insightChanged);
        Assert.Contains(nameof(HealthDiagnosticViewModel.Title), diagnosticChanged);
        Assert.Contains(nameof(HealthDiagnosticViewModel.Summary), diagnosticChanged);
        Assert.Contains(nameof(HealthDiagnosticViewModel.Recommendation), diagnosticChanged);
        Assert.Contains(nameof(MainViewModel.DevRelocationBlockedText), viewModelChanged);
        AssertV3ReviewLocalized(
            viewModel,
            windowsOldCard,
            heuristicCard,
            telegramInsight,
            hibernationInsight,
            vsLeakDiagnostic,
            crashLoopDiagnostic,
            dockerLoopDiagnostic,
            PortableLanguage.Arabic);

        viewModel.SetEnglishCommand.Execute(null);

        Assert.Equal(FlowDirection.LeftToRight, viewModel.Loc.RootFlowDirection);
        AssertV3ReviewLocalized(
            viewModel,
            windowsOldCard,
            heuristicCard,
            telegramInsight,
            hibernationInsight,
            vsLeakDiagnostic,
            crashLoopDiagnostic,
            dockerLoopDiagnostic,
            PortableLanguage.English);

        string targetDevCacheRoot = sandbox.CreateSubPath("DevCaches");
        long clearedBytes = 4 * GiB;
        engine.ScanPayload = engine.ScanPayload with
        {
            DevRelocation = CreateDevRelocationOpportunity(sandbox, blockingProcesses: [])
        };
        engine.NextRelocationResult = new DevRelocationResult
        {
            Succeeded = true,
            TargetDevCacheRoot = targetDevCacheRoot,
            BytesClearedFromSystemDrive = clearedBytes,
            AppliedEnvironmentVariables = new Dictionary<string, string> { ["NUGET_PACKAGES"] = targetDevCacheRoot },
            BlockingProcesses = [],
            Details = "Relocated"
        };

        await viewModel.ScanCommand.ExecuteAsync();
        await viewModel.RelocateDevCachesCommand.ExecuteAsync();

        Assert.True(viewModel.HasRelocationStatus);
        Assert.True(viewModel.IsRelocationStatusSuccess);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.RelocatorSuccessFormat,
                targetDevCacheRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);

        viewModelChanged.Clear();
        viewModel.SetArabicCommand.Execute(null);

        Assert.Contains(nameof(MainViewModel.RelocationStatusMessage), viewModelChanged);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.RelocatorSuccessFormat,
                targetDevCacheRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);

        viewModel.SetEnglishCommand.Execute(null);

        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.RelocatorSuccessFormat,
                targetDevCacheRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);
    }

    [Fact]
    public async Task MainViewModel_SpaceInsights_OpensExactFolderGatesAdminAndHandlesHibernationConfirmation()
    {
        using PortableTestSandbox sandbox = new();
        SpaceInsightItem telegramItem = CreateTelegramInsight(sandbox);
        SpaceInsightItem hibernationItem = CreateHibernationInsight();

        FakeV3PortableCleanupEngine unelevatedEngine = new(
            CreateDefaultDriveSpace(),
            sandbox.CreateAuditLogPath(),
            isElevated: false)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories: [CreateWindowsOldCategory()],
                SpaceInsights: [telegramItem, hibernationItem],
                HealthDiagnostics: [],
                DevRelocation: null)
        };

        MainViewModel unelevatedVm = CreateViewModel(unelevatedEngine, sandbox, new StubConfirmationPrompt(true));
        await unelevatedVm.ScanCommand.ExecuteAsync();

        SpaceInsightViewModel telegramVm = FindInsight(unelevatedVm, SpaceInsightKind.TelegramMedia);
        SpaceInsightViewModel unelevatedHibernationVm = FindInsight(unelevatedVm, SpaceInsightKind.HibernationFile);

        Assert.True(telegramVm.OpenFolderCommand.CanExecute(null));
        telegramVm.OpenFolderCommand.Execute(null);
        Assert.Equal(telegramItem.FolderPath, Assert.Single(unelevatedEngine.OpenedFolders));

        Assert.False(unelevatedHibernationVm.OpenFolderCommand.CanExecute(null));
        Assert.False(unelevatedHibernationVm.CanDisableHibernation);
        Assert.True(unelevatedHibernationVm.ShowDisableHibernationRequiresAdmin);
        Assert.False(unelevatedHibernationVm.DisableHibernationCommand.CanExecute(null));

        FakeV3PortableCleanupEngine elevatedEngine = new(
            CreateDefaultDriveSpace(),
            sandbox.CreateAuditLogPath(),
            isElevated: true)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories: [CreateWindowsOldCategory()],
                SpaceInsights: [telegramItem, hibernationItem],
                HealthDiagnostics: [],
                DevRelocation: null)
        };

        StubConfirmationPrompt decliningPrompt = new(result: false);
        MainViewModel cancelledVm = CreateViewModel(elevatedEngine, sandbox, decliningPrompt);
        await cancelledVm.ScanCommand.ExecuteAsync();

        SpaceInsightViewModel cancelledHibernationVm = FindInsight(cancelledVm, SpaceInsightKind.HibernationFile);
        Assert.True(cancelledHibernationVm.CanDisableHibernation);
        Assert.False(cancelledHibernationVm.ShowDisableHibernationRequiresAdmin);
        Assert.True(cancelledHibernationVm.DisableHibernationCommand.CanExecute(null));

        await cancelledHibernationVm.DisableHibernationCommand.ExecuteAsync();

        Assert.Equal(1, decliningPrompt.InvocationCount);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.DisableHibernationButton),
            decliningPrompt.LastTitle);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.DisableHibernationConfirm,
                cancelledHibernationVm.SizeText),
            decliningPrompt.LastMessage);
        Assert.Equal(0, elevatedEngine.DisableHibernationCallCount);
        Assert.Equal(2, cancelledVm.SpaceInsightsCount);
        Assert.Contains(cancelledVm.SpaceInsights, item => item.Kind == SpaceInsightKind.HibernationFile);
        Assert.False(cancelledVm.HasTransientNotice);

        long freedBytes = 6 * GiB;
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        DriveSpaceSnapshot updatedSpace = initialSpace with { FreeBytes = initialSpace.FreeBytes + freedBytes };
        elevatedEngine.NextHibernationResult = new HibernationDisableResult
        {
            Succeeded = true,
            EstimatedBytesFreed = freedBytes,
            UpdatedDriveSpace = updatedSpace,
            Details = "Disabled"
        };

        StubConfirmationPrompt confirmingPrompt = new(result: true);
        MainViewModel confirmedVm = CreateViewModel(elevatedEngine, sandbox, confirmingPrompt);
        await confirmedVm.ScanCommand.ExecuteAsync();

        SpaceInsightViewModel confirmedHibernationVm = FindInsight(confirmedVm, SpaceInsightKind.HibernationFile);
        await confirmedHibernationVm.DisableHibernationCommand.ExecuteAsync();

        Assert.Equal(1, confirmingPrompt.InvocationCount);
        Assert.Equal(1, elevatedEngine.DisableHibernationCallCount);
        Assert.Equal(DriftAnalyzer.FormatBytes(updatedSpace.FreeBytes), confirmedVm.DriveFreeText);
        Assert.Single(confirmedVm.SpaceInsights);
        Assert.Equal(1, confirmedVm.SpaceInsightsCount);
        Assert.DoesNotContain(confirmedVm.SpaceInsights, item => item.Kind == SpaceInsightKind.HibernationFile);
        Assert.True(confirmedVm.HasTransientNotice);
        Assert.True(confirmedVm.IsTransientNoticeSuccess);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.DisableHibernationSuccessFormat,
                DriftAnalyzer.FormatBytes(freedBytes)),
            confirmedVm.TransientNoticeText);

        confirmedVm.SetArabicCommand.Execute(null);

        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.DisableHibernationSuccessFormat,
                DriftAnalyzer.FormatBytes(freedBytes)),
            confirmedVm.TransientNoticeText);
    }

    [Fact]
    public async Task MainViewModel_DevCacheRelocator_EnforcesBlockerGateAndRelocatesWithLiveLocalizedStatus()
    {
        using PortableTestSandbox sandbox = new();
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        long clearedBytes = 5 * GiB;
        string targetRoot = sandbox.CreateSubPath("DevCaches");

        FakeV3PortableCleanupEngine engine = new(
            initialSpace,
            sandbox.CreateAuditLogPath(),
            isElevated: false)
        {
            ScanPayload = new FakeV3ScanPayload(
                Categories: [CreateWindowsOldCategory()],
                SpaceInsights: [],
                HealthDiagnostics: [],
                DevRelocation: CreateDevRelocationOpportunity(sandbox, blockingProcesses: ["dotnet", "node"]))
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new StubConfirmationPrompt(true));
        await viewModel.ScanCommand.ExecuteAsync();

        Assert.True(viewModel.HasDevRelocationOpportunity);
        Assert.True(viewModel.HasDevRelocationBlockers);
        Assert.False(viewModel.CanRelocateDevCaches);
        Assert.False(viewModel.RelocateDevCachesCommand.CanExecute(null));
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.RelocatorBlockedFormat, "dotnet, node"),
            viewModel.DevRelocationBlockedText);

        await viewModel.RelocateDevCachesCommand.ExecuteAsync();
        Assert.Equal(0, engine.RelocateCallCount);

        DevRelocationOpportunity unblockedOpportunity = CreateDevRelocationOpportunity(sandbox, blockingProcesses: []);
        engine.ScanPayload = engine.ScanPayload with { DevRelocation = unblockedOpportunity };
        engine.NextRelocationResult = new DevRelocationResult
        {
            Succeeded = true,
            TargetDevCacheRoot = targetRoot,
            BytesClearedFromSystemDrive = clearedBytes,
            AppliedEnvironmentVariables = new Dictionary<string, string>
            {
                ["NUGET_PACKAGES"] = Path.Combine(targetRoot, "nuget"),
                ["npm_config_cache"] = Path.Combine(targetRoot, "npm")
            },
            BlockingProcesses = [],
            Details = "Relocated"
        };

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.False(viewModel.HasDevRelocationBlockers);
        Assert.Equal(string.Empty, viewModel.DevRelocationBlockedText);
        Assert.NotNull(viewModel.SelectedRelocationDrive);
        Assert.Equal(unblockedOpportunity.EligibleInternalDrives[0].DriveRoot, viewModel.SelectedRelocationDrive.DriveRoot);
        Assert.True(viewModel.CanRelocateDevCaches);
        Assert.True(viewModel.RelocateDevCachesCommand.CanExecute(null));

        await viewModel.RelocateDevCachesCommand.ExecuteAsync();

        Assert.Equal(1, engine.RelocateCallCount);
        Assert.Equal(unblockedOpportunity.EligibleInternalDrives[0].DriveRoot, engine.LastRelocationDestinationDrive);
        Assert.Equal(DriftAnalyzer.FormatBytes(initialSpace.FreeBytes + clearedBytes), viewModel.DriveFreeText);
        Assert.True(viewModel.HasRelocationStatus);
        Assert.True(viewModel.IsRelocationStatusSuccess);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.RelocatorSuccessFormat,
                targetRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.RelocatorSuccessFormat,
                targetRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);

        viewModel.SetEnglishCommand.Execute(null);

        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.RelocatorSuccessFormat,
                targetRoot,
                DriftAnalyzer.FormatBytes(clearedBytes)),
            viewModel.RelocationStatusMessage);
    }

    [Fact]
    public void MainWindow_V3PayloadLiveRtlSwitchOnStaThread_FlipsFlowDirectionAndPinsV3LtrControls()
    {
        using PortableTestSandbox sandbox = new();

        RunOnStaThread(() =>
        {
            EnsureWpfThemeResourcesLoaded();

            string dockerAffectedPath = sandbox.CreateSubPath(@"docker\containers\api-worker");
            FakeV3PortableCleanupEngine engine = new(
                CreateDefaultDriveSpace(),
                sandbox.CreateAuditLogPath(),
                isElevated: true)
            {
                ScanPayload = new FakeV3ScanPayload(
                    Categories:
                    [
                        CreateWindowsOldCategory(),
                        CreateHeuristicCategoryWithThreeSubItems(sandbox)
                    ],
                    SpaceInsights:
                    [
                        CreateTelegramInsight(sandbox),
                        CreateHibernationInsight()
                    ],
                    HealthDiagnostics:
                    [
                        CreateVsLeakDiagnostic(),
                        CreateDockerLoopDiagnostic(dockerAffectedPath)
                    ],
                    DevRelocation: CreateDevRelocationOpportunity(sandbox, blockingProcesses: []))
            };

            MainViewModel viewModel = CreateViewModel(engine, sandbox, new StubConfirmationPrompt(true));
            MainWindow window = new(viewModel);

            try
            {
                viewModel.ScanCommand.ExecuteAsync().GetAwaiter().GetResult();
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);

                TextBlock doctorTitle = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[DoctorSectionTitle]");
                TextBlock tabSafeCleanup = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[TabSafeCleanup]");
                TextBlock tabSpaceInsights = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[TabSpaceInsights]");
                TextBlock tabDevRelocator = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[TabDevRelocator]");
                TextBlock spaceInsightsHeader = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[SpaceInsightsHeader]");
                TextBlock relocatorTitle = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, "Loc[RelocatorTitle]");
                TextBlock spaceInsightsCount = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, nameof(MainViewModel.SpaceInsightsCount));
                TextBlock devRelocationSize = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, nameof(MainViewModel.DevRelocationCurrentSizeText));
                ComboBox driveSelector = FindRequiredBoundElement<ComboBox>(window, ItemsControl.ItemsSourceProperty, nameof(MainViewModel.EligibleRelocationDrives));
                ItemsControl diagnosticsControl = FindRequiredBoundElement<ItemsControl>(window, ItemsControl.ItemsSourceProperty, nameof(MainViewModel.HealthDiagnostics));
                ItemsControl insightsControl = FindRequiredBoundElement<ItemsControl>(window, ItemsControl.ItemsSourceProperty, nameof(MainViewModel.SpaceInsights));
                ItemsControl categoriesControl = FindRequiredBoundElement<ItemsControl>(window, ItemsControl.ItemsSourceProperty, nameof(MainViewModel.Categories));

                viewModel.SetArabicCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, doctorTitle.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, tabSafeCleanup.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, tabSpaceInsights.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, tabDevRelocator.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, spaceInsightsHeader.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, relocatorTitle.FlowDirection);

                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.DoctorSectionTitle), doctorTitle.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.TabSafeCleanup), tabSafeCleanup.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.TabSpaceInsights), tabSpaceInsights.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.TabDevRelocator), tabDevRelocator.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.SpaceInsightsHeader), spaceInsightsHeader.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.RelocatorTitle), relocatorTitle.Text);

                Assert.Equal(FlowDirection.LeftToRight, spaceInsightsCount.FlowDirection);
                Assert.Equal("2", spaceInsightsCount.Text);
                Assert.Equal(FlowDirection.LeftToRight, devRelocationSize.FlowDirection);
                Assert.Equal(viewModel.DevRelocationCurrentSizeText, devRelocationSize.Text);
                Assert.Equal(FlowDirection.LeftToRight, driveSelector.FlowDirection);

                IReadOnlyList<TextBlock> discoveredTotalBlocks = FindAllBoundElements<TextBlock>(
                    window,
                    TextBlock.TextProperty,
                    nameof(MainViewModel.DiscoveredTotalText));
                Assert.NotEmpty(discoveredTotalBlocks);
                Assert.All(discoveredTotalBlocks, block => Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection));

                AssertTemplateRtlAndLtrPinning(
                    diagnosticsControl.ItemTemplate,
                    FindDiagnostic(viewModel, "doctor-docker-loop"),
                    rtlBindingPaths: [nameof(HealthDiagnosticViewModel.Title), nameof(HealthDiagnosticViewModel.Recommendation)],
                    ltrBindingPaths: [nameof(HealthDiagnosticViewModel.AffectedPath)]);

                AssertTemplateRtlAndLtrPinning(
                    insightsControl.ItemTemplate,
                    FindInsight(viewModel, SpaceInsightKind.TelegramMedia),
                    rtlBindingPaths: [nameof(SpaceInsightViewModel.Title), nameof(SpaceInsightViewModel.Description)],
                    ltrBindingPaths: [nameof(SpaceInsightViewModel.DisplayName), nameof(SpaceInsightViewModel.SizeText), nameof(SpaceInsightViewModel.FolderPath)]);

                AssertTemplateRtlAndLtrPinning(
                    categoriesControl.ItemTemplate,
                    FindCategory(viewModel, PortableCategoryIds.WindowsOld),
                    rtlBindingPaths: [nameof(CategoryCardViewModel.Title), nameof(CategoryCardViewModel.WarningNoteText)],
                    ltrBindingPaths: [nameof(CategoryCardViewModel.SizeText)]);

                Border driveTemplateHost = AssertTemplateRtlAndLtrPinning(
                    driveSelector.ItemTemplate,
                    viewModel.EligibleRelocationDrives[0],
                    rtlBindingPaths: [],
                    ltrBindingPaths:
                    [
                        nameof(InternalDriveCandidate.DriveRoot),
                        nameof(InternalDriveCandidate.BusKind),
                        nameof(InternalDriveCandidate.FreeBytes),
                        nameof(InternalDriveCandidate.SuggestedDevCacheRoot)
                    ]);
                TextBlock driveFreeBlock = FindRequiredBoundElement<TextBlock>(
                    driveTemplateHost,
                    TextBlock.TextProperty,
                    nameof(InternalDriveCandidate.FreeBytes));
                Assert.Equal(
                    DriftAnalyzer.FormatBytes(viewModel.EligibleRelocationDrives[0].FreeBytes),
                    driveFreeBlock.Text);

                Border heuristicTemplateHost = AssertTemplateRtlAndLtrPinning(
                    categoriesControl.ItemTemplate,
                    FindCategory(viewModel, PortableCategoryIds.SmartDiscoveredAppCaches),
                    rtlBindingPaths: [nameof(CategoryCardViewModel.Title), nameof(CategoryCardViewModel.SubItemsExpandHintText)],
                    ltrBindingPaths: [nameof(CategoryCardViewModel.SizeText)]);
                ItemsControl subItemsControl = FindRequiredBoundElement<ItemsControl>(
                    heuristicTemplateHost,
                    ItemsControl.ItemsSourceProperty,
                    nameof(CategoryCardViewModel.SubItems));
                AssertTemplateRtlAndLtrPinning(
                    subItemsControl.ItemTemplate,
                    FindSubItem(FindCategory(viewModel, PortableCategoryIds.SmartDiscoveredAppCaches), "sub-blocked-slack"),
                    rtlBindingPaths: [nameof(DiscoveredSubItemViewModel.AppName), nameof(DiscoveredSubItemViewModel.ConfidenceBadgeText)],
                    ltrBindingPaths:
                    [
                        nameof(DiscoveredSubItemViewModel.BlockingProcessesText),
                        nameof(DiscoveredSubItemViewModel.RelativeLeafLabel),
                        nameof(DiscoveredSubItemViewModel.SizeText)
                    ]);

                viewModel.SetEnglishCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, doctorTitle.FlowDirection);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.DoctorSectionTitle), doctorTitle.Text);
                Assert.Equal(LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.RelocatorTitle), relocatorTitle.Text);
            }
            finally
            {
                window.Close();
                window.DataContext = null;
            }
        });
    }

    [Theory]
    [InlineData(0L, " B")]
    [InlineData(512L, " B")]
    [InlineData(1536L, " KB")]
    [InlineData(100L * MiB, " MB")]
    [InlineData(250L * GiB, " GB")]
    public void ByteSizeConverter_LongBytes_FormatsUsingDriftAnalyzerByteUnits(long byteCount, string expectedUnitSuffix)
    {
        ByteSizeConverter converter = new();

        object converted = converter.Convert(byteCount, typeof(string), parameter: null!, CultureInfo.InvariantCulture);

        string formatted = Assert.IsType<string>(converted);
        Assert.Equal(DriftAnalyzer.FormatBytes(byteCount), formatted);
        Assert.EndsWith(expectedUnitSuffix, formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void ByteSizeConverter_NonLongAndConvertBack_ReturnsEmptyStringAndDoNothing()
    {
        ByteSizeConverter converter = new();

        Assert.Equal(string.Empty, converter.Convert(null!, typeof(string), parameter: null!, CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, converter.Convert("1024", typeof(string), parameter: null!, CultureInfo.InvariantCulture));
        Assert.Equal(string.Empty, converter.Convert(1024, typeof(string), parameter: null!, CultureInfo.InvariantCulture));
        Assert.Same(Binding.DoNothing, converter.ConvertBack("100.00 MB", typeof(long), parameter: null!, CultureInfo.InvariantCulture));
    }

    private static void AssertV3ReviewLocalized(
        MainViewModel viewModel,
        CategoryCardViewModel windowsOldCard,
        CategoryCardViewModel heuristicCard,
        SpaceInsightViewModel telegramInsight,
        SpaceInsightViewModel hibernationInsight,
        HealthDiagnosticViewModel vsLeakDiagnostic,
        HealthDiagnosticViewModel crashLoopDiagnostic,
        HealthDiagnosticViewModel dockerLoopDiagnostic,
        PortableLanguage language)
    {
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.CatWindowsOldWarning), windowsOldCard.WarningNoteText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.SubItemsExpandHint), heuristicCard.SubItemsExpandHintText);

        Assert.Equal(
            LocalizationCatalog.Get(language, PortableTextKeys.BadgeHighConfidence),
            FindSubItem(heuristicCard, "sub-high-electron").ConfidenceBadgeText);
        Assert.Equal(
            LocalizationCatalog.Get(language, PortableTextKeys.BadgeMediumConfidence),
            FindSubItem(heuristicCard, "sub-medium-design").ConfidenceBadgeText);
        Assert.Equal(
            LocalizationCatalog.Get(language, PortableTextKeys.BadgeCloseBrowser),
            FindSubItem(heuristicCard, "sub-blocked-slack").ConfidenceBadgeText);

        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.InsightTelegramTitle), telegramInsight.Title);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.InsightTelegramDesc), telegramInsight.Description);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.BadgeReportOnly), telegramInsight.ReportOnlyBadgeText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.OpenFolderButton), telegramInsight.OpenFolderButtonText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DisableHibernationButton), telegramInsight.DisableHibernationButtonText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.BadgeRequiresAdmin), telegramInsight.RequiresAdminBadgeText);

        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.InsightHibernationTitle), hibernationInsight.Title);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.InsightHibernationDesc), hibernationInsight.Description);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.BadgeReportOnly), hibernationInsight.ReportOnlyBadgeText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DisableHibernationButton), hibernationInsight.DisableHibernationButtonText);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.BadgeRequiresAdmin), hibernationInsight.RequiresAdminBadgeText);

        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DoctorVsLeakTitle), vsLeakDiagnostic.Title);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.DoctorVsLeakSummaryFormat, "14", "2.10 GB"),
            vsLeakDiagnostic.Summary);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DoctorVsLeakRecommendation), vsLeakDiagnostic.Recommendation);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.OpenFolderButton), vsLeakDiagnostic.OpenFolderButtonText);

        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DoctorCrashLoopTitle), crashLoopDiagnostic.Title);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.DoctorCrashLoopSummaryFormat, "CrashApp.exe", "12", "1.45 GB"),
            crashLoopDiagnostic.Summary);
        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DoctorCrashLoopRecommendation), crashLoopDiagnostic.Recommendation);

        Assert.Equal(LocalizationCatalog.Get(language, PortableTextKeys.DoctorDockerLoopTitle), dockerLoopDiagnostic.Title);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.DoctorDockerLoopSummaryFormat, "api-worker", "38"),
            dockerLoopDiagnostic.Summary);
        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.DoctorDockerLoopRecommendation, "api-worker"),
            dockerLoopDiagnostic.Recommendation);
        Assert.Contains("api-worker", dockerLoopDiagnostic.Recommendation, StringComparison.Ordinal);

        Assert.Equal(
            LocalizationCatalog.Format(language, PortableTextKeys.RelocatorBlockedFormat, "dotnet, node"),
            viewModel.DevRelocationBlockedText);
    }

    private static Border AssertTemplateRtlAndLtrPinning(
        DataTemplate? template,
        object dataContext,
        IReadOnlyList<string> rtlBindingPaths,
        IReadOnlyList<string> ltrBindingPaths)
    {
        Assert.NotNull(template);

        Border host = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            DataContext = dataContext
        };
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(template.LoadContent());
        host.Child = content;
        FlushWpfDispatcher();

        foreach (string rtlPath in rtlBindingPaths)
        {
            TextBlock block = FindRequiredBoundElement<TextBlock>(host, TextBlock.TextProperty, rtlPath);
            Assert.Equal(FlowDirection.RightToLeft, block.FlowDirection);
        }

        foreach (string ltrPath in ltrBindingPaths)
        {
            TextBlock block = FindRequiredBoundElement<TextBlock>(host, TextBlock.TextProperty, ltrPath);
            Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection);
        }

        return host;
    }

    private static MainViewModel CreateViewModel(
        FakeV3PortableCleanupEngine engine,
        PortableTestSandbox sandbox,
        IUserConfirmationPrompt confirmationPrompt) =>
        new(
            engine,
            new PortableStorageManager(sandbox.RootPath),
            new LocalizationService(PortableLanguage.English),
            new StubElevationLauncher(succeeds: false),
            confirmationPrompt);

    private static DriveSpaceSnapshot CreateDefaultDriveSpace() =>
        new(@"C:\", TotalBytes: 500 * GiB, FreeBytes: 80 * GiB);

    private static PortableCategoryScanItem CreateWindowsOldCategory() =>
        new()
        {
            Id = PortableCategoryIds.WindowsOld,
            Kind = PortableCategoryKind.WindowsOldCleanup,
            TitleKey = PortableTextKeys.CatWindowsOldTitle,
            DescriptionKey = PortableTextKeys.CatWindowsOldDesc,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = 18 * GiB,
            ItemCount = 4200,
            LockedSkippedDuringScan = 0,
            WarningNoteKey = PortableTextKeys.CatWindowsOldWarning
        };

    private static PortableCategoryScanItem CreateHeuristicCategoryWithThreeSubItems(PortableTestSandbox sandbox) =>
        new()
        {
            Id = PortableCategoryIds.SmartDiscoveredAppCaches,
            Kind = PortableCategoryKind.HeuristicAppCaches,
            TitleKey = PortableTextKeys.CatSmartDiscoveredTitle,
            DescriptionKey = PortableTextKeys.CatSmartDiscoveredDesc,
            CheckedByDefault = true,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = 240 * MiB,
            ItemCount = 310,
            LockedSkippedDuringScan = 0,
            SubItems =
            [
                new PortableDiscoveredSubItem
                {
                    Id = "sub-high-electron",
                    AppName = "ContosoStudio",
                    RelativeLeafLabel = @"ContosoStudio\Cache\Cache_Data",
                    FullPath = sandbox.CreateSubPath(@"apps\ContosoStudio\Cache\Cache_Data"),
                    ReclaimableBytes = 100 * MiB,
                    ItemCount = 120,
                    Confidence = HeuristicConfidence.High,
                    IsSelectable = true,
                    CheckedByDefault = true,
                    BlockingProcesses = [],
                    RequiredClosedProcesses = ["contosostudio"]
                },
                new PortableDiscoveredSubItem
                {
                    Id = "sub-medium-design",
                    AppName = "PixelLab",
                    RelativeLeafLabel = @"PixelLab\tmp-previews",
                    FullPath = sandbox.CreateSubPath(@"apps\PixelLab\tmp-previews"),
                    ReclaimableBytes = 80 * MiB,
                    ItemCount = 110,
                    Confidence = HeuristicConfidence.Medium,
                    IsSelectable = true,
                    CheckedByDefault = false,
                    BlockingProcesses = [],
                    RequiredClosedProcesses = ["pixellab"]
                },
                new PortableDiscoveredSubItem
                {
                    Id = "sub-blocked-slack",
                    AppName = "Slack",
                    RelativeLeafLabel = @"Slack\Cache\Cache_Data",
                    FullPath = sandbox.CreateSubPath(@"apps\Slack\Cache\Cache_Data"),
                    ReclaimableBytes = 60 * MiB,
                    ItemCount = 80,
                    Confidence = HeuristicConfidence.High,
                    IsSelectable = false,
                    CheckedByDefault = true,
                    BlockingProcesses = ["Slack"],
                    RequiredClosedProcesses = ["slack"]
                }
            ]
        };

    private static SpaceInsightItem CreateTelegramInsight(PortableTestSandbox sandbox) =>
        new()
        {
            Id = "insight-telegram",
            Kind = SpaceInsightKind.TelegramMedia,
            TitleKey = PortableTextKeys.InsightTelegramTitle,
            DescriptionKey = PortableTextKeys.InsightTelegramDesc,
            DisplayName = "Telegram Desktop",
            FolderPath = sandbox.CreateSubPath(@"insights\Telegram Desktop\tdata"),
            SizeBytes = 4 * GiB,
            CanOpenFolder = true,
            CanDisableHibernation = false,
            TopSubItems = ["user_data (3.10 GB)", "emoji (900.00 MB)"]
        };

    private static SpaceInsightItem CreateHibernationInsight() =>
        new()
        {
            Id = "insight-hibernation",
            Kind = SpaceInsightKind.HibernationFile,
            TitleKey = PortableTextKeys.InsightHibernationTitle,
            DescriptionKey = PortableTextKeys.InsightHibernationDesc,
            DisplayName = "hiberfil.sys",
            FolderPath = @"C:\hiberfil.sys",
            SizeBytes = 6 * GiB,
            CanOpenFolder = false,
            CanDisableHibernation = true
        };

    private static HealthDiagnosticItem CreateVsLeakDiagnostic() =>
        new()
        {
            Id = "doctor-vs-leak",
            Severity = DiagnosticSeverity.Warning,
            TitleKey = PortableTextKeys.DoctorVsLeakTitle,
            SummaryKey = PortableTextKeys.DoctorVsLeakSummaryFormat,
            RecommendationKey = PortableTextKeys.DoctorVsLeakRecommendation,
            FormatArgs = ["14", "2.10 GB"]
        };

    private static HealthDiagnosticItem CreateCrashLoopDiagnostic(string affectedPath) =>
        new()
        {
            Id = "doctor-crash-loop",
            Severity = DiagnosticSeverity.Warning,
            TitleKey = PortableTextKeys.DoctorCrashLoopTitle,
            SummaryKey = PortableTextKeys.DoctorCrashLoopSummaryFormat,
            RecommendationKey = PortableTextKeys.DoctorCrashLoopRecommendation,
            FormatArgs = ["CrashApp.exe", "12", "1.45 GB"],
            AffectedPath = affectedPath
        };

    private static HealthDiagnosticItem CreateDockerLoopDiagnostic(string affectedPath) =>
        new()
        {
            Id = "doctor-docker-loop",
            Severity = DiagnosticSeverity.Critical,
            TitleKey = PortableTextKeys.DoctorDockerLoopTitle,
            SummaryKey = PortableTextKeys.DoctorDockerLoopSummaryFormat,
            RecommendationKey = PortableTextKeys.DoctorDockerLoopRecommendation,
            FormatArgs = ["api-worker", "38"],
            AffectedPath = affectedPath
        };

    private static DevRelocationOpportunity CreateDevRelocationOpportunity(
        PortableTestSandbox sandbox,
        IReadOnlyList<string> blockingProcesses) =>
        new()
        {
            CurrentSystemDriveCacheBytes = 5 * GiB,
            DetectedCacheRoots =
            [
                sandbox.CreateSubPath(@"detected-caches\nuget"),
                sandbox.CreateSubPath(@"detected-caches\npm-cache")
            ],
            EligibleInternalDrives =
            [
                new InternalDriveCandidate
                {
                    DriveRoot = @"E:\",
                    BusKind = StorageBusKind.Nvme,
                    TotalBytes = 1000 * GiB,
                    FreeBytes = 420 * GiB,
                    SuggestedDevCacheRoot = @"E:\DevCaches"
                },
                new InternalDriveCandidate
                {
                    DriveRoot = @"F:\",
                    BusKind = StorageBusKind.Sata,
                    TotalBytes = 500 * GiB,
                    FreeBytes = 210 * GiB,
                    SuggestedDevCacheRoot = @"F:\DevCaches"
                }
            ],
            ActiveBlockingProcesses = blockingProcesses
        };

    private static CategoryCardViewModel FindCategory(MainViewModel viewModel, string categoryId) =>
        Assert.Single(viewModel.Categories, card => string.Equals(card.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    private static DiscoveredSubItemViewModel FindSubItem(CategoryCardViewModel card, string subItemId) =>
        Assert.Single(card.SubItems, item => string.Equals(item.Id, subItemId, StringComparison.OrdinalIgnoreCase));

    private static SpaceInsightViewModel FindInsight(MainViewModel viewModel, SpaceInsightKind kind) =>
        Assert.Single(viewModel.SpaceInsights, item => item.Kind == kind);

    private static HealthDiagnosticViewModel FindDiagnostic(MainViewModel viewModel, string diagnosticId) =>
        Assert.Single(viewModel.HealthDiagnostics, item => string.Equals(item.Id, diagnosticId, StringComparison.OrdinalIgnoreCase));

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
        Application app = Application.Current ?? CreateApplicationSafely();
        Uri darkThemeUri = new("pack://application:,,,/C-Clean-Portable;component/Themes/DarkTheme.xaml", UriKind.Absolute);

        if (app.Resources.MergedDictionaries.Any(dict => dict.Source == darkThemeUri))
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

        if (!app.Resources.MergedDictionaries.Any(dict => dict.Source == darkThemeUri))
        {
            app.Resources.MergedDictionaries.Add(darkTheme);
        }
    }

    private static Application CreateApplicationSafely()
    {
        try
        {
            return new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
        }
        catch (InvalidOperationException) when (Application.Current is not null)
        {
            return Application.Current;
        }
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

    private sealed record FakeV3ScanPayload(
        IReadOnlyList<PortableCategoryScanItem> Categories,
        IReadOnlyList<SpaceInsightItem> SpaceInsights,
        IReadOnlyList<HealthDiagnosticItem> HealthDiagnostics,
        DevRelocationOpportunity? DevRelocation);

    private sealed class StubElevationLauncher(bool succeeds) : IElevationLauncher
    {
        public bool TryRestartElevated() => succeeds;
    }

    private sealed class StubConfirmationPrompt(bool result) : IUserConfirmationPrompt
    {
        public int InvocationCount { get; private set; }

        public string? LastTitle { get; private set; }

        public string? LastMessage { get; private set; }

        public bool Confirm(string title, string message)
        {
            InvocationCount++;
            LastTitle = title;
            LastMessage = message;
            return result;
        }
    }

    private sealed class FakeV3PortableCleanupEngine(
        DriveSpaceSnapshot initialDriveSpace,
        string expectedAuditPath,
        bool isElevated) : IPortableCleanupEngine
    {
        private DriveSpaceSnapshot _currentDriveSpace = initialDriveSpace;

        public required FakeV3ScanPayload ScanPayload { get; set; }

        public HibernationDisableResult? NextHibernationResult { get; set; }

        public DevRelocationResult? NextRelocationResult { get; set; }

        public bool IsElevated => isElevated;

        public bool IsReadOnlyUsbFallback => false;

        public string TargetDrive => _currentDriveSpace.DriveRoot;

        public string MachineName => "PORTABLE-V3-TEST-PC";

        public bool UsedFiveArgCleanOverload { get; private set; }

        public HashSet<string>? LastCleanedCategoryIds { get; private set; }

        public HashSet<string>? LastCleanedSubItemIds { get; private set; }

        public List<string> OpenedFolders { get; } = [];

        public int DisableHibernationCallCount { get; private set; }

        public int RelocateCallCount { get; private set; }

        public string? LastRelocationDestinationDrive { get; private set; }

        public DriveSpaceSnapshot GetCurrentDriveSpace() => _currentDriveSpace;

        public Task<PortableScanResult> ScanAsync(
            IProgress<PortableScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long totalReclaimable = ScanPayload.Categories.Where(item => item.IsVisible).Sum(item => item.ReclaimableBytes);
            long safeDefaultReclaimable = ScanPayload.Categories
                .Where(item => item.IsVisible && item.IsSelectable && item.CheckedByDefault)
                .Sum(item => item.ReclaimableBytes);

            progress?.Report(new PortableScanProgress(
                CompletedCategories: ScanPayload.Categories.Count,
                TotalCategories: ScanPayload.Categories.Count,
                CurrentCategoryTitleKey: PortableTextKeys.CatSmartDiscoveredTitle,
                DiscoveredBytesSoFar: totalReclaimable));

            PortableScanResult result = new()
            {
                ScannedAtUtc = new DateTime(2026, 12, 12, 14, 0, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                IsElevated = IsElevated,
                IsWindowsUpdateActive = false,
                DriveSpace = _currentDriveSpace,
                Categories = ScanPayload.Categories,
                TotalReclaimableBytes = totalReclaimable,
                SafeDefaultReclaimableBytes = safeDefaultReclaimable,
                SpaceInsights = ScanPayload.SpaceInsights,
                HealthDiagnostics = ScanPayload.HealthDiagnostics,
                DevRelocation = ScanPayload.DevRelocation
            };

            return Task.FromResult(result);
        }

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            UsedFiveArgCleanOverload = false;
            return ExecuteCleanCore(scanResult, selectedCategoryIds, selectedSubItemIds: null, progress, cancellationToken);
        }

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IReadOnlySet<string>? selectedSubItemIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            UsedFiveArgCleanOverload = true;
            return ExecuteCleanCore(scanResult, selectedCategoryIds, selectedSubItemIds, progress, cancellationToken);
        }

        public bool TryOpenFolder(string folderPath)
        {
            OpenedFolders.Add(folderPath);
            return true;
        }

        public Task<HibernationDisableResult> DisableHibernationAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DisableHibernationCallCount++;

            HibernationDisableResult outcome = NextHibernationResult ?? new HibernationDisableResult
            {
                Succeeded = false,
                EstimatedBytesFreed = 0L,
                UpdatedDriveSpace = _currentDriveSpace,
                Details = "Not configured"
            };

            _currentDriveSpace = outcome.UpdatedDriveSpace;
            return Task.FromResult(outcome);
        }

        public Task<DevRelocationResult> RelocateDevCachesAsync(
            string destinationDriveRoot,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelocateCallCount++;
            LastRelocationDestinationDrive = destinationDriveRoot;

            DevRelocationResult outcome = NextRelocationResult ?? new DevRelocationResult
            {
                Succeeded = false,
                TargetDevCacheRoot = string.Empty,
                BytesClearedFromSystemDrive = 0L,
                AppliedEnvironmentVariables = new Dictionary<string, string>(),
                BlockingProcesses = [],
                Details = "Not configured"
            };

            if (outcome.Succeeded && outcome.BytesClearedFromSystemDrive > 0)
            {
                _currentDriveSpace = _currentDriveSpace with
                {
                    FreeBytes = _currentDriveSpace.FreeBytes + outcome.BytesClearedFromSystemDrive
                };
            }

            return Task.FromResult(outcome);
        }

        private Task<PortableCleanResult> ExecuteCleanCore(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IReadOnlySet<string>? selectedSubItemIds,
            IProgress<PortableCleanProgress>? progress,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LastCleanedCategoryIds = selectedCategoryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            LastCleanedSubItemIds = selectedSubItemIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);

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

                long categoryFreed = category.SubItems.Count > 0 && LastCleanedSubItemIds is not null
                    ? category.SubItems
                        .Where(sub => LastCleanedSubItemIds.Contains(sub.Id))
                        .Sum(sub => sub.ReclaimableBytes)
                    : category.ReclaimableBytes;

                int categoryDeleted = category.SubItems.Count > 0 && LastCleanedSubItemIds is not null
                    ? (int)category.SubItems
                        .Where(sub => LastCleanedSubItemIds.Contains(sub.Id))
                        .Sum(sub => sub.ItemCount)
                    : (int)category.ItemCount;

                bytesFreed += categoryFreed;
                totalDeleted += categoryDeleted;
                outcomes.Add(new PortableCategoryAuditEntry
                {
                    CategoryId = category.Id,
                    Status = PortableCategoryCleanStatus.Cleaned,
                    BytesFreed = categoryFreed,
                    DeletedCount = categoryDeleted,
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
                CurrentCategoryTitleKey: PortableTextKeys.CatSmartDiscoveredTitle,
                BytesFreedSoFar: bytesFreed));

            PortableCleanAuditReport auditReport = new()
            {
                SchemaVersion = 1,
                CleanedAtUtc = new DateTime(2026, 12, 12, 14, 5, 0, DateTimeKind.Utc),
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
            Path.Combine(AppContext.BaseDirectory, ".portable-v3-ui-test-sandboxes"));

        private bool _disposed;

        public PortableTestSandbox()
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

        public string CreateAuditLogPath() =>
            CreateSubPath(Path.Combine("C-Clean-Data", "logs", "audit-v3-20261212.json"));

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
