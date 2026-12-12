using Cclean.Config;
using Cclean.Drift;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Scanning;
using Cclean.Storage;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class ScanDriftAndWslTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DriftAnalyze_EmptyDirExplosionAndUncoveredByteGrowth_SeparatesCoverageAndSuppressesPassThroughParents()
    {
        using IsolatedSandbox sandbox = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig();
        SnapshotStore store = new(sandbox.DatabasePath);

        string rootPath = sandbox.RootPath;
        string coveredParent = sandbox.LocalAppDataPath;
        string coveredTemp = sandbox.TempPath;
        string uncoveredParent = Path.Combine(sandbox.RootPath, "Workspaces");
        string uncoveredLeaf = Path.Combine(uncoveredParent, "MysteryCache");

        const long fiftyMegabytes = 50L * 1024 * 1024;

        store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-7).UtcDateTime, rootPath, totalBytes: 1_000, totalFiles: 10, totalDirs: 20),
            [
                new FolderStatRecord(rootPath, Depth: 0, SizeBytes: 1_000, FileCount: 10, DirCount: 20),
                new FolderStatRecord(coveredParent, Depth: 1, SizeBytes: 500, FileCount: 5, DirCount: 10),
                new FolderStatRecord(coveredTemp, Depth: 2, SizeBytes: 500, FileCount: 5, DirCount: 10),
                new FolderStatRecord(uncoveredParent, Depth: 1, SizeBytes: 500, FileCount: 5, DirCount: 10),
                new FolderStatRecord(uncoveredLeaf, Depth: 2, SizeBytes: 500, FileCount: 5, DirCount: 10)
            ]);

        store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.UtcDateTime, rootPath, totalBytes: 1_000 + fiftyMegabytes, totalFiles: 510, totalDirs: 2_420),
            [
                new FolderStatRecord(rootPath, Depth: 0, SizeBytes: 1_000 + fiftyMegabytes, FileCount: 510, DirCount: 2_420),
                new FolderStatRecord(coveredParent, Depth: 1, SizeBytes: 500, FileCount: 5, DirCount: 2_410),
                new FolderStatRecord(coveredTemp, Depth: 2, SizeBytes: 500, FileCount: 5, DirCount: 2_410),
                new FolderStatRecord(uncoveredParent, Depth: 1, SizeBytes: 500 + fiftyMegabytes, FileCount: 505, DirCount: 10),
                new FolderStatRecord(uncoveredLeaf, Depth: 2, SizeBytes: 500 + fiftyMegabytes, FileCount: 505, DirCount: 10)
            ]);

        DriftAnalyzer analyzer = new();
        DriftReport report = analyzer.Analyze(store, config);
        string markdown = analyzer.FormatMarkdown(report);

        Assert.False(report.IsSingleSnapshotSummary);
        Assert.Equal(fiftyMegabytes, report.TotalDeltaBytes);
        Assert.Equal(500, report.TotalDeltaFiles);
        Assert.Equal(2_400, report.TotalDeltaDirs);

        FolderDeltaEntry uncoveredBytesEntry = Assert.Single(report.UncoveredByBytes);
        Assert.Equal(uncoveredLeaf, uncoveredBytesEntry.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(fiftyMegabytes, uncoveredBytesEntry.DeltaBytes);
        Assert.False(uncoveredBytesEntry.IsCovered);

        FolderDeltaEntry uncoveredCountEntry = Assert.Single(report.UncoveredByCount);
        Assert.Equal(uncoveredLeaf, uncoveredCountEntry.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(500, uncoveredCountEntry.DeltaFiles);

        FolderDeltaEntry coveredEntry = Assert.Single(report.CoveredDeltas);
        Assert.Equal(coveredTemp, coveredEntry.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, coveredEntry.DeltaBytes);
        Assert.Equal(2_400, coveredEntry.DeltaDirs);
        Assert.True(coveredEntry.IsCovered);

        // Pass-through parents explaining >=90% via a single child must not echo in any section.
        Assert.DoesNotContain(report.UncoveredByBytes, entry =>
            string.Equals(entry.Path, uncoveredParent, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.UncoveredByCount, entry =>
            string.Equals(entry.Path, uncoveredParent, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.CoveredDeltas, entry =>
            string.Equals(entry.Path, coveredParent, StringComparison.OrdinalIgnoreCase));

        Assert.Contains("## Uncovered / Unknown Growth (Bytes)", markdown);
        Assert.Contains("## Uncovered / Unknown Growth (Files + Dirs)", markdown);
        Assert.Contains("## Covered by Rules", markdown);
        Assert.Contains($"+{DriftAnalyzer.FormatBytes(fiftyMegabytes)}", markdown);
        Assert.Contains($"+{2_400:N0} dirs", markdown);
        Assert.Contains($"+{500:N0} files", markdown);
        Assert.Contains($"`{coveredTemp}`", markdown);
        Assert.Contains($"`{uncoveredLeaf}`", markdown);
        Assert.DoesNotContain($"`{uncoveredParent}`", markdown);
        Assert.DoesNotContain($"`{coveredParent}`", markdown);
    }

    [Theory]
    [InlineData(null, 2L)]
    [InlineData("id:1", 1L)]
    [InlineData("#1", 1L)]
    [InlineData("7d", 1L)]
    [InlineData("1", 1L)]
    [InlineData("2", 2L)]
    [InlineData("7", 1L)]
    public void DriftAnalyze_BaselineSinceSelectors_SelectExpectedBaselineSnapshot(
        string? sinceExpression,
        long expectedBaselineId)
    {
        using IsolatedSandbox sandbox = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig();
        SnapshotStore store = new(sandbox.DatabasePath);
        string trackedFolder = Path.Combine(sandbox.RootPath, "Tracked");

        long id1 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-10).UtcDateTime, sandbox.RootPath, 1_000, 1, 1),
            [new FolderStatRecord(trackedFolder, Depth: 1, SizeBytes: 1_000, FileCount: 1, DirCount: 1)]);
        long id2 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-3).UtcDateTime, sandbox.RootPath, 2_000, 2, 1),
            [new FolderStatRecord(trackedFolder, Depth: 1, SizeBytes: 2_000, FileCount: 2, DirCount: 1)]);
        long id3 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.UtcDateTime, sandbox.RootPath, 5_000, 5, 1),
            [new FolderStatRecord(trackedFolder, Depth: 1, SizeBytes: 5_000, FileCount: 5, DirCount: 1)]);

        Assert.Equal(1L, id1);
        Assert.Equal(2L, id2);
        Assert.Equal(3L, id3);

        DriftAnalyzer analyzer = new();
        DriftReport report = analyzer.Analyze(store, config, sinceExpression);

        Assert.NotNull(report.BaselineSnapshot);
        Assert.Equal(3L, report.LatestSnapshot.Id);
        Assert.Equal(expectedBaselineId, report.BaselineSnapshot.Id);
    }

    [Fact]
    public void WizTreeCsvImport_PreambleQuotedCommaAndArabicUnicodeFolders_PersistsAndDriftsAccurately()
    {
        using IsolatedSandbox sandbox = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig();
        SnapshotStore store = new(sandbox.DatabasePath);

        string root = sandbox.RootPath;
        string commaFolder = Path.Combine(root, "Projects, Archive");
        string arabicFolder = Path.Combine(root, "00_عربي");
        string regularFile = Path.Combine(root, "readme.txt");

        string baselineCsvPath = sandbox.CreateFile(
            Path.Combine(sandbox.StatePath, "wiztree-baseline.csv"),
            $"""
            Generated by WizTree v4.20 on 2026-06-01
            File Name,Size,Allocated,Modified,Attributes,Files,Folders
            "{root}\",3000000,3000000,2026/06/01 10:00:00,16,30,4
            "{commaFolder}\",1000000,1000000,2026/06/01 10:00:00,16,10,1
            "{arabicFolder}\",2000000,2000000,2026/06/01 10:00:00,16,20,2
            "{regularFile}",512,4096,2026/06/01 10:00:00,32,0,0
            """);

        string latestCsvPath = sandbox.CreateFile(
            Path.Combine(sandbox.StatePath, "wiztree-latest.csv"),
            $"""
            Generated by WizTree v4.20 on 2026-06-15
            File Name,Size,Allocated,Modified,Attributes,Files,Folders
            "{root}\",15000000,15000000,2026/06/15 10:00:00,16,120,10
            "{commaFolder}\",3000000,3000000,2026/06/15 10:00:00,16,30,3
            "{arabicFolder}\",12000000,12000000,2026/06/15 10:00:00,16,90,6
            "{regularFile}",512,4096,2026/06/15 10:00:00,32,0,0
            """);

        WizTreeImportRequest importRequest = new(root, MaxDepth: 4, config.KnownScanRoots, "TESTHOST");
        ScanOutcome baselineScan = new WizTreeCsvImporter(new FixedTimeProvider(FixedNowUtc.AddDays(-14)))
            .ImportFromFile(baselineCsvPath, importRequest);
        ScanOutcome latestScan = new WizTreeCsvImporter(new FixedTimeProvider(FixedNowUtc))
            .ImportFromFile(latestCsvPath, importRequest);

        long baselineId = store.SaveSnapshot(baselineScan.Metadata, baselineScan.Entries);
        long latestId = store.SaveSnapshot(latestScan.Metadata, latestScan.Entries);

        SnapshotRecord? savedBaseline = store.GetSnapshotById(baselineId);
        Assert.NotNull(savedBaseline);
        Assert.Equal(WizTreeCsvImporter.WizTreeSource, savedBaseline.Source);

        IReadOnlyList<FolderStatRecord> savedEntries = store.GetFolderEntries(latestId);
        Assert.Contains(savedEntries, entry =>
            string.Equals(entry.Path, commaFolder, StringComparison.OrdinalIgnoreCase)
            && entry.SizeBytes == 3_000_000
            && entry.FileCount == 30
            && entry.DirCount == 3);
        Assert.Contains(savedEntries, entry =>
            string.Equals(entry.Path, arabicFolder, StringComparison.OrdinalIgnoreCase)
            && entry.SizeBytes == 12_000_000
            && entry.FileCount == 90
            && entry.DirCount == 6);
        Assert.DoesNotContain(savedEntries, entry =>
            string.Equals(entry.Path, regularFile, StringComparison.OrdinalIgnoreCase));

        DriftReport drift = new DriftAnalyzer().Analyze(store, config);
        Assert.Equal(12_000_000, drift.TotalDeltaBytes);
        Assert.Contains(drift.UncoveredByBytes, entry =>
            string.Equals(entry.Path, arabicFolder, StringComparison.OrdinalIgnoreCase)
            && entry.DeltaBytes == 10_000_000);
        Assert.Contains(drift.UncoveredByBytes, entry =>
            string.Equals(entry.Path, commaFolder, StringComparison.OrdinalIgnoreCase)
            && entry.DeltaBytes == 2_000_000);
    }

    [Fact]
    public void PlanDev_ActiveProcessesBlockDependentCommandsAndIdleEnvironmentMarksAllReady()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);
        FixedTimeProvider timeProvider = new(FixedNowUtc);

        StubProcessInspector busyInspector = new("dotnet", "node");
        CleanupPlan blockedPlan = new PlanGenerator(
            fileSystem,
            busyInspector,
            new WslAdvisor(fileSystem, busyInspector),
            timeProvider).Generate(config, PlanTier.Dev);

        Assert.Equal(4, blockedPlan.ToolCommandItems.Count);
        Assert.All(blockedPlan.ToolCommandItems, item => Assert.Equal(ToolCommandStatus.Blocked, item.Status));

        ToolCommandItem nuget = Assert.Single(blockedPlan.ToolCommandItems, item => item.RuleId == "nuget-http-cache");
        Assert.Equal(["dotnet"], nuget.BlockingProcesses);

        ToolCommandItem npm = Assert.Single(blockedPlan.ToolCommandItems, item => item.RuleId == "npm-cache-verify");
        Assert.Equal(["node"], npm.BlockingProcesses);

        ToolCommandItem pnpm = Assert.Single(blockedPlan.ToolCommandItems, item => item.RuleId == "pnpm-store-prune");
        Assert.Equal(["node"], pnpm.BlockingProcesses);

        ToolCommandItem docker = Assert.Single(blockedPlan.ToolCommandItems, item => item.RuleId == "docker-builder-prune");
        Assert.Equal(["dotnet", "node"], docker.BlockingProcesses);

        StubProcessInspector idleInspector = new();
        CleanupPlan readyPlan = new PlanGenerator(
            fileSystem,
            idleInspector,
            new WslAdvisor(fileSystem, idleInspector),
            timeProvider).Generate(config, PlanTier.Dev);

        Assert.Equal(4, readyPlan.ToolCommandItems.Count);
        Assert.All(readyPlan.ToolCommandItems, item =>
        {
            Assert.Equal(ToolCommandStatus.Ready, item.Status);
            Assert.Empty(item.BlockingProcesses);
        });

        StubToolCommandRunner commandRunner = new();
        PlanExecutor liveBlockedExecutor = new(fileSystem, busyInspector, commandRunner, timeProvider);
        ApplyAuditReport liveBlockedReport = liveBlockedExecutor.Execute(
            readyPlan,
            config,
            Path.Combine(sandbox.StatePath, "dev-plan.json"));

        Assert.False(liveBlockedReport.HasHardRejections);
        Assert.Equal(0, liveBlockedReport.CommandsExecutedCount);
        Assert.All(liveBlockedReport.ToolCommandOutcomes, outcome =>
            Assert.Equal(AuditActionStatus.SkippedBlockedByProcess, outcome.Status));
        Assert.Empty(commandRunner.Invocations);
    }

    [Fact]
    public void PlanAndExecuteWsl_MirroredNetworkingAndActiveProcesses_EmitsManualGatedWarningsAndMutatesNothing()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);
        FixedTimeProvider timeProvider = new(FixedNowUtc);

        string wslConfigPath = sandbox.CreateFile(
            Path.Combine(sandbox.UserProfilePath, ".wslconfig"),
            """
            [wsl2]
            networkingMode=mirrored
            dnsTunneling=true
            """);
        string vhdxPath = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Docker", "wsl", "disk", "docker_data.vhdx"),
            byteCount: 4096);

        StubProcessInspector processInspector = new("vmmemWSL", "Docker Desktop");
        WslAdvisor wslAdvisor = new(fileSystem, processInspector);
        PlanGenerator generator = new(fileSystem, processInspector, wslAdvisor, timeProvider);

        CleanupPlan wslPlan = generator.Generate(config, PlanTier.Wsl);

        Assert.Equal(PlanTier.Wsl, wslPlan.Tier);
        Assert.Empty(wslPlan.AgeDeleteItems);
        Assert.Empty(wslPlan.ToolCommandItems);
        Assert.NotEmpty(wslPlan.WslManualSteps);
        Assert.All(wslPlan.WslManualSteps, step => Assert.Equal(WslAdvisor.ManualGatedMode, step.Mode));

        List<string> allWarnings = wslPlan.WslManualSteps.SelectMany(step => step.Warnings).ToList();
        Assert.Contains(allWarnings, warning => warning.Contains("networkingMode=mirrored", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allWarnings, warning => warning.Contains("dnsTunneling=true", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allWarnings, warning => warning.Contains("vmmemWSL", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allWarnings, warning => warning.Contains("Docker Desktop", StringComparison.OrdinalIgnoreCase));

        WslManualStep vhdxStep = Assert.Single(wslPlan.WslManualSteps, step => step.StepId == "vhdx-manual-compaction");
        Assert.Equal(4096, vhdxStep.EstimatedBytes);

        StubToolCommandRunner commandRunner = new();
        PlanExecutor executor = new(fileSystem, processInspector, commandRunner, timeProvider);
        ApplyAuditReport report = executor.Execute(wslPlan, config, Path.Combine(sandbox.StatePath, "wsl-plan.json"));

        Assert.False(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(0, report.CommandsExecutedCount);
        Assert.Equal(wslPlan.WslManualSteps.Count, report.WslManualStepsSkippedCount);
        Assert.Empty(commandRunner.Invocations);
        Assert.True(File.Exists(wslConfigPath));
        Assert.True(File.Exists(vhdxPath));
    }

    [Fact]
    public void WslAdvisor_RedirectedDockerDiskJunction_SkipsVhdxFromEstimateAndGuidance()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        string victimVhdxPath = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.VictimPath, "docker_data.vhdx"),
            byteCount: 8192);
        string dockerDiskJunction = sandbox.CreateJunction(
            Path.Combine(sandbox.LocalAppDataPath, "Docker", "wsl", "disk"),
            sandbox.VictimPath);

        Assert.True(File.Exists(Path.Combine(dockerDiskJunction, "docker_data.vhdx")));

        WslAdvisor advisor = new(fileSystem, new StubProcessInspector());
        IReadOnlyList<WslManualStep> steps = advisor.BuildManualSteps(config);

        WslManualStep vhdxStep = Assert.Single(steps, step => step.StepId == "vhdx-manual-compaction");
        Assert.Null(vhdxStep.EstimatedBytes);
        Assert.DoesNotContain("docker_data.vhdx", vhdxStep.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(sandbox.VictimPath, vhdxStep.Guidance, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(victimVhdxPath));
        Assert.Equal(8192, new FileInfo(victimVhdxPath).Length);
    }

    [Fact]
    public void ParseWslConfigContent_Utf8BomQuotedValuesAndTrailingOtherSection_PreservesWsl2Settings()
    {
        const string configPath = @"E:\synthetic\.wslconfig";
        const string rawContent =
            "\uFEFF[wsl2]\nnetworkingMode=\"mirrored\"\ndnsTunneling=\"true\"\n[other]\nnetworkingMode=nat\ndnsTunneling=false\n";

        WslConfigInspection inspection = WslAdvisor.ParseWslConfigContent(configPath, rawContent);

        Assert.True(inspection.ConfigExists);
        Assert.Equal(configPath, inspection.ConfigPath);
        Assert.Equal("mirrored", inspection.NetworkingMode);
        Assert.True(inspection.DnsTunnelingEnabled);
    }

    [Fact]
    public void DriftAnalyze_MixedRootSnapshotsAndExtremeSinceLookback_FiltersToMatchingRootWithoutOverflow()
    {
        using IsolatedSandbox sandbox = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig();
        SnapshotStore store = new(sandbox.DatabasePath);

        string fullRoot = sandbox.RootPath;
        string subRoot = sandbox.LocalAppDataPath;
        string fullRootFolder = Path.Combine(fullRoot, "Workspaces");
        string subRootFolder = Path.Combine(subRoot, "AppCache");

        long fullSnapshot1 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-10).UtcDateTime, fullRoot, totalBytes: 100_000, totalFiles: 100, totalDirs: 10),
            [
                new FolderStatRecord(fullRoot, Depth: 0, SizeBytes: 100_000, FileCount: 100, DirCount: 10),
                new FolderStatRecord(fullRootFolder, Depth: 1, SizeBytes: 100_000, FileCount: 100, DirCount: 10)
            ]);
        long subSnapshot1 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-5).UtcDateTime, subRoot, totalBytes: 2_000, totalFiles: 2, totalDirs: 1),
            [
                new FolderStatRecord(subRoot, Depth: 0, SizeBytes: 2_000, FileCount: 2, DirCount: 1),
                new FolderStatRecord(subRootFolder, Depth: 1, SizeBytes: 2_000, FileCount: 2, DirCount: 1)
            ]);

        DriftAnalyzer analyzer = new();
        DriftReport singleSubrootReport = analyzer.Analyze(store, config);

        Assert.True(singleSubrootReport.IsSingleSnapshotSummary);
        Assert.Equal(subSnapshot1, singleSubrootReport.LatestSnapshot.Id);
        Assert.Null(singleSubrootReport.BaselineSnapshot);
        Assert.NotEqual(fullSnapshot1, singleSubrootReport.LatestSnapshot.Id);

        long fullSnapshot2 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.AddDays(-2).UtcDateTime, fullRoot, totalBytes: 250_000, totalFiles: 250, totalDirs: 25),
            [
                new FolderStatRecord(fullRoot, Depth: 0, SizeBytes: 250_000, FileCount: 250, DirCount: 25),
                new FolderStatRecord(fullRootFolder, Depth: 1, SizeBytes: 250_000, FileCount: 250, DirCount: 25)
            ]);
        long subSnapshot2 = store.SaveSnapshot(
            CreateMetadata(FixedNowUtc.UtcDateTime, subRoot, totalBytes: 7_000, totalFiles: 7, totalDirs: 1),
            [
                new FolderStatRecord(subRoot, Depth: 0, SizeBytes: 7_000, FileCount: 7, DirCount: 1),
                new FolderStatRecord(subRootFolder, Depth: 1, SizeBytes: 7_000, FileCount: 7, DirCount: 1)
            ]);

        DriftReport defaultReport = analyzer.Analyze(store, config);

        Assert.False(defaultReport.IsSingleSnapshotSummary);
        Assert.NotNull(defaultReport.BaselineSnapshot);
        Assert.Equal(subSnapshot2, defaultReport.LatestSnapshot.Id);
        Assert.Equal(subSnapshot1, defaultReport.BaselineSnapshot.Id);
        Assert.NotEqual(fullSnapshot2, defaultReport.BaselineSnapshot.Id);
        Assert.Equal(5_000, defaultReport.TotalDeltaBytes);

        DriftReport extremeSinceReport = analyzer.Analyze(store, config, "99999999d");

        Assert.False(extremeSinceReport.IsSingleSnapshotSummary);
        Assert.NotNull(extremeSinceReport.BaselineSnapshot);
        Assert.Equal(subSnapshot2, extremeSinceReport.LatestSnapshot.Id);
        Assert.Equal(subSnapshot1, extremeSinceReport.BaselineSnapshot.Id);
        Assert.Equal(5_000, extremeSinceReport.TotalDeltaBytes);
    }

    private static SnapshotMetadata CreateMetadata(
        DateTime capturedAtUtc,
        string rootPath,
        long totalBytes,
        long totalFiles,
        long totalDirs) =>
        new()
        {
            CapturedAtUtc = capturedAtUtc,
            MachineName = "TESTHOST",
            RootPath = rootPath,
            Source = FilesystemScanner.NativeScanSource,
            MaxDepth = 4,
            TotalBytes = totalBytes,
            TotalFiles = totalFiles,
            TotalDirs = totalDirs,
            SkippedReparseCount = 0,
            SkippedCloudCount = 0,
            InaccessibleCount = 0
        };
}
