using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable.Localization;
using Cclean.Portable.ViewModels;
using Xunit;

namespace Cclean.Portable.Tests;

public sealed class PortableV4UiTests
{
    private const long MiB = 1024L * 1024L;
    private const long GiB = 1024L * 1024L * 1024L;

    private static readonly string[] AllV4LocalizationKeys =
    [
        PortableTextKeys.SmartCleanButton,
        PortableTextKeys.HeroSimpleTitle,
        PortableTextKeys.HeroSimpleSubtitle,
        PortableTextKeys.SmartScanRunningStatus,
        PortableTextKeys.SmartCleanRunningStatus,
        PortableTextKeys.ElapsedTimeFormat,
        PortableTextKeys.SummarySimpleHeadline,
        PortableTextKeys.SummaryBeforeAfterFormat,
        PortableTextKeys.SummaryNothingFoundNote,
        PortableTextKeys.BackToSimpleHomeButton,
        PortableTextKeys.BrowserRetryBannerFormat,
        PortableTextKeys.BrowserRetryButton,
        PortableTextKeys.BrowserStillOpenNoticeFormat,
        PortableTextKeys.AdvancedOptionsButton,
        PortableTextKeys.AdvancedOptionsExtraBadgeFormat,
        PortableTextKeys.AdvancedOptionsSubtitle,
        PortableTextKeys.WhereDidSpaceGoButton,
        PortableTextKeys.CatRecycleBinAgedTitle,
        PortableTextKeys.CatRecycleBinAgedDesc,
        PortableTextKeys.RecycleBinAgedItemsFormat,
        PortableTextKeys.RecycleBinFullCardTitle,
        PortableTextKeys.RecycleBinFullCardDesc,
        PortableTextKeys.OpenRecycleBinButton,
        PortableTextKeys.EmptyRecycleBinFullButton,
        PortableTextKeys.EmptyRecycleBinConfirmFormat,
        PortableTextKeys.EmptyRecycleBinConfirmNoPreviewFormat,
        PortableTextKeys.EmptyRecycleBinSuccessFormat,
        PortableTextKeys.EmptyRecycleBinFailed,
        PortableTextKeys.HibernationCardTitle,
        PortableTextKeys.HibernationEnabledDescFormat,
        PortableTextKeys.HibernationDisabledDesc,
        PortableTextKeys.EnableHibernationButton,
        PortableTextKeys.EnableHibernationSuccess,
        PortableTextKeys.EnableHibernationFailed
    ];

    private static readonly (string Key, object[] Args, string[] ExpectedTokens)[] V4FormatCases =
    [
        (PortableTextKeys.ElapsedTimeFormat, ["00:12"], ["00:12"]),
        (PortableTextKeys.SummaryBeforeAfterFormat, ["80.00 GB", "81.50 GB"], ["80.00 GB", "81.50 GB"]),
        (PortableTextKeys.BrowserRetryBannerFormat, ["250.00 MB", "Google Chrome Cache"], ["250.00 MB", "Google Chrome Cache"]),
        (PortableTextKeys.BrowserStillOpenNoticeFormat, ["Google Chrome Cache"], ["Google Chrome Cache"]),
        (PortableTextKeys.AdvancedOptionsExtraBadgeFormat, ["4.20 GB"], ["4.20 GB"]),
        (PortableTextKeys.RecycleBinAgedItemsFormat, [1250L], ["1,250"]),
        (PortableTextKeys.EmptyRecycleBinConfirmFormat, [12L, "500.00 MB", "• file1.pdf\n• file2.pdf"], ["12", "500.00 MB", "file1.pdf", "file2.pdf"]),
        (PortableTextKeys.EmptyRecycleBinConfirmNoPreviewFormat, [12L, "500.00 MB"], ["12", "500.00 MB"]),
        (PortableTextKeys.EmptyRecycleBinSuccessFormat, ["500.00 MB"], ["500.00 MB"]),
        (PortableTextKeys.HibernationEnabledDescFormat, ["6.00 GB"], ["6.00 GB"])
    ];

    [Fact]
    public void LocalizationCatalog_AllV4Keys_ExistNonEmptyWithFullParityAndCleanFormatting()
    {
        string[] definedTextKeys = typeof(PortableTextKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(34, AllV4LocalizationKeys.Length);
        Assert.Equal(AllV4LocalizationKeys.Length, AllV4LocalizationKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(LocalizationCatalog.English.Count, LocalizationCatalog.Arabic.Count);
        Assert.Equal(definedTextKeys.Length, LocalizationCatalog.English.Count);
        Assert.All(definedTextKeys, key =>
        {
            Assert.True(LocalizationCatalog.English.ContainsKey(key), $"Missing English key: {key}");
            Assert.True(LocalizationCatalog.Arabic.ContainsKey(key), $"Missing Arabic key: {key}");
        });

        Assert.All(AllV4LocalizationKeys, key =>
        {
            Assert.True(LocalizationCatalog.English.TryGetValue(key, out string? englishText), $"Missing v4 English key: {key}");
            Assert.True(LocalizationCatalog.Arabic.TryGetValue(key, out string? arabicText), $"Missing v4 Arabic key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty v4 English value for key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(arabicText), $"Empty v4 Arabic value for key: {key}");
            Assert.Equal(englishText, LocalizationCatalog.Get(PortableLanguage.English, key));
            Assert.Equal(arabicText, LocalizationCatalog.Get(PortableLanguage.Arabic, key));
        });

        foreach ((string key, object[] args, string[] expectedTokens) in V4FormatCases)
        {
            foreach (PortableLanguage language in new[] { PortableLanguage.English, PortableLanguage.Arabic })
            {
                string formatted = LocalizationCatalog.Format(language, key, args);
                Assert.False(string.IsNullOrWhiteSpace(formatted));
                Assert.DoesNotContain("{0", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2", formatted, StringComparison.Ordinal);

                foreach (string token in expectedTokens)
                {
                    Assert.Contains(token, formatted, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public async Task SmartCleanCommand_EndToEnd_CleansOnlySafeCategoriesNeverTouchesRecycleBinOrAdvancedAndShowsBeforeAfterSummary()
    {
        using PortableTestSandbox sandbox = new();
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        FakeV4PortableCleanupEngine engine = new(initialSpace, sandbox.CreateAuditLogPath(), isElevated: true)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories:
                [
                    CreateTempFilesCategory(reclaimableBytes: 150 * MiB, itemCount: 30, isSelectable: true),
                    CreateHeuristicCategoryWithHighAndTamperedMedium(sandbox),
                    CreateRecycleBinAgedCategory(reclaimableBytes: 120 * MiB, itemCount: 3),
                    CreateHiddenFullRecycleBinCategory(reclaimableBytes: 500 * MiB, itemCount: 12),
                    CreateDevCachesCategory(reclaimableBytes: 256 * MiB, itemCount: 200),
                    CreateWindowsOldCategory(reclaimableBytes: 18 * GiB),
                    CreateDismCategory(reclaimableBytes: 2 * GiB),
                    CreateEmptyRootOrphansCategory()
                ])
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));

        await viewModel.SmartCleanCommand.ExecuteAsync();

        Assert.Equal(1, engine.CleanCallCount);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(2, engine.LastCleanedCategoryIds.Count);
        Assert.Contains(PortableCategoryIds.TempFiles, engine.LastCleanedCategoryIds);
        Assert.Contains(PortableCategoryIds.SmartDiscoveredAppCaches, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.RecycleBin, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.RecycleBinAged, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.DevCaches, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.WindowsOld, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.DismWinSxS, engine.LastCleanedCategoryIds);
        Assert.DoesNotContain(PortableCategoryIds.EmptyRootOrphans, engine.LastCleanedCategoryIds);

        Assert.NotNull(engine.LastCleanedSubItemIds);
        Assert.Equal("sub-high-app", Assert.Single(engine.LastCleanedSubItemIds));
        Assert.DoesNotContain("sub-medium-tampered", engine.LastCleanedSubItemIds);

        long expectedFreedBytes = (150 * MiB) + (100 * MiB);
        long expectedBeforeFree = initialSpace.FreeBytes;
        long expectedAfterFree = initialSpace.FreeBytes + expectedFreedBytes;

        Assert.Equal(PortableWorkflowStep.Summary, viewModel.CurrentStep);
        Assert.True(viewModel.IsSummary);
        Assert.True(viewModel.ShowSummaryFreedHeadline);
        Assert.False(viewModel.ShowSummaryNothingFoundNote);
        Assert.Equal(expectedFreedBytes, viewModel.SummaryTotalBytesFreed);
        Assert.Equal(expectedBeforeFree, viewModel.FreeSpaceBeforeBytes);
        Assert.Equal(expectedAfterFree, viewModel.FreeSpaceAfterBytes);
        Assert.True(viewModel.AdvancedExtraBytes > 0);
        Assert.True(viewModel.HasAdvancedExtraBytes);

        string beforeFormatted = DriftAnalyzer.FormatBytes(expectedBeforeFree);
        string afterFormatted = DriftAnalyzer.FormatBytes(expectedAfterFree);
        string freedFormatted = DriftAnalyzer.FormatBytes(expectedFreedBytes);
        string advancedFormatted = DriftAnalyzer.FormatBytes(viewModel.AdvancedExtraBytes);

        Assert.Contains(beforeFormatted, viewModel.SummaryBeforeAfterText, StringComparison.Ordinal);
        Assert.Contains(afterFormatted, viewModel.SummaryBeforeAfterText, StringComparison.Ordinal);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.SummaryBeforeAfterFormat, beforeFormatted, afterFormatted),
            viewModel.SummaryBeforeAfterText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.AdvancedOptionsExtraBadgeFormat, advancedFormatted),
            viewModel.AdvancedExtraBytesBadgeText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.SummaryFreedFormat, freedFormatted),
            viewModel.SummaryFreedHeadline);

        viewModel.SetArabicCommand.Execute(null);

        Assert.Equal(FlowDirection.RightToLeft, viewModel.Loc.RootFlowDirection);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.SummaryBeforeAfterFormat, beforeFormatted, afterFormatted),
            viewModel.SummaryBeforeAfterText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.AdvancedOptionsExtraBadgeFormat, advancedFormatted),
            viewModel.AdvancedExtraBytesBadgeText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.SummaryFreedFormat, freedFormatted),
            viewModel.SummaryFreedHeadline);

        viewModel.SetEnglishCommand.Execute(null);

        Assert.Equal(FlowDirection.LeftToRight, viewModel.Loc.RootFlowDirection);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.SummaryBeforeAfterFormat, beforeFormatted, afterFormatted),
            viewModel.SummaryBeforeAfterText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.AdvancedOptionsExtraBadgeFormat, advancedFormatted),
            viewModel.AdvancedExtraBytesBadgeText);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.SummaryFreedFormat, freedFormatted),
            viewModel.SummaryFreedHeadline);
    }

    [Fact]
    public async Task SmartCleanCommand_WhenAlreadyClean_ShowsNothingFoundNoteCleanly()
    {
        using PortableTestSandbox sandbox = new();
        FakeV4PortableCleanupEngine engine = new(CreateDefaultDriveSpace(), sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories:
                [
                    CreateTempFilesCategory(reclaimableBytes: 0L, itemCount: 0, isSelectable: false),
                    CreateDevCachesCategory(reclaimableBytes: 64 * MiB, itemCount: 15)
                ])
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));

        await viewModel.SmartCleanCommand.ExecuteAsync();

        Assert.True(viewModel.IsSummary);
        Assert.Equal(PortableWorkflowStep.Summary, viewModel.CurrentStep);
        Assert.Equal(0, engine.CleanCallCount);
        Assert.Equal(0L, viewModel.SummaryTotalBytesFreed);
        Assert.True(viewModel.ShowSummaryNothingFoundNote);
        Assert.False(viewModel.ShowSummaryFreedHeadline);
    }

    [Fact]
    public async Task SmartCleanCommand_WithRunningBrowser_ShowsRetryTipAndRetryCleansOnceClosed()
    {
        using PortableTestSandbox sandbox = new();
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        FakeV4PortableCleanupEngine engine = new(initialSpace, sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories:
                [
                    CreateTempFilesCategory(reclaimableBytes: 100 * MiB, itemCount: 20, isSelectable: true),
                    CreateChromeCategory(reclaimableBytes: 250 * MiB, isRunning: true)
                ])
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));

        await viewModel.SmartCleanCommand.ExecuteAsync();

        Assert.Equal(1, engine.CleanCallCount);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(PortableCategoryIds.TempFiles, Assert.Single(engine.LastCleanedCategoryIds));
        Assert.True(viewModel.IsSummary);
        Assert.True(viewModel.HasBlockedBrowsersAfterClean);
        Assert.True(viewModel.RetryBlockedBrowsersCommand.CanExecute(null));
        Assert.Equal(250 * MiB, viewModel.BlockedBrowserEstimatedBytes);

        string formattedBlockedSize = DriftAnalyzer.FormatBytes(250 * MiB);
        Assert.Contains("Chrome", viewModel.BrowserRetryBannerText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("250", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.BrowserRetryBannerFormat,
                formattedBlockedSize,
                LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.CatBrowserChromeTitle)),
            viewModel.BrowserRetryBannerText);

        viewModel.SetArabicCommand.Execute(null);
        Assert.Contains("Chrome", viewModel.BrowserRetryBannerText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("250", viewModel.BrowserRetryBannerText, StringComparison.Ordinal);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.BrowserRetryBannerFormat,
                formattedBlockedSize,
                LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.CatBrowserChromeTitle)),
            viewModel.BrowserRetryBannerText);
        viewModel.SetEnglishCommand.Execute(null);

        await viewModel.RetryBlockedBrowsersCommand.ExecuteAsync();

        Assert.True(viewModel.IsSummary);
        Assert.Equal(1, engine.CleanCallCount);
        Assert.True(viewModel.HasBlockedBrowsersAfterClean);
        Assert.True(viewModel.HasTransientNotice);
        Assert.False(viewModel.IsTransientNoticeSuccess);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.BrowserStillOpenNoticeFormat,
                LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.CatBrowserChromeTitle)),
            viewModel.TransientNoticeText);

        viewModel.SetArabicCommand.Execute(null);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.BrowserStillOpenNoticeFormat,
                LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.CatBrowserChromeTitle)),
            viewModel.TransientNoticeText);
        viewModel.SetEnglishCommand.Execute(null);

        engine.ScanPayload = new FakeV4ScanPayload(
            Categories:
            [
                CreateTempFilesCategory(reclaimableBytes: 0L, itemCount: 0, isSelectable: false),
                CreateChromeCategory(reclaimableBytes: 250 * MiB, isRunning: false)
            ]);

        await viewModel.RetryBlockedBrowsersCommand.ExecuteAsync();

        Assert.Equal(2, engine.CleanCallCount);
        Assert.NotNull(engine.LastCleanedCategoryIds);
        Assert.Equal(PortableCategoryIds.BrowserChrome, Assert.Single(engine.LastCleanedCategoryIds));
        Assert.True(viewModel.IsSummary);
        Assert.Equal(350 * MiB, viewModel.SummaryTotalBytesFreed);
        Assert.Equal(initialSpace.FreeBytes, viewModel.FreeSpaceBeforeBytes);
        Assert.Equal(initialSpace.FreeBytes + (350 * MiB), viewModel.FreeSpaceAfterBytes);
        Assert.False(viewModel.HasBlockedBrowsersAfterClean);
        Assert.Equal(0L, viewModel.BlockedBrowserEstimatedBytes);
        Assert.False(viewModel.RetryBlockedBrowsersCommand.CanExecute(null));
        Assert.False(viewModel.HasTransientNotice);
    }

    [Fact]
    public async Task RecycleBinManualReview_OpenAndFullEmptyConfirmationPreview_ShowsUpToFiveRecentNamesAndRespectsCancel()
    {
        using PortableTestSandbox sandbox = new();
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        RecycleBinDetailsSnapshot details = new()
        {
            TotalItemCount = 12,
            TotalSizeBytes = 500 * MiB,
            AgedItemCount = 3,
            AgedSizeBytes = 120 * MiB,
            RecentOriginalFileNames =
            [
                "file1.pdf",
                "file2.pdf",
                "file3.pdf",
                "file4.pdf",
                "file5.pdf",
                "file6.pdf"
            ]
        };

        FakeV4PortableCleanupEngine engine = new(initialSpace, sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories: [CreateRecycleBinAgedCategory(reclaimableBytes: 120 * MiB, itemCount: 3)],
                RecycleBinDetails: details),
            NextEmptyRecycleBinResult = new PortableCategoryAuditEntry
            {
                CategoryId = PortableCategoryIds.RecycleBin,
                Status = PortableCategoryCleanStatus.Cleaned,
                BytesFreed = 500 * MiB,
                DeletedCount = 12,
                LockedSkippedCount = 0,
                GuardrailRejectedCount = 0,
                Details = "Emptied"
            }
        };

        MutableConfirmationPrompt confirmationPrompt = new(nextResult: false);
        MainViewModel viewModel = CreateViewModel(engine, sandbox, confirmationPrompt);

        await viewModel.ScanCommand.ExecuteAsync();

        CategoryCardViewModel agedCard = FindCategory(viewModel, PortableCategoryIds.RecycleBinAged);
        Assert.True(agedCard.HasRecycleBinSubtitle);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.RecycleBinAgedItemsFormat, 3L),
            agedCard.RecycleBinSubtitle);

        viewModel.SetArabicCommand.Execute(null);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.Arabic, PortableTextKeys.RecycleBinAgedItemsFormat, 3L),
            agedCard.RecycleBinSubtitle);
        viewModel.SetEnglishCommand.Execute(null);

        viewModel.OpenRecycleBinCommand.Execute(null);
        Assert.Equal(1, engine.OpenRecycleBinCallCount);

        await viewModel.EmptyRecycleBinFullCommand.ExecuteAsync();

        Assert.Equal(1, confirmationPrompt.InvocationCount);
        Assert.NotNull(confirmationPrompt.LastMessage);
        Assert.Contains("12", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("500", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains(DriftAnalyzer.FormatBytes(500 * MiB), confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("file1.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("file2.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("file3.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("file4.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Contains("file5.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("file6.pdf", confirmationPrompt.LastMessage, StringComparison.Ordinal);
        Assert.Equal(0, engine.EmptyRecycleBinFullCallCount);
        Assert.Equal(12L, viewModel.RecycleBinTotalItemCount);
        Assert.Equal(500 * MiB, viewModel.RecycleBinTotalSizeBytes);
        Assert.True(viewModel.CanEmptyRecycleBinFull);
        Assert.True(agedCard.IsSelectable);

        confirmationPrompt.NextResult = true;
        await viewModel.EmptyRecycleBinFullCommand.ExecuteAsync();

        Assert.Equal(2, confirmationPrompt.InvocationCount);
        Assert.Equal(1, engine.EmptyRecycleBinFullCallCount);
        Assert.Equal(0L, viewModel.RecycleBinTotalItemCount);
        Assert.Equal(0L, viewModel.RecycleBinTotalSizeBytes);
        Assert.False(viewModel.CanEmptyRecycleBinFull);
        Assert.False(viewModel.EmptyRecycleBinFullCommand.CanExecute(null));
        Assert.False(agedCard.IsSelectable);
        Assert.Equal(0L, agedCard.ReclaimableBytes);
        Assert.True(viewModel.HasTransientNotice);
        Assert.True(viewModel.IsTransientNoticeSuccess);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.English,
                PortableTextKeys.EmptyRecycleBinSuccessFormat,
                DriftAnalyzer.FormatBytes(500 * MiB)),
            viewModel.TransientNoticeText);

        viewModel.SetArabicCommand.Execute(null);
        Assert.Equal(
            LocalizationCatalog.Format(
                PortableLanguage.Arabic,
                PortableTextKeys.EmptyRecycleBinSuccessFormat,
                DriftAnalyzer.FormatBytes(500 * MiB)),
            viewModel.TransientNoticeText);
    }

    [Fact]
    public async Task HibernationReversibleToggle_ElevatedUserCanDisableThenReEnableAndUnelevatedIsBlocked()
    {
        using PortableTestSandbox sandbox = new();
        DriveSpaceSnapshot initialSpace = CreateDefaultDriveSpace();
        long hibernationBytes = 6 * GiB;

        FakeV4PortableCleanupEngine unelevatedEngine = new(initialSpace, sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories: [CreateTempFilesCategory(reclaimableBytes: 64 * MiB, itemCount: 10, isSelectable: true)],
                SpaceInsights: [CreateHibernationInsight(hibernationBytes)],
                IsHibernationEnabled: true,
                HibernationFileBytes: hibernationBytes)
        };

        MainViewModel unelevatedVm = CreateViewModel(unelevatedEngine, sandbox, new MutableConfirmationPrompt(true));
        await unelevatedVm.ScanCommand.ExecuteAsync();

        Assert.True(unelevatedVm.ShowHibernationRequiresAdmin);
        Assert.False(unelevatedVm.CanToggleHibernation);
        Assert.False(unelevatedVm.ToggleHibernationCommand.CanExecute(null));

        await unelevatedVm.ToggleHibernationCommand.ExecuteAsync();
        Assert.Equal(0, unelevatedEngine.DisableHibernationCallCount);
        Assert.Equal(0, unelevatedEngine.EnableHibernationCallCount);

        DriveSpaceSnapshot spaceAfterDisable = initialSpace with { FreeBytes = initialSpace.FreeBytes + hibernationBytes };
        FakeV4PortableCleanupEngine elevatedEngine = new(initialSpace, sandbox.CreateAuditLogPath(), isElevated: true)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories: [CreateTempFilesCategory(reclaimableBytes: 64 * MiB, itemCount: 10, isSelectable: true)],
                SpaceInsights: [CreateTelegramInsight(sandbox), CreateHibernationInsight(hibernationBytes)],
                IsHibernationEnabled: true,
                HibernationFileBytes: hibernationBytes),
            NextDisableHibernationResult = new HibernationDisableResult
            {
                Succeeded = true,
                EstimatedBytesFreed = hibernationBytes,
                UpdatedDriveSpace = spaceAfterDisable,
                Details = "Disabled"
            },
            NextEnableHibernationResult = new HibernationDisableResult
            {
                Succeeded = true,
                EstimatedBytesFreed = 0L,
                UpdatedDriveSpace = initialSpace,
                Details = "Enabled"
            }
        };

        MutableConfirmationPrompt confirmationPrompt = new(nextResult: true);
        MainViewModel elevatedVm = CreateViewModel(elevatedEngine, sandbox, confirmationPrompt);
        await elevatedVm.ScanCommand.ExecuteAsync();

        Assert.False(elevatedVm.ShowHibernationRequiresAdmin);
        Assert.True(elevatedVm.CanToggleHibernation);
        Assert.True(elevatedVm.ToggleHibernationCommand.CanExecute(null));
        Assert.True(elevatedVm.IsHibernationEnabled);
        Assert.Equal(hibernationBytes, elevatedVm.HibernationFileBytes);
        Assert.Contains(elevatedVm.SpaceInsights, item => item.Kind == SpaceInsightKind.HibernationFile);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.DisableHibernationButton),
            elevatedVm.HibernationToggleButtonText);

        await elevatedVm.ToggleHibernationCommand.ExecuteAsync();

        Assert.Equal(1, confirmationPrompt.InvocationCount);
        Assert.Equal(1, elevatedEngine.DisableHibernationCallCount);
        Assert.Equal(0, elevatedEngine.EnableHibernationCallCount);
        Assert.False(elevatedVm.IsHibernationEnabled);
        Assert.Equal(0L, elevatedVm.HibernationFileBytes);
        Assert.DoesNotContain(elevatedVm.SpaceInsights, item => item.Kind == SpaceInsightKind.HibernationFile);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.EnableHibernationButton),
            elevatedVm.HibernationToggleButtonText);
        Assert.True(elevatedVm.HasTransientNotice);
        Assert.True(elevatedVm.IsTransientNoticeSuccess);

        await elevatedVm.ToggleHibernationCommand.ExecuteAsync();

        Assert.Equal(1, confirmationPrompt.InvocationCount);
        Assert.Equal(1, elevatedEngine.EnableHibernationCallCount);
        Assert.True(elevatedVm.IsHibernationEnabled);
        Assert.Equal(hibernationBytes, elevatedVm.HibernationFileBytes);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.DisableHibernationButton),
            elevatedVm.HibernationToggleButtonText);
        Assert.True(elevatedVm.HasTransientNotice);
        Assert.True(elevatedVm.IsTransientNoticeSuccess);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.EnableHibernationSuccess),
            elevatedVm.TransientNoticeText);

        elevatedVm.SetArabicCommand.Execute(null);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.DisableHibernationButton),
            elevatedVm.HibernationToggleButtonText);
        Assert.Equal(
            LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.EnableHibernationSuccess),
            elevatedVm.TransientNoticeText);
    }

    [Fact]
    public async Task HeuristicCategory_OnlyMediumSubItems_IsOmittedCompletelyFromUi()
    {
        using PortableTestSandbox sandbox = new();
        PortableCategoryScanItem mediumOnlyHeuristic = new()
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
            ReclaimableBytes = 140 * MiB,
            ItemCount = 190,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = true,
            SubItems =
            [
                new PortableDiscoveredSubItem
                {
                    Id = "sub-medium-pixel",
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
                    Id = "sub-medium-render",
                    AppName = "RenderBox",
                    RelativeLeafLabel = @"RenderBox\scratch",
                    FullPath = sandbox.CreateSubPath(@"apps\RenderBox\scratch"),
                    ReclaimableBytes = 60 * MiB,
                    ItemCount = 80,
                    Confidence = HeuristicConfidence.Medium,
                    IsSelectable = true,
                    CheckedByDefault = false,
                    BlockingProcesses = [],
                    RequiredClosedProcesses = ["renderbox"]
                }
            ]
        };

        FakeV4PortableCleanupEngine engine = new(CreateDefaultDriveSpace(), sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories:
                [
                    CreateTempFilesCategory(reclaimableBytes: 96 * MiB, itemCount: 18, isSelectable: true),
                    mediumOnlyHeuristic
                ])
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));

        await viewModel.ScanCommand.ExecuteAsync();

        Assert.DoesNotContain(
            viewModel.Categories,
            card => string.Equals(card.Id, PortableCategoryIds.SmartDiscoveredAppCaches, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(viewModel.Categories, card => card.Kind == PortableCategoryKind.HeuristicAppCaches);
        Assert.Equal(PortableCategoryIds.TempFiles, Assert.Single(viewModel.Categories).Id);
    }

    [Fact]
    public async Task LongRunningOperation_TicksElapsedTimerAndStopsCleanlyOnCancel()
    {
        using PortableTestSandbox sandbox = new();
        TaskCompletionSource<bool> scanGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> scanStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<int> firstTickReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<int>? postCancelTickDetector = null;

        FakeV4PortableCleanupEngine engine = new(CreateDefaultDriveSpace(), sandbox.CreateAuditLogPath(), isElevated: false)
        {
            ScanPayload = new FakeV4ScanPayload(
                Categories: [CreateTempFilesCategory(reclaimableBytes: 64 * MiB, itemCount: 10, isSelectable: true)]),
            ScanGate = scanGate,
            ScanStartedSignal = scanStarted
        };

        MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));
        viewModel.PropertyChanged += (_, args) =>
        {
            if (!string.Equals(args.PropertyName, nameof(MainViewModel.ElapsedSeconds), StringComparison.Ordinal))
            {
                return;
            }

            int seconds = viewModel.ElapsedSeconds;
            if (seconds >= 1)
            {
                firstTickReached.TrySetResult(seconds);
            }

            Volatile.Read(ref postCancelTickDetector)?.TrySetResult(seconds);
        };

        Task smartCleanTask = viewModel.SmartCleanCommand.ExecuteAsync();

        await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(viewModel.IsBusy);
        Assert.True(viewModel.ShowElapsedTime);
        Assert.True(viewModel.CancelCommand.CanExecute(null));

        int tickedSeconds = await firstTickReached.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(tickedSeconds >= 1);
        Assert.True(viewModel.ElapsedSeconds >= 1);
        Assert.NotEqual("00:00", viewModel.ElapsedTimeFormatted);
        Assert.Equal(
            LocalizationCatalog.Format(PortableLanguage.English, PortableTextKeys.ElapsedTimeFormat, viewModel.ElapsedTimeFormatted),
            viewModel.ElapsedTimeText);

        viewModel.CancelCommand.Execute(null);
        await smartCleanTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.ShowElapsedTime);
        Assert.True(viewModel.IsReadyToScan);
        Assert.Equal(0, engine.CleanCallCount);

        int elapsedAtStop = viewModel.ElapsedSeconds;
        TaskCompletionSource<int> postCancelTicks = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref postCancelTickDetector, postCancelTicks);

        Task completed = await Task.WhenAny(postCancelTicks.Task, Task.Delay(TimeSpan.FromMilliseconds(1150)));
        Assert.NotSame(postCancelTicks.Task, completed);
        Assert.Equal(elapsedAtStop, viewModel.ElapsedSeconds);
    }

    [Fact]
    public void MainWindow_V4BrandingAndSimpleFirstViews_RendersIconVectorLogoAndLtrPinnedElementsOnStaThread()
    {
        using PortableTestSandbox sandbox = new();

        RunOnStaThread(() =>
        {
            EnsureWpfThemeResourcesLoaded();

            FakeV4PortableCleanupEngine engine = new(CreateDefaultDriveSpace(), sandbox.CreateAuditLogPath(), isElevated: true)
            {
                ScanPayload = new FakeV4ScanPayload(
                    Categories:
                    [
                        CreateTempFilesCategory(reclaimableBytes: 120 * MiB, itemCount: 25, isSelectable: true),
                        CreateDevCachesCategory(reclaimableBytes: 512 * MiB, itemCount: 90)
                    ],
                    RecycleBinDetails: new RecycleBinDetailsSnapshot
                    {
                        TotalItemCount = 4,
                        TotalSizeBytes = 200 * MiB,
                        AgedItemCount = 1,
                        AgedSizeBytes = 50 * MiB,
                        RecentOriginalFileNames = ["notes.txt"]
                    },
                    IsHibernationEnabled: true,
                    HibernationFileBytes: 6 * GiB)
            };

            MainViewModel viewModel = CreateViewModel(engine, sandbox, new MutableConfirmationPrompt(true));
            MainWindow window = new(viewModel);

            try
            {
                FlushWpfDispatcher();

                Assert.NotNull(window.Icon);
                Assert.True(window.Icon.Width > 0);
                Assert.True(window.Icon.Height > 0);
                Assert.Contains("cclean.ico", window.Icon.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                DrawingImage brandLogo = Assert.IsType<DrawingImage>(window.TryFindResource("BrandLogoDrawingImage"));
                Assert.True(brandLogo.IsFrozen);
                Assert.NotNull(brandLogo.Drawing);

                List<Image> brandLogoImages = EnumerateLogicalTree(window)
                    .OfType<Image>()
                    .Where(image => ReferenceEquals(image.Source, brandLogo))
                    .ToList();
                Assert.Equal(2, brandLogoImages.Count);

                Button smartCleanButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(MainViewModel.SmartCleanCommand));
                IReadOnlyList<Button> advancedButtons = FindAllBoundElements<Button>(window, Button.CommandProperty, nameof(MainViewModel.OpenAdvancedOptionsCommand));
                IReadOnlyList<Button> spaceInsightsButtons = FindAllBoundElements<Button>(window, Button.CommandProperty, nameof(MainViewModel.OpenSpaceInsightsCommand));
                Button openRecycleBinButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(MainViewModel.OpenRecycleBinCommand));
                Button emptyRecycleBinButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(MainViewModel.EmptyRecycleBinFullCommand));
                Button toggleHibernationButton = FindRequiredBoundElement<Button>(window, Button.CommandProperty, nameof(MainViewModel.ToggleHibernationCommand));

                Assert.NotEmpty(advancedButtons);
                Assert.NotEmpty(spaceInsightsButtons);
                Assert.Same(viewModel.SmartCleanCommand, smartCleanButton.Command);
                Assert.All(advancedButtons, button => Assert.Same(viewModel.OpenAdvancedOptionsCommand, button.Command));
                Assert.All(spaceInsightsButtons, button => Assert.Same(viewModel.OpenSpaceInsightsCommand, button.Command));
                Assert.Same(viewModel.OpenRecycleBinCommand, openRecycleBinButton.Command);
                Assert.Same(viewModel.EmptyRecycleBinFullCommand, emptyRecycleBinButton.Command);
                Assert.Same(viewModel.ToggleHibernationCommand, toggleHibernationButton.Command);

                IReadOnlyList<TextBlock> elapsedBlocks = FindAllBoundElements<TextBlock>(window, TextBlock.TextProperty, nameof(MainViewModel.ElapsedTimeFormatted));
                TextBlock recycleBinTotalSizeBlock = FindRequiredBoundElement<TextBlock>(window, TextBlock.TextProperty, nameof(MainViewModel.RecycleBinTotalSizeText));
                IReadOnlyList<TextBlock> advancedExtraBadgeBlocks = FindAllBoundElements<TextBlock>(window, TextBlock.TextProperty, nameof(MainViewModel.AdvancedExtraBytesBadgeText));

                Assert.NotEmpty(elapsedBlocks);
                Assert.NotEmpty(advancedExtraBadgeBlocks);

                viewModel.SmartCleanCommand.ExecuteAsync().GetAwaiter().GetResult();
                FlushWpfDispatcher();

                Assert.Equal(DriftAnalyzer.FormatBytes(200 * MiB), recycleBinTotalSizeBlock.Text);
                Assert.All(advancedExtraBadgeBlocks, block => Assert.Equal(viewModel.AdvancedExtraBytesBadgeText, block.Text));

                viewModel.SetArabicCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.Arabic, PortableTextKeys.SmartCleanButton),
                    Assert.IsType<string>(smartCleanButton.Content));
                Assert.All(brandLogoImages, image => Assert.Equal(FlowDirection.LeftToRight, image.FlowDirection));
                Assert.All(elapsedBlocks, block => Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection));
                Assert.Equal(FlowDirection.LeftToRight, recycleBinTotalSizeBlock.FlowDirection);
                Assert.Equal(DriftAnalyzer.FormatBytes(200 * MiB), recycleBinTotalSizeBlock.Text);
                Assert.All(advancedExtraBadgeBlocks, block =>
                {
                    Assert.Equal(FlowDirection.LeftToRight, block.FlowDirection);
                    Assert.Equal(viewModel.AdvancedExtraBytesBadgeText, block.Text);
                });

                viewModel.SetEnglishCommand.Execute(null);
                FlushWpfDispatcher();

                Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
                Assert.Equal(
                    LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.SmartCleanButton),
                    Assert.IsType<string>(smartCleanButton.Content));
            }
            finally
            {
                window.Close();
                window.DataContext = null;
            }
        });
    }

    private static MainViewModel CreateViewModel(
        FakeV4PortableCleanupEngine engine,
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

    private static CategoryCardViewModel FindCategory(MainViewModel viewModel, string categoryId) =>
        Assert.Single(viewModel.Categories, card => string.Equals(card.Id, categoryId, StringComparison.OrdinalIgnoreCase));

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

    private static PortableCategoryScanItem CreateChromeCategory(long reclaimableBytes, bool isRunning) =>
        new()
        {
            Id = PortableCategoryIds.BrowserChrome,
            Kind = PortableCategoryKind.FileRules,
            TitleKey = PortableTextKeys.CatBrowserChromeTitle,
            DescriptionKey = PortableTextKeys.CatBrowserChromeDesc,
            CheckedByDefault = true,
            IsVisible = true,
            IsSelectable = !isRunning,
            BlockReason = isRunning ? PortableCategoryBlockReason.BrowserRunning : PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = isRunning ? ["chrome"] : [],
            RequiredClosedProcesses = ["chrome"],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = 45,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = true
        };

    private static PortableCategoryScanItem CreateHeuristicCategoryWithHighAndTamperedMedium(PortableTestSandbox sandbox) =>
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
            ReclaimableBytes = 175 * MiB,
            ItemCount = 140,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = true,
            SubItems =
            [
                new PortableDiscoveredSubItem
                {
                    Id = "sub-high-app",
                    AppName = "ContosoStudio",
                    RelativeLeafLabel = @"ContosoStudio\Cache\Cache_Data",
                    FullPath = sandbox.CreateSubPath(@"apps\ContosoStudio\Cache\Cache_Data"),
                    ReclaimableBytes = 100 * MiB,
                    ItemCount = 80,
                    Confidence = HeuristicConfidence.High,
                    IsSelectable = true,
                    CheckedByDefault = true,
                    BlockingProcesses = [],
                    RequiredClosedProcesses = ["contosostudio"]
                },
                new PortableDiscoveredSubItem
                {
                    Id = "sub-medium-tampered",
                    AppName = "TamperedMediumApp",
                    RelativeLeafLabel = @"TamperedMediumApp\tmp-cache",
                    FullPath = sandbox.CreateSubPath(@"apps\TamperedMediumApp\tmp-cache"),
                    ReclaimableBytes = 75 * MiB,
                    ItemCount = 60,
                    Confidence = HeuristicConfidence.Medium,
                    IsSelectable = true,
                    CheckedByDefault = true,
                    BlockingProcesses = [],
                    RequiredClosedProcesses = ["tampered"]
                }
            ]
        };

    private static PortableCategoryScanItem CreateRecycleBinAgedCategory(long reclaimableBytes, long itemCount) =>
        new()
        {
            Id = PortableCategoryIds.RecycleBinAged,
            Kind = PortableCategoryKind.RecycleBinAged,
            TitleKey = PortableTextKeys.CatRecycleBinAgedTitle,
            DescriptionKey = PortableTextKeys.CatRecycleBinAgedDesc,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = false
        };

    private static PortableCategoryScanItem CreateHiddenFullRecycleBinCategory(long reclaimableBytes, long itemCount) =>
        new()
        {
            Id = PortableCategoryIds.RecycleBin,
            Kind = PortableCategoryKind.RecycleBin,
            TitleKey = PortableTextKeys.CatRecycleBinTitle,
            DescriptionKey = PortableTextKeys.CatRecycleBinDesc,
            CheckedByDefault = false,
            IsVisible = false,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = false
        };

    private static PortableCategoryScanItem CreateDevCachesCategory(long reclaimableBytes, long itemCount) =>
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
            ReclaimableBytes = reclaimableBytes,
            ItemCount = itemCount,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = false
        };

    private static PortableCategoryScanItem CreateWindowsOldCategory(long reclaimableBytes) =>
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
            ReclaimableBytes = reclaimableBytes,
            ItemCount = 4200,
            LockedSkippedDuringScan = 0,
            WarningNoteKey = PortableTextKeys.CatWindowsOldWarning,
            IsSmartCleanSafe = false
        };

    private static PortableCategoryScanItem CreateDismCategory(long reclaimableBytes) =>
        new()
        {
            Id = PortableCategoryIds.DismWinSxS,
            Kind = PortableCategoryKind.DismComponentCleanup,
            TitleKey = PortableTextKeys.CatDismWinSxSTitle,
            DescriptionKey = PortableTextKeys.CatDismWinSxSDesc,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = reclaimableBytes,
            ItemCount = 1,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = false
        };

    private static PortableCategoryScanItem CreateEmptyRootOrphansCategory() =>
        new()
        {
            Id = PortableCategoryIds.EmptyRootOrphans,
            Kind = PortableCategoryKind.EmptyRootOrphans,
            TitleKey = PortableTextKeys.CatEmptyRootOrphansTitle,
            DescriptionKey = PortableTextKeys.CatEmptyRootOrphansDesc,
            CheckedByDefault = false,
            IsVisible = true,
            IsSelectable = true,
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = 0L,
            ItemCount = 2,
            LockedSkippedDuringScan = 0,
            IsSmartCleanSafe = false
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
            CanDisableHibernation = false
        };

    private static SpaceInsightItem CreateHibernationInsight(long sizeBytes) =>
        new()
        {
            Id = "insight-hibernation",
            Kind = SpaceInsightKind.HibernationFile,
            TitleKey = PortableTextKeys.InsightHibernationTitle,
            DescriptionKey = PortableTextKeys.InsightHibernationDesc,
            DisplayName = "hiberfil.sys",
            FolderPath = @"C:\hiberfil.sys",
            SizeBytes = sizeBytes,
            CanOpenFolder = false,
            CanDisableHibernation = true
        };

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

    private sealed record FakeV4ScanPayload(
        IReadOnlyList<PortableCategoryScanItem> Categories,
        IReadOnlyList<SpaceInsightItem>? SpaceInsights = null,
        IReadOnlyList<HealthDiagnosticItem>? HealthDiagnostics = null,
        DevRelocationOpportunity? DevRelocation = null,
        RecycleBinDetailsSnapshot? RecycleBinDetails = null,
        bool IsHibernationEnabled = false,
        long HibernationFileBytes = 0L);

    private sealed class StubElevationLauncher(bool succeeds) : IElevationLauncher
    {
        public bool TryRestartElevated() => succeeds;
    }

    private sealed class MutableConfirmationPrompt(bool nextResult) : IUserConfirmationPrompt
    {
        public bool NextResult { get; set; } = nextResult;

        public int InvocationCount { get; private set; }

        public string? LastTitle { get; private set; }

        public string? LastMessage { get; private set; }

        public bool Confirm(string title, string message)
        {
            InvocationCount++;
            LastTitle = title;
            LastMessage = message;
            return NextResult;
        }
    }

    private sealed class FakeV4PortableCleanupEngine(
        DriveSpaceSnapshot initialDriveSpace,
        string expectedAuditPath,
        bool isElevated) : IPortableCleanupEngine
    {
        private DriveSpaceSnapshot _currentDriveSpace = initialDriveSpace;

        public required FakeV4ScanPayload ScanPayload { get; set; }

        public TaskCompletionSource<bool>? ScanGate { get; set; }

        public TaskCompletionSource<bool>? ScanStartedSignal { get; set; }

        public HibernationDisableResult? NextDisableHibernationResult { get; set; }

        public HibernationDisableResult? NextEnableHibernationResult { get; set; }

        public PortableCategoryAuditEntry? NextEmptyRecycleBinResult { get; set; }

        public bool IsElevated => isElevated;

        public bool IsReadOnlyUsbFallback => false;

        public string TargetDrive => _currentDriveSpace.DriveRoot;

        public string MachineName => "PORTABLE-V4-TEST-PC";

        public int CleanCallCount { get; private set; }

        public int OpenRecycleBinCallCount { get; private set; }

        public int EmptyRecycleBinFullCallCount { get; private set; }

        public int DisableHibernationCallCount { get; private set; }

        public int EnableHibernationCallCount { get; private set; }

        public HashSet<string>? LastCleanedCategoryIds { get; private set; }

        public HashSet<string>? LastCleanedSubItemIds { get; private set; }

        public DriveSpaceSnapshot GetCurrentDriveSpace() => _currentDriveSpace;

        public async Task<PortableScanResult> ScanAsync(
            IProgress<PortableScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ScanStartedSignal?.TrySetResult(true);
            if (ScanGate is not null)
            {
                await ScanGate.Task.WaitAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();

            long totalReclaimable = ScanPayload.Categories
                .Where(item => item.IsVisible)
                .Sum(item => item.ReclaimableBytes);
            long safeDefaultReclaimable = ScanPayload.Categories
                .Where(item => item.IsVisible && item.IsSelectable && item.CheckedByDefault)
                .Sum(item => item.ReclaimableBytes);

            progress?.Report(new PortableScanProgress(
                CompletedCategories: ScanPayload.Categories.Count,
                TotalCategories: ScanPayload.Categories.Count,
                CurrentCategoryTitleKey: PortableTextKeys.CatTempFilesTitle,
                DiscoveredBytesSoFar: totalReclaimable));

            return new PortableScanResult
            {
                ScannedAtUtc = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc),
                MachineName = MachineName,
                TargetDrive = TargetDrive,
                IsElevated = IsElevated,
                IsWindowsUpdateActive = false,
                DriveSpace = _currentDriveSpace,
                Categories = ScanPayload.Categories,
                TotalReclaimableBytes = totalReclaimable,
                SafeDefaultReclaimableBytes = safeDefaultReclaimable,
                SpaceInsights = ScanPayload.SpaceInsights ?? [],
                HealthDiagnostics = ScanPayload.HealthDiagnostics ?? [],
                DevRelocation = ScanPayload.DevRelocation,
                RecycleBinDetails = ScanPayload.RecycleBinDetails,
                IsHibernationEnabled = ScanPayload.IsHibernationEnabled,
                HibernationFileBytes = ScanPayload.HibernationFileBytes
            };
        }

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            ExecuteCleanCore(scanResult, selectedCategoryIds, selectedSubItemIds: null, progress, cancellationToken);

        public Task<PortableCleanResult> CleanAsync(
            PortableScanResult scanResult,
            IReadOnlySet<string> selectedCategoryIds,
            IReadOnlySet<string>? selectedSubItemIds,
            IProgress<PortableCleanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            ExecuteCleanCore(scanResult, selectedCategoryIds, selectedSubItemIds, progress, cancellationToken);

        public bool TryOpenRecycleBin()
        {
            OpenRecycleBinCallCount++;
            return true;
        }

        public Task<PortableCategoryAuditEntry> EmptyRecycleBinFullAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EmptyRecycleBinFullCallCount++;

            PortableCategoryAuditEntry outcome = NextEmptyRecycleBinResult ?? new PortableCategoryAuditEntry
            {
                CategoryId = PortableCategoryIds.RecycleBin,
                Status = PortableCategoryCleanStatus.Failed,
                BytesFreed = 0L,
                DeletedCount = 0,
                LockedSkippedCount = 0,
                GuardrailRejectedCount = 0,
                Details = "Not configured"
            };

            if (outcome.Status is PortableCategoryCleanStatus.Cleaned or PortableCategoryCleanStatus.CleanedWithLockedSkips
                && outcome.BytesFreed > 0)
            {
                _currentDriveSpace = _currentDriveSpace with
                {
                    FreeBytes = _currentDriveSpace.FreeBytes + outcome.BytesFreed
                };
            }

            return Task.FromResult(outcome);
        }

        public Task<HibernationDisableResult> DisableHibernationAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DisableHibernationCallCount++;

            HibernationDisableResult outcome = NextDisableHibernationResult ?? new HibernationDisableResult
            {
                Succeeded = false,
                EstimatedBytesFreed = 0L,
                UpdatedDriveSpace = _currentDriveSpace,
                Details = "Not configured"
            };

            _currentDriveSpace = outcome.UpdatedDriveSpace;
            return Task.FromResult(outcome);
        }

        public Task<HibernationDisableResult> EnableHibernationAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnableHibernationCallCount++;

            HibernationDisableResult outcome = NextEnableHibernationResult ?? new HibernationDisableResult
            {
                Succeeded = false,
                EstimatedBytesFreed = 0L,
                UpdatedDriveSpace = _currentDriveSpace,
                Details = "Not configured"
            };

            _currentDriveSpace = outcome.UpdatedDriveSpace;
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

            CleanCallCount++;
            LastCleanedCategoryIds = selectedCategoryIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            LastCleanedSubItemIds = selectedSubItemIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);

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
                CurrentCategoryTitleKey: PortableTextKeys.CatTempFilesTitle,
                BytesFreedSoFar: bytesFreed));

            PortableCleanAuditReport auditReport = new()
            {
                SchemaVersion = 1,
                CleanedAtUtc = new DateTime(2026, 12, 13, 10, 5, 0, DateTimeKind.Utc),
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
            Path.Combine(AppContext.BaseDirectory, ".portable-v4-ui-test-sandboxes"));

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
            CreateSubPath(Path.Combine("C-Clean-Data", "logs", "audit-v4-20261213.json"));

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
