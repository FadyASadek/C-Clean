using System.Collections.Concurrent;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class SpaceInspectorAndDoctorTests
{
    private const long SmallInsightThresholdBytes = 1024L;

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Fact]
    public void SmartSpaceInspector_AllInsightKinds_ReportsSortedInsightsWithoutDeletingAnyFiles()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");

        Dictionary<string, string> createdFiles = [];

        string RegisterPayload(string path, char marker, int byteCount)
        {
            string payload = new(marker, byteCount);
            string fullPath = sandbox.CreateFile(path, payload, StaleTimestampUtc);
            createdFiles[fullPath] = payload;
            return fullPath;
        }

        RegisterPayload(Path.Combine(roamingAppData, "Telegram Desktop", "tdata", "media.bin"), 'T', 50_000);
        RegisterPayload(
            Path.Combine(
                sandbox.LocalAppDataPath,
                "Packages",
                "5319275A.WhatsAppDesktop_cv1g1gvanyjgm",
                "LocalState",
                "video.mp4"),
            'W',
            45_000);
        RegisterPayload(Path.Combine(sandbox.UserProfilePath, "Downloads", "big-installer.iso"), 'I', 20_000);
        RegisterPayload(Path.Combine(sandbox.UserProfilePath, "Downloads", "movie.mkv"), 'M', 12_000);
        RegisterPayload(Path.Combine(sandbox.UserProfilePath, "Downloads", "archive.zip"), 'Z', 8_000);
        RegisterPayload(Path.Combine(sandbox.UserProfilePath, "Desktop", "raw-footage.mov"), 'D', 35_000);
        RegisterPayload(
            Path.Combine(roamingAppData, "Apple Computer", "MobileSync", "Backup", "device1", "backup.bin"),
            'A',
            30_000);
        string hiberfilPath = RegisterPayload(Path.Combine(sandbox.RootPath, "hiberfil.sys"), 'H', 25_000);
        RegisterPayload(
            Path.Combine(sandbox.LocalAppDataPath, "Docker", "wsl", "disk", "docker_data.vhdx"),
            'V',
            20_500);
        RegisterPayload(Path.Combine(sandbox.LocalAppDataPath, "Claude-Data", "state.bin"), 'C', 15_000);
        RegisterPayload(Path.Combine(sandbox.UserProfilePath, ".gemini", "cache.bin"), 'G', 10_000);
        RegisterPayload(Path.Combine(sandbox.RootPath, "Program Files", "HugeGameStudio", "assets.pak"), 'P', 5_000);

        SmartSpaceInspector inspector = new(boundary, environment, SmallInsightThresholdBytes);
        IReadOnlyList<SpaceInsightItem> insights = inspector.Inspect(sandbox.DriveRoot);

        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.Equal(10, insights.Count);
        long[] expectedSizes = [50_000L, 45_000L, 40_000L, 35_000L, 30_000L, 25_000L, 20_500L, 15_000L, 10_000L, 5_000L];
        Assert.Equal<long>(expectedSizes, insights.Select(item => item.SizeBytes));

        SpaceInsightKind[] expectedKinds =
        [
            SpaceInsightKind.TelegramMedia,
            SpaceInsightKind.WhatsAppMedia,
            SpaceInsightKind.DownloadsLarge,
            SpaceInsightKind.DesktopLarge,
            SpaceInsightKind.AppleMobileBackup,
            SpaceInsightKind.HibernationFile,
            SpaceInsightKind.DockerWslVhdx,
            SpaceInsightKind.AiWorkspaceState,
            SpaceInsightKind.LargeAppDataOrProgramFiles
        ];
        foreach (SpaceInsightKind kind in expectedKinds)
        {
            Assert.Contains(insights, item => item.Kind == kind);
        }

        IReadOnlyList<SpaceInsightItem> aiInsights = insights
            .Where(item => item.Kind == SpaceInsightKind.AiWorkspaceState)
            .ToList();
        Assert.Equal(2, aiInsights.Count);
        Assert.Contains(aiInsights, item => item.Id == "ai-workspace-claude-data");
        Assert.Contains(aiInsights, item => item.Id == "ai-workspace-gemini");

        SpaceInsightItem downloads = Assert.Single(insights, item => item.Kind == SpaceInsightKind.DownloadsLarge);
        Assert.Equal(3, downloads.TopSubItems.Count);
        Assert.StartsWith("big-installer.iso (", downloads.TopSubItems[0], StringComparison.Ordinal);
        Assert.StartsWith("movie.mkv (", downloads.TopSubItems[1], StringComparison.Ordinal);
        Assert.StartsWith("archive.zip (", downloads.TopSubItems[2], StringComparison.Ordinal);

        SpaceInsightItem desktop = Assert.Single(insights, item => item.Kind == SpaceInsightKind.DesktopLarge);
        string desktopTopItem = Assert.Single(desktop.TopSubItems);
        Assert.StartsWith("raw-footage.mov (", desktopTopItem, StringComparison.Ordinal);

        SpaceInsightItem hiberfil = Assert.Single(insights, item => item.Kind == SpaceInsightKind.HibernationFile);
        Assert.True(hiberfil.CanDisableHibernation);
        Assert.False(hiberfil.CanOpenFolder);
        Assert.Equal(hiberfilPath, hiberfil.FolderPath, StringComparer.OrdinalIgnoreCase);

        Assert.All(
            insights.Where(item => item.Kind != SpaceInsightKind.HibernationFile),
            item =>
            {
                Assert.False(item.CanDisableHibernation);
                Assert.True(item.CanOpenFolder);
            });

        AssertFilesIdentical(createdFiles);
    }

    [Fact]
    public void SmartSpaceInspector_JunctionedDockerVhdx_SkipsReparsePointAndReportsOnlyRealVhdx()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);

        string externalDockerDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "external-docker-store"));
        string externalVhdxPayload = new('J', 16_384);
        string externalVhdxPath = sandbox.CreateFile(
            Path.Combine(externalDockerDir, "docker_data.vhdx"),
            externalVhdxPayload,
            StaleTimestampUtc);

        string junctionDiskPath = Path.Combine(sandbox.LocalAppDataPath, "Docker", "wsl", "disk");
        sandbox.CreateJunction(junctionDiskPath, externalDockerDir);

        string realVhdxPath = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Docker", "wsl", "data", "ext4.vhdx"),
            4_096,
            StaleTimestampUtc);

        SmartSpaceInspector inspector = new(boundary, environment, SmallInsightThresholdBytes);
        IReadOnlyList<SpaceInsightItem> insights = inspector.Inspect(sandbox.DriveRoot);

        SpaceInsightItem detected = Assert.Single(insights);
        Assert.Equal("docker-wsl-data", detected.Id);
        Assert.Equal(SpaceInsightKind.DockerWslVhdx, detected.Kind);
        Assert.Equal(4_096L, detected.SizeBytes);
        Assert.Equal(Path.GetDirectoryName(realVhdxPath)!, detected.FolderPath, StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain(insights, item => item.Id == "docker-wsl-disk");
        Assert.DoesNotContain(
            insights,
            item => item.FolderPath.Contains("external-docker-store", StringComparison.OrdinalIgnoreCase)
                || item.FolderPath.Contains(@"wsl\disk", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.True(File.Exists(externalVhdxPath));
        Assert.Equal(externalVhdxPayload, File.ReadAllText(externalVhdxPath));
    }

    [Theory]
    [InlineData(@"C:\Users\Guest\AppData\Roaming\Apple Computer\MobileSync\Backup\device1\Manifest.db", true)]
    [InlineData(@"C:\Users\Guest\AppData\Roaming\Apple Computer\MobileSync.\Backup \device1\Manifest.db", true)]
    [InlineData(@"C:\Users\Guest\AppData\Local\CapCut\User Data\Projects\MyEdit\draft_content.json", true)]
    [InlineData(@"C:\Users\Guest\AppData\Local\CapCut.\User Data\Projects \MyEdit\draft_content.json", true)]
    [InlineData(@"C:\Users\Guest\AppData\Local\CapCut\User Data\Projects\com.lveditor.draft\draft.json", true)]
    [InlineData(@"C:\Users\Guest\AppData\Local\CustomDir\com.lveditor.draft.\draft.json", true)]
    [InlineData(@"C:\Users\Guest\AppData\Local\CapCut\User Data\Cache\clip.bin", false)]
    [InlineData(@"C:\Users\Guest\AppData\Roaming\Apple Computer\iTunes\iPhone Software Updates\ios.ipsw", false)]
    public void HardProtectedPaths_V3RedLinesAndAllowedCaches_EnforcesImmutableProtectionEvenWithWin32Tricks(
        string candidatePath,
        bool expectedProtected)
    {
        SafetyPolicy policy = new(
            @"C:\",
            [
                @"C:\Users\Guest\AppData\Local\CapCut\User Data\Cache",
                @"C:\Users\Guest\AppData\Local\CapCut\User Data\Projects",
                @"C:\Users\Guest\AppData\Roaming\Apple Computer\iTunes\iPhone Software Updates",
                @"C:\Users\Guest\AppData\Roaming\Apple Computer\MobileSync\Backup"
            ]);

        bool actualProtected = HardProtectedPaths.IsHardProtected(candidatePath, policy);

        Assert.Equal(expectedProtected, actualProtected);
    }

    [Fact]
    public void PlanExecutor_HandCraftedPlanTargetingMobileSyncBackupAndCapCutProjects_HardRejectsBothAndPreservesFiles()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");

        string mobileSyncFile = sandbox.CreateFile(
            Path.Combine(roamingAppData, "Apple Computer", "MobileSync", "Backup", "file.bin"),
            "IPHONE-BACKUP-PAYLOAD",
            StaleTimestampUtc);
        string capCutProjectFile = sandbox.CreateFile(
            Path.Combine(sandbox.LocalAppDataPath, "CapCut", "User Data", "Projects", "proj.json"),
            """{"project":"important-edit"}""",
            StaleTimestampUtc);

        FileInfo mobileSyncInfo = new(mobileSyncFile);
        FileInfo capCutProjectInfo = new(capCutProjectFile);

        ResolvedConfig maliciousConfig = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            TargetDrive = sandbox.DriveRoot,
            ScanDepth = 4,
            Machine = new ResolvedMachineProfile("GUEST-PC", "MaliciousRedLineTest", sandbox.DevCachePath),
            DefaultDatabasePath = sandbox.DatabasePath,
            UserProfilePath = sandbox.UserProfilePath,
            LocalAppDataPath = sandbox.LocalAppDataPath,
            KnownScanRoots = [],
            ActiveDevProcesses = [],
            AgeDeleteRules =
            [
                new ResolvedAgeDeleteRule
                {
                    Id = "malicious-mobilesync-backup",
                    Tier = RuleTier.Safe,
                    ResolvedRoot = Path.GetDirectoryName(mobileSyncFile)!,
                    TargetKind = TargetEntryKind.File,
                    EmptyOnly = false,
                    GlobPatterns = [],
                    MinAgeHours = 0
                },
                new ResolvedAgeDeleteRule
                {
                    Id = "malicious-capcut-projects",
                    Tier = RuleTier.Safe,
                    ResolvedRoot = Path.GetDirectoryName(capCutProjectFile)!,
                    TargetKind = TargetEntryKind.File,
                    EmptyOnly = false,
                    GlobPatterns = [],
                    MinAgeHours = 0
                }
            ],
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

        CleanupPlan handCraftedPlan = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = maliciousConfig.Machine.MachineName,
            ProfileName = maliciousConfig.Machine.ProfileName,
            DevCacheRoot = maliciousConfig.Machine.DevCacheRoot,
            TargetDrive = maliciousConfig.TargetDrive,
            Tier = PlanTier.Safe,
            AgeDeleteItems =
            [
                new AgeDeleteItem
                {
                    RuleId = "malicious-mobilesync-backup",
                    Path = mobileSyncFile,
                    EntryKind = TargetEntryKind.File,
                    SizeBytes = mobileSyncInfo.Length,
                    FileCount = 1,
                    LastWriteTimeUtc = mobileSyncInfo.LastWriteTimeUtc,
                    MaxDescendantWriteTimeUtc = mobileSyncInfo.LastWriteTimeUtc,
                    NestedReparsePointsVerified = 0
                },
                new AgeDeleteItem
                {
                    RuleId = "malicious-capcut-projects",
                    Path = capCutProjectFile,
                    EntryKind = TargetEntryKind.File,
                    SizeBytes = capCutProjectInfo.Length,
                    FileCount = 1,
                    LastWriteTimeUtc = capCutProjectInfo.LastWriteTimeUtc,
                    MaxDescendantWriteTimeUtc = capCutProjectInfo.LastWriteTimeUtc,
                    NestedReparsePointsVerified = 0
                }
            ],
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

        PlanExecutor executor = new(
            boundary,
            new StubProcessInspector(),
            new StubToolCommandRunner(),
            new FixedTimeProvider(FixedNowUtc));

        ApplyAuditReport report = executor.Execute(
            handCraftedPlan,
            maliciousConfig,
            Path.Combine(sandbox.StatePath, "crafted-v3-redlines.plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(2, report.RejectedCount);
        Assert.Equal(2, report.AgeDeleteOutcomes.Count);
        Assert.All(
            report.AgeDeleteOutcomes,
            outcome => Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status));
        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.True(File.Exists(mobileSyncFile));
        Assert.Equal("IPHONE-BACKUP-PAYLOAD", File.ReadAllText(mobileSyncFile));
        Assert.True(File.Exists(capCutProjectFile));
        Assert.Equal("""{"project":"important-edit"}""", File.ReadAllText(capCutProjectFile));
    }

    [Fact]
    public void RootCauseDoctor_VsInstallerUnpackedNewerThanInstalled_EmitsVersionSkewWarning()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        string programFilesX86 = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Program Files (x86)"));
        environment.EnvironmentVariables["ProgramFiles(x86)"] = programFilesX86;

        string unpackedExe = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.TempPath, "abc12345.tmp", "vs_installer.exe"),
            4_096,
            StaleTimestampUtc);
        string installedSetupExe = sandbox.CreateFileWithSize(
            Path.Combine(programFilesX86, "Microsoft Visual Studio", "Installer", "setup.exe"),
            2_048,
            StaleTimestampUtc);

        StubPortableActionRunner dockerUnavailableRunner = CreateDockerUnavailableRunner();
        StubFileVersionInspector matchingVersions = new(
            boundary,
            new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase)
            {
                [unpackedExe] = new(3, 12, 0, 0),
                [installedSetupExe] = new(3, 12, 0, 0)
            });

        RootCauseDoctor doctorWithoutSkew = new(boundary, environment, matchingVersions, dockerUnavailableRunner);
        Assert.Empty(doctorWithoutSkew.Diagnose(sandbox.DriveRoot));

        StubFileVersionInspector skewedVersions = new(
            boundary,
            new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase)
            {
                [unpackedExe] = new(3, 12, 0, 0),
                [installedSetupExe] = new(3, 8, 0, 0)
            });

        RootCauseDoctor doctorWithSkew = new(boundary, environment, skewedVersions, dockerUnavailableRunner);
        IReadOnlyList<HealthDiagnosticItem> diagnostics = doctorWithSkew.Diagnose(sandbox.DriveRoot);

        HealthDiagnosticItem leak = Assert.Single(diagnostics);
        Assert.Equal("vs-installer-leak", leak.Id);
        Assert.Equal(DiagnosticSeverity.Warning, leak.Severity);
        Assert.Equal(PortableTextKeys.DoctorVsLeakTitle, leak.TitleKey);
        Assert.Equal(PortableTextKeys.DoctorVsLeakSummaryFormat, leak.SummaryKey);
        Assert.Equal(PortableTextKeys.DoctorVsLeakRecommendation, leak.RecommendationKey);
        Assert.Equal(2, leak.FormatArgs.Count);
        Assert.Equal("1", leak.FormatArgs[0]);
        Assert.NotNull(leak.AffectedPath);
        Assert.Equal(sandbox.TempPath, leak.AffectedPath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, boundary.DeleteCallCount);
    }

    [Fact]
    public void RootCauseDoctor_ThreeUnpackedVsInstallerFoldersWithoutVersionSkew_EmitsLeakWarningWithFolderCount()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        string programFilesX86 = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Program Files (x86)"));
        environment.EnvironmentVariables["ProgramFiles(x86)"] = programFilesX86;

        string installedSetupExe = sandbox.CreateFileWithSize(
            Path.Combine(programFilesX86, "Microsoft Visual Studio", "Installer", "setup.exe"),
            2_048,
            StaleTimestampUtc);

        Dictionary<string, Version> sameVersionMap = new(StringComparer.OrdinalIgnoreCase)
        {
            [installedSetupExe] = new(3, 12, 0, 0)
        };

        string[] unpackedFolders = ["aaa11111.tmp", "bbb22222.tmp", "ccc33333.tmp"];
        foreach (string folderName in unpackedFolders)
        {
            string installerExe = sandbox.CreateFileWithSize(
                Path.Combine(sandbox.TempPath, folderName, "vs_installer.exe"),
                3_072,
                StaleTimestampUtc);
            sameVersionMap[installerExe] = new(3, 12, 0, 0);
        }

        RootCauseDoctor doctor = new(
            boundary,
            environment,
            new StubFileVersionInspector(boundary, sameVersionMap),
            CreateDockerUnavailableRunner());

        IReadOnlyList<HealthDiagnosticItem> diagnostics = doctor.Diagnose(sandbox.DriveRoot);

        HealthDiagnosticItem leak = Assert.Single(diagnostics);
        Assert.Equal("vs-installer-leak", leak.Id);
        Assert.Equal(DiagnosticSeverity.Warning, leak.Severity);
        Assert.Equal(2, leak.FormatArgs.Count);
        Assert.Equal("3", leak.FormatArgs[0]);
        Assert.Equal(0, boundary.DeleteCallCount);
    }

    [Fact]
    public void RootCauseDoctor_RepeatedCrashLoopsAndDockerRestartLoops_EmitsExpectedSeveritiesInOrder()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);

        for (int index = 1; index <= 4; index++)
        {
            sandbox.CreateFileWithSize(
                Path.Combine(sandbox.CrashDumpsPath, $"BrokenApp.exe.100{index}.dmp"),
                2_048,
                StaleTimestampUtc);
        }

        for (int index = 1; index <= 10; index++)
        {
            sandbox.CreateFileWithSize(
                Path.Combine(sandbox.WslCrashesPath, $"wsl-crash-{index}.dmp"),
                4_096,
                StaleTimestampUtc);
        }

        StubPortableActionRunner actionRunner = new((executable, arguments, _) =>
        {
            if (string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase)
                && arguments.StartsWith("ps -a", StringComparison.Ordinal))
            {
                return CreateCommandSuccess("aaa111222333\nbbb444555666\n");
            }

            if (string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase)
                && arguments.StartsWith("inspect ", StringComparison.Ordinal))
            {
                return CreateCommandSuccess("/flapping-worker|30\n/healthy-api|5\n");
            }

            return CreateCommandFailure(failedToStart: true, exitCode: -1, errorMessage: "Unexpected command.");
        });

        RootCauseDoctor doctor = new(
            boundary,
            environment,
            new StubFileVersionInspector(boundary),
            actionRunner);

        IReadOnlyList<HealthDiagnosticItem> diagnostics = doctor.Diagnose(sandbox.DriveRoot);

        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.Equal(3, diagnostics.Count);

        HealthDiagnosticItem dockerLoop = diagnostics[0];
        Assert.Equal("docker-restart-loop-flapping-worker", dockerLoop.Id);
        Assert.Equal(DiagnosticSeverity.Critical, dockerLoop.Severity);
        Assert.Equal(PortableTextKeys.DoctorDockerLoopTitle, dockerLoop.TitleKey);
        string[] expectedDockerArgs = ["flapping-worker", "30"];
        Assert.Equal<string>(expectedDockerArgs, dockerLoop.FormatArgs);
        Assert.Null(dockerLoop.AffectedPath);

        HealthDiagnosticItem wslLoop = diagnostics[1];
        Assert.Equal("repeated-app-crash-loop-wsl", wslLoop.Id);
        Assert.Equal(DiagnosticSeverity.Critical, wslLoop.Severity);
        Assert.Equal(PortableTextKeys.DoctorCrashLoopTitle, wslLoop.TitleKey);
        Assert.Equal("wsl", wslLoop.FormatArgs[0]);
        Assert.Equal("10", wslLoop.FormatArgs[1]);
        Assert.NotNull(wslLoop.AffectedPath);
        Assert.Equal(sandbox.WslCrashesPath, wslLoop.AffectedPath, StringComparer.OrdinalIgnoreCase);

        HealthDiagnosticItem appLoop = diagnostics[2];
        Assert.Equal("repeated-app-crash-loop-brokenapp-exe", appLoop.Id);
        Assert.Equal(DiagnosticSeverity.Warning, appLoop.Severity);
        Assert.Equal("BrokenApp.exe", appLoop.FormatArgs[0]);
        Assert.Equal("4", appLoop.FormatArgs[1]);
        Assert.NotNull(appLoop.AffectedPath);
        Assert.Equal(sandbox.CrashDumpsPath, appLoop.AffectedPath, StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain(
            diagnostics,
            item => item.Id.Contains("healthy-api", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true, -1, "docker executable not found")]
    [InlineData(false, -1, "Command timed out after 2 seconds.")]
    public void RootCauseDoctor_DockerCommandFailsToStartOrTimesOut_ReturnsNoDockerDiagnosticsWithoutThrowing(
        bool failedToStart,
        int exitCode,
        string errorMessage)
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        StubPortableActionRunner actionRunner = new((_, _, _) =>
            CreateCommandFailure(failedToStart, exitCode, errorMessage));

        RootCauseDoctor doctor = new(
            boundary,
            environment,
            new StubFileVersionInspector(boundary),
            actionRunner);

        IReadOnlyList<HealthDiagnosticItem> diagnostics = doctor.Diagnose(sandbox.DriveRoot);

        Assert.Empty(diagnostics);
        RecordedPortableCommand singleCommand = Assert.Single(actionRunner.Commands);
        Assert.Equal("docker", singleCommand.Executable, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("ps -a", singleCommand.Arguments, StringComparison.Ordinal);
        Assert.Equal(0, boundary.DeleteCallCount);
    }

    [Fact]
    public async Task PortableCleanupEngine_SpaceWhaleCatalogGpuAndCreatorCaches_DeletesOnlyDisposableCachesAndPreservesProjectsAndBackups()
    {
        using IsolatedSandbox sandbox = new();
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");

        string nvidiaSetupFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "NVIDIA", "DisplayDriver", "setup.bin"),
            6_144,
            StaleTimestampUtc);
        string d3dShaderFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "D3DSCache", "shader.bin"),
            4_096,
            StaleTimestampUtc);
        string capCutCacheFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "CapCut", "User Data", "Cache", "preview.bin"),
            5_120,
            StaleTimestampUtc);
        string capCutProjectFile = sandbox.CreateFile(
            Path.Combine(sandbox.LocalAppDataPath, "CapCut", "User Data", "Projects", "myproj", "draft.json"),
            """{"draft":"keep-me"}""",
            StaleTimestampUtc);
        string appleIpswFile = sandbox.CreateFileWithSize(
            Path.Combine(roamingAppData, "Apple Computer", "iTunes", "iPhone Software Updates", "iOS18.ipsw"),
            8_192,
            StaleTimestampUtc);
        string mobileSyncBackupFile = sandbox.CreateFile(
            Path.Combine(roamingAppData, "Apple Computer", "MobileSync", "Backup", "udid", "Manifest.db"),
            "PRECIOUS-IOS-BACKUP-MANIFEST",
            StaleTimestampUtc);
        string vsCodeVsixFile = sandbox.CreateFileWithSize(
            Path.Combine(roamingAppData, "Code", "CachedExtensionVSIXs", "ext.vsix"),
            3_072,
            StaleTimestampUtc);
        string riderCacheFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "JetBrains", "Rider2025.1", "caches", "idx.bin"),
            7_168,
            StaleTimestampUtc);

        StampDirectoriesBottomUp(sandbox, Path.Combine(sandbox.RootPath, "NVIDIA"), StaleTimestampUtc);
        StampDirectoriesBottomUp(sandbox, sandbox.LocalAppDataPath, StaleTimestampUtc);
        StampDirectoriesBottomUp(sandbox, roamingAppData, StaleTimestampUtc);

        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        PortableCleanupEngine engine = CreateEngine(sandbox, environment);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem gpuCategory = FindCategory(scanResult, PortableCategoryIds.GpuDriverCaches);
        Assert.True(gpuCategory.IsSelectable);
        Assert.True(gpuCategory.CheckedByDefault);
        Assert.Equal(PortableCategoryBlockReason.None, gpuCategory.BlockReason);
        Assert.Equal(6_144L + 4_096L, gpuCategory.ReclaimableBytes);

        PortableCategoryScanItem creatorCategory = FindCategory(scanResult, PortableCategoryIds.CreatorWorkCaches);
        Assert.True(creatorCategory.IsSelectable);
        Assert.True(creatorCategory.CheckedByDefault);
        Assert.Equal(PortableCategoryBlockReason.None, creatorCategory.BlockReason);
        Assert.Equal(5_120L + 8_192L + 3_072L + 7_168L, creatorCategory.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                PortableCategoryIds.GpuDriverCaches,
                PortableCategoryIds.CreatorWorkCaches
            });

        PortableCategoryAuditEntry gpuOutcome = FindOutcome(cleanResult, PortableCategoryIds.GpuDriverCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, gpuOutcome.Status);
        Assert.Equal(6_144L + 4_096L, gpuOutcome.BytesFreed);
        Assert.Equal(0, gpuOutcome.GuardrailRejectedCount);

        PortableCategoryAuditEntry creatorOutcome = FindOutcome(cleanResult, PortableCategoryIds.CreatorWorkCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, creatorOutcome.Status);
        Assert.Equal(5_120L + 8_192L + 3_072L + 7_168L, creatorOutcome.BytesFreed);
        Assert.Equal(0, creatorOutcome.GuardrailRejectedCount);

        Assert.False(File.Exists(nvidiaSetupFile));
        Assert.False(Directory.Exists(Path.GetDirectoryName(nvidiaSetupFile)!));
        Assert.False(File.Exists(d3dShaderFile));
        Assert.False(File.Exists(capCutCacheFile));
        Assert.False(File.Exists(appleIpswFile));
        Assert.False(File.Exists(vsCodeVsixFile));
        Assert.False(File.Exists(riderCacheFile));

        Assert.True(File.Exists(capCutProjectFile));
        Assert.Equal("""{"draft":"keep-me"}""", File.ReadAllText(capCutProjectFile));
        Assert.True(File.Exists(mobileSyncBackupFile));
        Assert.Equal("PRECIOUS-IOS-BACKUP-MANIFEST", File.ReadAllText(mobileSyncBackupFile));
    }

    [Fact]
    public async Task PortableCleanupEngine_UnelevatedAdminCategoriesAndHibernation_BlocksCleanAndMakesZeroCommands()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: false,
            isWindowsUpdateActive: false);
        StubPortableActionRunner actionRunner = CreateNativeCleanupStubRunner();

        string windowsOldFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "Windows.old", "Windows", "explorer.exe"),
            4_096,
            StaleTimestampUtc);
        sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Windows", "WinSxS"));
        string hiberfilPath = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "hiberfil.sys"),
            12_288,
            StaleTimestampUtc);

        PortableCleanupEngine engine = CreateEngine(sandbox, environment, boundary, actionRunner);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem windowsOld = FindCategory(scanResult, PortableCategoryIds.WindowsOld);
        Assert.Equal(PortableCategoryBlockReason.RequiresElevation, windowsOld.BlockReason);
        Assert.Equal(4_096L, windowsOld.ReclaimableBytes);
        Assert.False(windowsOld.IsSelectable);
        Assert.False(windowsOld.CheckedByDefault);
        Assert.Equal(PortableTextKeys.CatWindowsOldWarning, windowsOld.WarningNoteKey);

        PortableCategoryScanItem dism = FindCategory(scanResult, PortableCategoryIds.DismWinSxS);
        Assert.Equal(PortableCategoryBlockReason.RequiresElevation, dism.BlockReason);
        Assert.False(dism.IsSelectable);
        Assert.False(dism.CheckedByDefault);

        actionRunner.Clear();

        PortableCleanResult forcedClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                PortableCategoryIds.WindowsOld,
                PortableCategoryIds.DismWinSxS
            });

        Assert.Equal(
            PortableCategoryCleanStatus.SkippedRequiresElevation,
            FindOutcome(forcedClean, PortableCategoryIds.WindowsOld).Status);
        Assert.Equal(
            PortableCategoryCleanStatus.SkippedRequiresElevation,
            FindOutcome(forcedClean, PortableCategoryIds.DismWinSxS).Status);
        Assert.Empty(actionRunner.Commands);

        HibernationDisableResult hiberResult = await engine.DisableHibernationAsync();
        Assert.False(hiberResult.Succeeded);
        Assert.Equal(0L, hiberResult.EstimatedBytesFreed);
        Assert.Empty(actionRunner.Commands);
        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.True(File.Exists(windowsOldFile));
        Assert.True(File.Exists(hiberfilPath));
    }

    [Fact]
    public async Task PortableCleanupEngine_ElevatedOptInWindowsOldDismAndHibernation_UsesNativeCommandsOnlyAndRespectsWindowsUpdateGuard()
    {
        using IsolatedSandbox sandbox = new();
        ZeroDeleteAssertingFileSystemBoundary boundary = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        StubPortableActionRunner actionRunner = CreateNativeCleanupStubRunner();

        string windowsOldFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "Windows.old", "Windows", "explorer.exe"),
            4_096,
            StaleTimestampUtc);
        sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Windows", "WinSxS"));
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "hiberfil.sys"),
            12_288,
            StaleTimestampUtc);

        PortableCleanupEngine engine = CreateEngine(sandbox, environment, boundary, actionRunner);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem windowsOld = FindCategory(scanResult, PortableCategoryIds.WindowsOld);
        Assert.Equal(PortableCategoryBlockReason.None, windowsOld.BlockReason);
        Assert.True(windowsOld.IsSelectable);
        Assert.False(windowsOld.CheckedByDefault);
        Assert.Equal(4_096L, windowsOld.ReclaimableBytes);
        Assert.Equal(PortableTextKeys.CatWindowsOldWarning, windowsOld.WarningNoteKey);

        PortableCategoryScanItem dism = FindCategory(scanResult, PortableCategoryIds.DismWinSxS);
        Assert.Equal(PortableCategoryBlockReason.None, dism.BlockReason);
        Assert.True(dism.IsSelectable);
        Assert.False(dism.CheckedByDefault);

        actionRunner.Clear();

        PortableCleanResult windowsOldClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsOld });

        PortableCategoryAuditEntry windowsOldOutcome = FindOutcome(windowsOldClean, PortableCategoryIds.WindowsOld);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, windowsOldOutcome.Status);
        Assert.Equal(0, windowsOldOutcome.GuardrailRejectedCount);
        Assert.Equal(3, actionRunner.Commands.Count);
        Assert.Equal("reg.exe", actionRunner.Commands[0].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("add ", actionRunner.Commands[0].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Previous Installations", actionRunner.Commands[0].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("StateFlags0099", actionRunner.Commands[0].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("cleanmgr.exe", actionRunner.Commands[1].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("/sagerun:99", actionRunner.Commands[1].Arguments);
        Assert.Equal("reg.exe", actionRunner.Commands[2].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("delete ", actionRunner.Commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Previous Installations", actionRunner.Commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/v StateFlags0099 /f", actionRunner.Commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, boundary.DeleteCallCount);
        Assert.True(File.Exists(windowsOldFile));

        actionRunner.Clear();

        PortableCleanResult dismClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.DismWinSxS });

        Assert.Equal(PortableCategoryCleanStatus.Cleaned, FindOutcome(dismClean, PortableCategoryIds.DismWinSxS).Status);
        RecordedPortableCommand dismCommand = Assert.Single(actionRunner.Commands);
        Assert.Equal("dism.exe", dismCommand.Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("/Online /Cleanup-Image /StartComponentCleanup", dismCommand.Arguments);

        environment.IsWindowsUpdateActiveValue = true;
        actionRunner.Clear();

        PortableCleanResult dismSkippedClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.DismWinSxS });

        Assert.Equal(
            PortableCategoryCleanStatus.SkippedWindowsUpdateActive,
            FindOutcome(dismSkippedClean, PortableCategoryIds.DismWinSxS).Status);
        Assert.Empty(actionRunner.Commands);

        PortableScanResult scanDuringWindowsUpdate = await engine.ScanAsync();
        PortableCategoryScanItem blockedDism = FindCategory(scanDuringWindowsUpdate, PortableCategoryIds.DismWinSxS);
        Assert.Equal(PortableCategoryBlockReason.WindowsUpdateActive, blockedDism.BlockReason);
        Assert.False(blockedDism.IsSelectable);

        actionRunner.Clear();

        HibernationDisableResult hiberResult = await engine.DisableHibernationAsync();
        Assert.True(hiberResult.Succeeded);
        Assert.Equal(12_288L, hiberResult.EstimatedBytesFreed);
        RecordedPortableCommand powerCfgCommand = Assert.Single(actionRunner.Commands);
        Assert.Equal("powercfg.exe", powerCfgCommand.Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("-h off", powerCfgCommand.Arguments);
        Assert.Equal(0, boundary.DeleteCallCount);
    }

    [Fact]
    public async Task PortableCleanupEngine_EmptyRootOrphans_ExcludesNonEmptyAndRefusesScanToCleanToctouRace()
    {
        using IsolatedSandbox sandbox = new();
        string systemVolumeRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "SystemVolume"));
        string windowsDir = sandbox.CreateDirectory(Path.Combine(systemVolumeRoot, "Windows"));

        string emptyOrphanA = sandbox.CreateDirectory(Path.Combine(systemVolumeRoot, "EmptyOrphanA"));
        string emptyOrphanRace = sandbox.CreateDirectory(Path.Combine(systemVolumeRoot, "EmptyOrphanRace"));
        string arabicDir = Path.Combine(systemVolumeRoot, "00_Arabic");
        string arabicNotesFile = sandbox.CreateFile(
            Path.Combine(arabicDir, "notes.txt"),
            "KEEP-ARABIC-NOTES",
            StaleTimestampUtc);

        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        environment.EnvironmentVariables["WINDIR"] = windowsDir;
        environment.EnvironmentVariables["SystemRoot"] = windowsDir;

        PortableCleanupEngine engine = CreateEngine(sandbox, environment);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem orphansCategory = FindCategory(scanResult, PortableCategoryIds.EmptyRootOrphans);
        Assert.False(orphansCategory.CheckedByDefault);
        Assert.True(orphansCategory.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, orphansCategory.BlockReason);
        Assert.Equal(2L, orphansCategory.ItemCount);
        Assert.Equal(2, orphansCategory.TargetPaths.Count);
        Assert.Contains(
            orphansCategory.TargetPaths,
            path => string.Equals(path, emptyOrphanA, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            orphansCategory.TargetPaths,
            path => string.Equals(path, emptyOrphanRace, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            orphansCategory.TargetPaths,
            path => string.Equals(path, arabicDir, StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, windowsDir, StringComparison.OrdinalIgnoreCase));

        string racedFile = sandbox.CreateFile(
            Path.Combine(emptyOrphanRace, "raced.txt"),
            "TOCTOU-NEW-FILE");

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.EmptyRootOrphans });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.EmptyRootOrphans);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(1, outcome.DeletedCount);
        Assert.Equal(1, outcome.GuardrailRejectedCount);
        Assert.Equal(1, cleanResult.AuditReport.TotalGuardrailRejectedCount);

        Assert.False(Directory.Exists(emptyOrphanA));
        Assert.True(Directory.Exists(emptyOrphanRace));
        Assert.True(File.Exists(racedFile));
        Assert.Equal("TOCTOU-NEW-FILE", File.ReadAllText(racedFile));
        Assert.True(File.Exists(arabicNotesFile));
        Assert.Equal("KEEP-ARABIC-NOTES", File.ReadAllText(arabicNotesFile));
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        ISystemEnvironmentBoundary environment,
        IFileSystemBoundary? fileSystem = null,
        IPortableActionRunner? actionRunner = null)
    {
        PortableEngineBoundaries boundaries = new(
            fileSystem ?? new WindowsFileSystemBoundary(),
            new StubProcessInspector(),
            new StubRecycleBinBoundary(),
            environment);
        PortableEngineV3Boundaries v3Boundaries = PortableEngineV3Boundaries.CreatePassiveNoOp() with
        {
            ActionRunner = actionRunner ?? CreateDockerUnavailableRunner()
        };

        return new PortableCleanupEngine(
            boundaries,
            new PortableStorageManager(sandbox.StatePath),
            new FixedTimeProvider(FixedNowUtc),
            v3Boundaries);
    }

    private static StubPortableActionRunner CreateDockerUnavailableRunner() =>
        new((_, _, _) => CreateCommandFailure(
            failedToStart: true,
            exitCode: -1,
            errorMessage: "External command disabled in test."));

    private static StubPortableActionRunner CreateNativeCleanupStubRunner() =>
        new((executable, _, _) => string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase)
            ? CreateCommandFailure(failedToStart: true, exitCode: -1, errorMessage: "Docker unavailable in test.")
            : CreateCommandSuccess("ok"));

    private static ToolCommandExecutionOutcome CreateCommandSuccess(string standardOutput) =>
        new(
            ExitCode: 0,
            StandardOutput: standardOutput,
            StandardError: string.Empty,
            FailedToStart: false,
            ErrorMessage: null);

    private static ToolCommandExecutionOutcome CreateCommandFailure(
        bool failedToStart,
        int exitCode,
        string errorMessage) =>
        new(
            ExitCode: exitCode,
            StandardOutput: string.Empty,
            StandardError: errorMessage,
            FailedToStart: failedToStart,
            ErrorMessage: errorMessage);

    private static PortableCategoryScanItem FindCategory(PortableScanResult scanResult, string categoryId) =>
        Assert.Single(
            scanResult.Categories,
            category => string.Equals(category.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    private static PortableCategoryAuditEntry FindOutcome(PortableCleanResult cleanResult, string categoryId) =>
        Assert.Single(
            cleanResult.AuditReport.CategoryOutcomes,
            entry => string.Equals(entry.CategoryId, categoryId, StringComparison.OrdinalIgnoreCase));

    private static void StampDirectoriesBottomUp(
        IsolatedSandbox sandbox,
        string rootDirectory,
        DateTime timestampUtc)
    {
        if (!Directory.Exists(rootDirectory))
        {
            return;
        }

        foreach (string directory in Directory.GetDirectories(rootDirectory, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length))
        {
            sandbox.SetDirectoryWriteTimeUtc(directory, timestampUtc);
        }

        sandbox.SetDirectoryWriteTimeUtc(rootDirectory, timestampUtc);
    }

    private static void AssertFilesIdentical(IReadOnlyDictionary<string, string> expectedFiles)
    {
        foreach (KeyValuePair<string, string> entry in expectedFiles)
        {
            Assert.True(File.Exists(entry.Key), $"Expected file to remain intact: {entry.Key}");
            Assert.Equal(entry.Value, File.ReadAllText(entry.Key));
        }
    }

    private sealed record RecordedPortableCommand(string Executable, string Arguments, TimeSpan Timeout);

    private sealed class ZeroDeleteAssertingFileSystemBoundary : IFileSystemBoundary
    {
        private readonly IFileSystemBoundary _inner;
        private int _deleteCallCount;

        public ZeroDeleteAssertingFileSystemBoundary(IFileSystemBoundary? inner = null)
        {
            _inner = inner ?? new WindowsFileSystemBoundary();
        }

        public int DeleteCallCount => Volatile.Read(ref _deleteCallCount);

        public bool TryGetRawAttributes(string path, out int rawAttributes) =>
            _inner.TryGetRawAttributes(path, out rawAttributes);

        public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error) =>
            _inner.TryResolveFinalPath(path, out finalPath, out win32Error);

        public string NormalizeLongPath(string path) => _inner.NormalizeLongPath(path);

        public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath) =>
            _inner.EnumerateEntriesSkippingReparse(directoryPath);

        public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath) =>
            _inner.EnumerateAllEntriesForAudit(directoryPath);

        public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc) =>
            _inner.TryGetFileMetadata(path, out sizeBytes, out lastWriteTimeUtc);

        public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc) =>
            _inner.TryGetDirectoryWriteTimeUtc(path, out lastWriteTimeUtc);

        public bool TryReadTextFile(string path, out string content) =>
            _inner.TryReadTextFile(path, out content);

        public void DeleteFile(string path)
        {
            Interlocked.Increment(ref _deleteCallCount);
            throw new InvalidOperationException($"Zero-delete boundary unexpectedly invoked DeleteFile('{path}').");
        }

        public void DeleteEmptyDirectory(string path)
        {
            Interlocked.Increment(ref _deleteCallCount);
            throw new InvalidOperationException(
                $"Zero-delete boundary unexpectedly invoked DeleteEmptyDirectory('{path}').");
        }
    }

    private sealed class StubFileVersionInspector : IFileVersionInspector
    {
        private readonly IFileSystemBoundary _fileSystem;
        private readonly Dictionary<string, Version> _versions = new(StringComparer.OrdinalIgnoreCase);

        public StubFileVersionInspector(
            IFileSystemBoundary fileSystem,
            IReadOnlyDictionary<string, Version>? versions = null)
        {
            _fileSystem = fileSystem;
            if (versions is null)
            {
                return;
            }

            foreach (KeyValuePair<string, Version> pair in versions)
            {
                _versions[NormalizeKey(pair.Key)] = pair.Value;
            }
        }

        public Version? TryGetFileVersion(string filePath) =>
            _versions.TryGetValue(NormalizeKey(filePath), out Version? version)
                ? version
                : null;

        private string NormalizeKey(string path) =>
            PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(_fileSystem.NormalizeLongPath(path));
    }

    private sealed class StubPortableActionRunner : IPortableActionRunner
    {
        private readonly Func<string, string, TimeSpan, ToolCommandExecutionOutcome> _handler;
        private readonly ConcurrentQueue<RecordedPortableCommand> _commands = new();

        public StubPortableActionRunner(
            Func<string, string, TimeSpan, ToolCommandExecutionOutcome> handler)
        {
            _handler = handler;
        }

        public IReadOnlyList<RecordedPortableCommand> Commands => _commands.ToArray();

        public void Clear() => _commands.Clear();

        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout)
        {
            _commands.Enqueue(new RecordedPortableCommand(executable, arguments, timeout));
            return _handler(executable, arguments, timeout);
        }

        public bool TryOpenFolder(string directoryPath) => false;
    }
}
