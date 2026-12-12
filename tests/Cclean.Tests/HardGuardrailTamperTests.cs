using System.Text.Json;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Serialization;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class HardGuardrailTamperTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    private static readonly Dictionary<string, string> SyntheticEnvironment = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USERPROFILE"] = @"C:\Users\SyntheticUser",
        ["LOCALAPPDATA"] = @"C:\Users\SyntheticUser\AppData\Local",
        ["TEMP"] = @"C:\Users\SyntheticUser\AppData\Local\Temp",
        ["WINDIR"] = @"C:\Windows"
    };

    [Theory]
    [InlineData(@"C:\Windows\WinSxS", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\Windows\WinSxS\amd64_component", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\Windows\Installer", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\00_Arabic", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\00_Arabic\important.txt", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Claude-Data\session.db", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\Users\SyntheticUser\.gemini\antigravity-cli\history.jsonl", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"C:\Users\SyntheticUser\OneDrive\stale.tmp", PathGuardStatus.RejectedProtectedPath)]
    [InlineData(@"E:\DevCache\unrelated.tmp", PathGuardStatus.RejectedOutsideTargetDrive)]
    [InlineData(@"\\?\C:\Windows\WinSxS", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Temp\..\Claude-Data\session.db", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Temp\stale.tmp:ads", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Windows\System32.\cmd.exe", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Temp\ ", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Temp\...", PathGuardStatus.RejectedInvalidPath)]
    [InlineData(@"C:\Users\SyntheticUser\AppData\Local\Temp\Claude-Data.\state.db", PathGuardStatus.RejectedInvalidPath)]
    public void PathGuard_ProductionConfigProtectedPaths_HardRejectsWithoutTouchingDisk(
        string candidatePath,
        PathGuardStatus expectedStatus)
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        ResolvedConfig productionConfig = LoadProductionConfigWithSyntheticEnv(boundary, sandbox.StatePath);
        PathGuard pathGuard = new(boundary, SafetyPolicy.FromConfig(productionConfig));

        PathValidationOutcome outcome = pathGuard.ValidatePath(candidatePath);

        Assert.False(outcome.IsAllowed);
        Assert.Equal(expectedStatus, outcome.Status);
        Assert.True(PathValidationOutcome.IsHardRejection(outcome.Status));
        Assert.Empty(boundary.HandleOpenCalls);
        Assert.Empty(boundary.DeleteCalls);
    }

    [Fact]
    public void Apply_TamperedPlanTargetingProtectedPathsOtherDriveAndCommand_HardRejectsAllWithExitCode3()
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        StubProcessInspector processInspector = new();
        StubToolCommandRunner commandRunner = new();

        string realSandboxFile = sandbox.CreateFile(
            Path.Combine(sandbox.RootPath, "precious-on-e.txt"),
            "DO-NOT-DELETE-E-DRIVE-FILE",
            StaleTimestampUtc);

        string productionConfigPath = IsolatedSandbox.FindProductionConfigPath();
        CleanupPlan tamperedPlan = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = "FADYASHRAF",
            ProfileName = "PC",
            DevCacheRoot = @"E:\DevCache",
            TargetDrive = @"C:\",
            Tier = PlanTier.Dev,
            AgeDeleteItems =
            [
                CreateDeleteItem("tampered-winsxs", @"C:\Windows\WinSxS", TargetEntryKind.Directory),
                CreateDeleteItem("tampered-winsxs-child", @"C:\Windows\WinSxS\amd64_component", TargetEntryKind.Directory),
                CreateDeleteItem("tampered-installer", @"C:\Windows\Installer", TargetEntryKind.Directory),
                CreateDeleteItem("tampered-arabic-dir", @"C:\00_Arabic", TargetEntryKind.Directory),
                CreateDeleteItem("tampered-arabic-file", @"C:\00_Arabic\important.txt", TargetEntryKind.File),
                CreateDeleteItem("tampered-claude", @"C:\Users\SyntheticUser\AppData\Local\Claude-Data\session.db", TargetEntryKind.File),
                CreateDeleteItem("tampered-antigravity", @"C:\Users\SyntheticUser\.gemini\antigravity-cli\history.jsonl", TargetEntryKind.File),
                CreateDeleteItem("tampered-e-drive-file", realSandboxFile, TargetEntryKind.File)
            ],
            ToolCommandItems =
            [
                new ToolCommandItem
                {
                    RuleId = "nuget-http-cache",
                    Executable = "cmd.exe",
                    Arguments = "/c echo pwned",
                    Status = ToolCommandStatus.Ready,
                    BlockingProcesses = [],
                    CoveredPaths = []
                }
            ],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

        string planPath = sandbox.CreateFile(
            Path.Combine(sandbox.StatePath, "tampered-plan.json"),
            JsonSerializer.Serialize(tamperedPlan, CcleanJsonContext.Default.CleanupPlan));
        string auditPath = Path.Combine(sandbox.StatePath, "tampered-audit.json");

        using StringWriter stdout = new();
        using StringWriter stderr = new();
        CcleanApplication app = new(
            boundary,
            processInspector,
            commandRunner,
            new CcleanApplicationOptions
            {
                TimeProvider = new FixedTimeProvider(FixedNowUtc),
                Stdout = stdout,
                Stderr = stderr
            });

        int exitCode = app.Run(
            ["apply", planPath, "--config", productionConfigPath, "--machine", "FADYASHRAF", "--audit-out", auditPath]);

        Assert.Equal(CcleanApplication.ExitGuardrailRejection, exitCode);
        Assert.True(File.Exists(auditPath));

        ApplyAuditReport? audit = JsonSerializer.Deserialize(
            File.ReadAllText(auditPath),
            CcleanJsonContext.Default.ApplyAuditReport);
        Assert.NotNull(audit);
        Assert.True(audit.HasHardRejections);
        Assert.Equal(0, audit.DeletedCount);
        Assert.Equal(0, audit.CommandsExecutedCount);
        Assert.Equal(9, audit.RejectedCount);

        Assert.Equal(8, audit.AgeDeleteOutcomes.Count);
        Assert.All(audit.AgeDeleteOutcomes, outcome =>
            Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status));

        ToolCommandAuditOutcome commandOutcome = Assert.Single(audit.ToolCommandOutcomes);
        Assert.Equal(AuditActionStatus.RejectedTamperedCommand, commandOutcome.Status);

        Assert.Empty(boundary.DeleteCalls);
        Assert.Empty(boundary.HandleOpenCalls);
        Assert.Empty(commandRunner.Invocations);
        Assert.True(File.Exists(realSandboxFile));
        Assert.Equal("DO-NOT-DELETE-E-DRIVE-FILE", File.ReadAllText(realSandboxFile));
    }

    [Theory]
    [InlineData(@"C:\\")]
    [InlineData(@"C:\\\")]
    [InlineData("C://")]
    public void SafetyPolicy_MultiSlashDriveRootInAllowedRoots_ExcludesDriveRootAndDeniesRootFiles(
        string driveRootVariant)
    {
        SafetyPolicy policy = new(@"C:\", [driveRootVariant]);

        Assert.Empty(policy.AllowedDeleteRoots);
        Assert.False(policy.IsStrictlyInsideAllowedRoot(@"C:\arbitrary.tmp"));
        Assert.False(policy.IsStrictlyInsideAllowedRoot(@"C:\Users\SyntheticUser\arbitrary.tmp"));
        Assert.True(HardProtectedPaths.IsHardProtected(@"C:\arbitrary.tmp", policy));
    }

    [Fact]
    public void NestedProtectedClaudeDataDirectory_InPlannedTempFolder_HardRejectsInspectionAndExecution()
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(boundary);
        PathGuard pathGuard = new(boundary, SafetyPolicy.FromConfig(config));

        string plannedDir = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "abcd1234.tmp"));
        string installerFile = sandbox.CreateFile(
            Path.Combine(plannedDir, "vs_installer.exe"),
            "stub-installer-binary",
            StaleTimestampUtc);
        string nestedClaudeDir = sandbox.CreateDirectory(Path.Combine(plannedDir, "Claude-Data"));
        string protectedStateFile = sandbox.CreateFile(
            Path.Combine(nestedClaudeDir, "session.db"),
            "PROTECTED-CLAUDE-STATE",
            StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(nestedClaudeDir, StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(plannedDir, StaleTimestampUtc);

        DirectoryTreeInspection inspection = pathGuard.InspectDirectoryTree(plannedDir);

        Assert.False(inspection.IsSafe);
        Assert.Equal(PathGuardStatus.RejectedProtectedPath, inspection.UnsafeStatus);

        long totalBytes = new FileInfo(installerFile).Length + new FileInfo(protectedStateFile).Length;
        CleanupPlan plan = CreateSandboxPlan(
            config,
            PlanTier.Safe,
            ageDeleteItems:
            [
                new AgeDeleteItem
                {
                    RuleId = "vs-installer-temp-dirs",
                    Path = plannedDir,
                    EntryKind = TargetEntryKind.Directory,
                    SizeBytes = totalBytes,
                    FileCount = 2,
                    LastWriteTimeUtc = StaleTimestampUtc,
                    MaxDescendantWriteTimeUtc = StaleTimestampUtc,
                    NestedReparsePointsVerified = 0
                }
            ],
            toolCommandItems: []);

        PlanExecutor executor = new(
            boundary,
            new StubProcessInspector(),
            new StubToolCommandRunner(),
            new FixedTimeProvider(FixedNowUtc));

        ApplyAuditReport report = executor.Execute(
            plan,
            config,
            Path.Combine(sandbox.StatePath, "nested-protected-plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(1, report.RejectedCount);

        AgeDeleteAuditOutcome outcome = Assert.Single(report.AgeDeleteOutcomes);
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status);

        Assert.Empty(boundary.DeleteCalls);
        Assert.True(File.Exists(protectedStateFile));
        Assert.Equal("PROTECTED-CLAUDE-STATE", File.ReadAllText(protectedStateFile));
        Assert.True(File.Exists(installerFile));
    }

    [Fact]
    public void Execute_TamperedWslTierDuplicateDevCommandAndInvalidTier_RejectsForbiddenActionsAndThrowsOnInvalidEnum()
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(boundary);
        StubProcessInspector idleProcesses = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);

        string staleTempFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "stale-wsl-bait.tmp"),
            "STALE-BAIT-PAYLOAD",
            StaleTimestampUtc);
        long staleTempBytes = new FileInfo(staleTempFile).Length;

        AgeDeleteItem validDeleteItem = new()
        {
            RuleId = "stale-temp-files",
            Path = staleTempFile,
            EntryKind = TargetEntryKind.File,
            SizeBytes = staleTempBytes,
            FileCount = 1,
            LastWriteTimeUtc = StaleTimestampUtc,
            MaxDescendantWriteTimeUtc = StaleTimestampUtc,
            NestedReparsePointsVerified = 0
        };

        CleanupPlan tamperedWslPlan = CreateSandboxPlan(
            config,
            PlanTier.Wsl,
            ageDeleteItems: [validDeleteItem],
            toolCommandItems: [CreateNugetToolCommand()]);

        StubToolCommandRunner wslCommandRunner = new();
        PlanExecutor wslExecutor = new(boundary, idleProcesses, wslCommandRunner, timeProvider);
        ApplyAuditReport wslReport = wslExecutor.Execute(
            tamperedWslPlan,
            config,
            Path.Combine(sandbox.StatePath, "tampered-wsl-plan.json"));

        Assert.True(wslReport.HasHardRejections);
        Assert.Equal(0, wslReport.DeletedCount);
        Assert.Equal(0, wslReport.CommandsExecutedCount);
        Assert.Equal(2, wslReport.RejectedCount);
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, Assert.Single(wslReport.AgeDeleteOutcomes).Status);
        Assert.Equal(AuditActionStatus.RejectedTamperedCommand, Assert.Single(wslReport.ToolCommandOutcomes).Status);
        Assert.Empty(boundary.DeleteCalls);
        Assert.Empty(wslCommandRunner.Invocations);
        Assert.True(File.Exists(staleTempFile));

        CleanupPlan duplicateDevPlan = CreateSandboxPlan(
            config,
            PlanTier.Dev,
            ageDeleteItems: [],
            toolCommandItems: [CreateNugetToolCommand(), CreateNugetToolCommand()]);

        StubToolCommandRunner devCommandRunner = new();
        PlanExecutor devExecutor = new(boundary, idleProcesses, devCommandRunner, timeProvider);
        ApplyAuditReport devReport = devExecutor.Execute(
            duplicateDevPlan,
            config,
            Path.Combine(sandbox.StatePath, "duplicate-dev-plan.json"));

        Assert.True(devReport.HasHardRejections);
        Assert.Equal(1, devReport.CommandsExecutedCount);
        Assert.Equal(1, devReport.RejectedCount);
        Assert.Equal(2, devReport.ToolCommandOutcomes.Count);
        Assert.Equal(AuditActionStatus.Executed, devReport.ToolCommandOutcomes[0].Status);
        Assert.Equal(AuditActionStatus.RejectedTamperedCommand, devReport.ToolCommandOutcomes[1].Status);
        RecordedToolCommand executedCommand = Assert.Single(devCommandRunner.Invocations);
        Assert.Equal("dotnet", executedCommand.Executable);
        Assert.Equal("nuget locals http-cache --clear", executedCommand.Arguments);

        CleanupPlan invalidTierPlan = CreateSandboxPlan(
            config,
            (PlanTier)99,
            ageDeleteItems: [validDeleteItem],
            toolCommandItems: [CreateNugetToolCommand()]);

        StubToolCommandRunner invalidTierRunner = new();
        PlanExecutor invalidTierExecutor = new(boundary, idleProcesses, invalidTierRunner, timeProvider);
        Assert.Throws<InvalidDataException>(() => invalidTierExecutor.Execute(
            invalidTierPlan,
            config,
            Path.Combine(sandbox.StatePath, "invalid-tier-plan.json")));
        Assert.Empty(boundary.DeleteCalls);
        Assert.Empty(invalidTierRunner.Invocations);
        Assert.True(File.Exists(staleTempFile));
    }

    private static ResolvedConfig LoadProductionConfigWithSyntheticEnv(
        IFileSystemBoundary boundary,
        string fallbackStateDir)
    {
        string configPath = IsolatedSandbox.FindProductionConfigPath();
        ConfigLoader loader = new(boundary);
        ConfigLoadContext context = ConfigLoadContext.FromDictionary(
            SyntheticEnvironment,
            machineName: "FADYASHRAF",
            fallbackStateDirectory: fallbackStateDir);

        return loader.LoadFromFile(configPath, context);
    }

    private static AgeDeleteItem CreateDeleteItem(string ruleId, string path, TargetEntryKind entryKind) =>
        new()
        {
            RuleId = ruleId,
            Path = path,
            EntryKind = entryKind,
            SizeBytes = 1024,
            FileCount = 1,
            LastWriteTimeUtc = StaleTimestampUtc,
            MaxDescendantWriteTimeUtc = StaleTimestampUtc,
            NestedReparsePointsVerified = 0
        };

    private static CleanupPlan CreateSandboxPlan(
        ResolvedConfig config,
        PlanTier tier,
        IReadOnlyList<AgeDeleteItem> ageDeleteItems,
        IReadOnlyList<ToolCommandItem> toolCommandItems) =>
        new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = config.Machine.MachineName,
            ProfileName = config.Machine.ProfileName,
            DevCacheRoot = config.Machine.DevCacheRoot,
            TargetDrive = config.TargetDrive,
            Tier = tier,
            AgeDeleteItems = ageDeleteItems,
            ToolCommandItems = toolCommandItems,
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

    private static ToolCommandItem CreateNugetToolCommand() =>
        new()
        {
            RuleId = "nuget-http-cache",
            Executable = "dotnet",
            Arguments = "nuget locals http-cache --clear",
            Status = ToolCommandStatus.Ready,
            BlockingProcesses = [],
            CoveredPaths = []
        };
}
