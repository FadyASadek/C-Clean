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
}
