using System.Text.Json;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Serialization;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class ToctouSwapAndModifyTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    public enum PostPlanFileMutation
    {
        TimestampChangedSameLength,
        SizeChangedRestoredTimestamp
    }

    [Fact]
    public void Apply_PostPlanJunctionSwap_RefusesDeletionAndPreservesVictimFiles()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);

        string victimFile = sandbox.CreateFile(
            Path.Combine(sandbox.VictimPath, "keep.txt"),
            "SACRED-VICTIM-CONTENT",
            StaleTimestampUtc);

        string vsDir = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "deadbeef.001"));
        sandbox.CreateFile(Path.Combine(vsDir, "vs_installer.exe"), "old-installer", StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(vsDir, StaleTimestampUtc);

        string sandboxConfigPath = sandbox.WriteSandboxConfigFile();
        ResolvedConfig config = new ConfigLoader(fileSystem).LoadFromFile(
            sandboxConfigPath,
            new ConfigLoadContext { MachineName = "TESTHOST", FallbackStateDirectory = sandbox.StatePath });

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.Contains(plan.AgeDeleteItems, item =>
            string.Equals(item.Path, vsDir, StringComparison.OrdinalIgnoreCase));

        string planPath = sandbox.CreateFile(
            Path.Combine(sandbox.StatePath, "plan.json"),
            JsonSerializer.Serialize(plan, CcleanJsonContext.Default.CleanupPlan));
        string auditPath = Path.Combine(sandbox.StatePath, "audit.json");

        Directory.Delete(vsDir, recursive: true);
        sandbox.CreateJunction(vsDir, sandbox.VictimPath);

        using StringWriter stdout = new();
        using StringWriter stderr = new();
        CcleanApplication app = new(
            fileSystem,
            processInspector,
            new StubToolCommandRunner(),
            new CcleanApplicationOptions
            {
                TimeProvider = timeProvider,
                Stdout = stdout,
                Stderr = stderr
            });

        int exitCode = app.Run(["apply", planPath, "--config", sandboxConfigPath, "--audit-out", auditPath]);

        Assert.Equal(CcleanApplication.ExitGuardrailRejection, exitCode);
        Assert.True(File.Exists(auditPath));

        ApplyAuditReport? audit = JsonSerializer.Deserialize(
            File.ReadAllText(auditPath),
            CcleanJsonContext.Default.ApplyAuditReport);
        Assert.NotNull(audit);
        Assert.True(audit.HasHardRejections);

        AgeDeleteAuditOutcome swapOutcome = Assert.Single(
            audit.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, vsDir, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, swapOutcome.Status);

        Assert.True(File.Exists(victimFile));
        Assert.Equal("SACRED-VICTIM-CONTENT", File.ReadAllText(victimFile));
    }

    [Fact]
    public void Execute_PostPlanAncestorJunctionSwapWithMatchingMetadata_HardRejectsAndPreservesVictim()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        const string dumpFileName = "wsl-crash-0042.dmp";
        const string originalPayload = "MATCHING-SIZE-PAYLOAD-0001";
        string plannedFilePath = sandbox.CreateFile(
            Path.Combine(sandbox.WslCrashesPath, dumpFileName),
            originalPayload,
            StaleTimestampUtc);

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        AgeDeleteItem plannedItem = Assert.Single(
            plan.AgeDeleteItems,
            item => string.Equals(item.Path, plannedFilePath, StringComparison.OrdinalIgnoreCase));

        // Craft a victim file with identical byte length and exact matching LastWriteTimeUtc.
        string victimMatchingFile = sandbox.CreateFile(
            Path.Combine(sandbox.VictimPath, dumpFileName),
            "VICTIM-SAME-LENGTH-0000001",
            plannedItem.LastWriteTimeUtc);
        Assert.Equal(plannedItem.SizeBytes, new FileInfo(victimMatchingFile).Length);

        Directory.Delete(sandbox.WslCrashesPath, recursive: true);
        sandbox.CreateJunction(sandbox.WslCrashesPath, sandbox.VictimPath);

        PlanExecutor executor = new(
            fileSystem,
            processInspector,
            new StubToolCommandRunner(),
            timeProvider);
        ApplyAuditReport report = executor.Execute(plan, config, Path.Combine(sandbox.StatePath, "plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        AgeDeleteAuditOutcome outcome = Assert.Single(
            report.AgeDeleteOutcomes,
            item => string.Equals(item.Path, plannedFilePath, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status);

        Assert.True(File.Exists(victimMatchingFile));
        Assert.Equal("VICTIM-SAME-LENGTH-0000001", File.ReadAllText(victimMatchingFile));
    }

    [Theory]
    [InlineData(PostPlanFileMutation.TimestampChangedSameLength)]
    [InlineData(PostPlanFileMutation.SizeChangedRestoredTimestamp)]
    public void Execute_PostPlanFileMutation_SkipsAsModifiedAndPreservesFile(PostPlanFileMutation mutation)
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        string targetFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "stale-artifact.tmp"),
            "1234567890",
            StaleTimestampUtc);

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        AgeDeleteItem plannedItem = Assert.Single(
            plan.AgeDeleteItems,
            item => string.Equals(item.Path, targetFile, StringComparison.OrdinalIgnoreCase));

        string expectedPostMutationContent;
        if (mutation == PostPlanFileMutation.TimestampChangedSameLength)
        {
            expectedPostMutationContent = "ABCDEFGHIJ";
            File.WriteAllText(targetFile, expectedPostMutationContent);
            File.SetLastWriteTimeUtc(targetFile, plannedItem.LastWriteTimeUtc.AddMinutes(5));
        }
        else
        {
            expectedPostMutationContent = "1234567890-GROWN-PAYLOAD";
            File.WriteAllText(targetFile, expectedPostMutationContent);
            File.SetLastWriteTimeUtc(targetFile, plannedItem.LastWriteTimeUtc);
        }

        PlanExecutor executor = new(
            fileSystem,
            processInspector,
            new StubToolCommandRunner(),
            timeProvider);
        ApplyAuditReport report = executor.Execute(plan, config, Path.Combine(sandbox.StatePath, "plan.json"));

        Assert.False(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        AgeDeleteAuditOutcome outcome = Assert.Single(
            report.AgeDeleteOutcomes,
            item => string.Equals(item.Path, targetFile, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.SkippedModified, outcome.Status);

        Assert.True(File.Exists(targetFile));
        Assert.Equal(expectedPostMutationContent, File.ReadAllText(targetFile));
    }

    [Fact]
    public void Execute_DescendantFileModifiedInsidePlannedDirectory_SkipsDirectoryAndPreservesContents()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        string vsDir = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "1a2b3c4d.bin"));
        string installerFile = sandbox.CreateFile(
            Path.Combine(vsDir, "vs_installer.exe"),
            "installer-v1",
            StaleTimestampUtc);
        string descendantFile = sandbox.CreateFile(
            Path.Combine(vsDir, "sub", "payload.dat"),
            "original-descendant",
            StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(Path.Combine(vsDir, "sub"), StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(vsDir, StaleTimestampUtc);

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.Contains(plan.AgeDeleteItems, item =>
            string.Equals(item.Path, vsDir, StringComparison.OrdinalIgnoreCase));

        // Mutate the descendant while keeping parent directory write time identical to the plan snapshot.
        File.WriteAllText(descendantFile, "updated-descendant-after-plan");
        File.SetLastWriteTimeUtc(descendantFile, FixedNowUtc.AddMinutes(-1).UtcDateTime);
        sandbox.SetDirectoryWriteTimeUtc(vsDir, StaleTimestampUtc);

        PlanExecutor executor = new(
            fileSystem,
            processInspector,
            new StubToolCommandRunner(),
            timeProvider);
        ApplyAuditReport report = executor.Execute(plan, config, Path.Combine(sandbox.StatePath, "plan.json"));

        Assert.False(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        AgeDeleteAuditOutcome outcome = Assert.Single(
            report.AgeDeleteOutcomes,
            item => string.Equals(item.Path, vsDir, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.SkippedModified, outcome.Status);

        Assert.True(Directory.Exists(vsDir));
        Assert.True(File.Exists(installerFile));
        Assert.True(File.Exists(descendantFile));
        Assert.Equal("updated-descendant-after-plan", File.ReadAllText(descendantFile));
    }
}
