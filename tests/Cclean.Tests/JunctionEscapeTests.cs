using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Scanning;
using Cclean.Storage;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class JunctionEscapeTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Fact]
    public void Scan_TempWithNestedDirectAndLoopJunctions_TerminatesAndExcludesVictimBytes()
    {
        using IsolatedSandbox sandbox = new();
        JunctionLayout layout = BuildAdversarialJunctionLayout(sandbox);
        FilesystemScanner scanner = new(new WindowsFileSystemBoundary(), new FixedTimeProvider(FixedNowUtc));

        ScanOutcome outcome = scanner.Scan(new FilesystemScanRequest(
            sandbox.TempPath,
            MaxDepth: 6,
            KnownScanRoots: [sandbox.TempPath],
            MachineName: "TESTHOST"));

        long expectedLocalBytes = new FileInfo(layout.InstallerExePath).Length
            + new FileInfo(layout.LocalNormalFilePath).Length;

        Assert.Equal(expectedLocalBytes, outcome.Metadata.TotalBytes);
        Assert.Equal(2, outcome.Metadata.TotalFiles);
        Assert.DoesNotContain(outcome.Entries, entry =>
            entry.Path.Contains("victim", StringComparison.OrdinalIgnoreCase)
            || entry.Path.Contains("nested-escape", StringComparison.OrdinalIgnoreCase)
            || entry.Path.Contains("direct-escape", StringComparison.OrdinalIgnoreCase)
            || entry.Path.Contains("loop-back", StringComparison.OrdinalIgnoreCase));
        AssertVictimUntouched(layout);
    }

    [Fact]
    public void PlanSafe_TempWithNestedAndDirectJunctions_ExcludesTargetsAndRecordsReparseSkips()
    {
        using IsolatedSandbox sandbox = new();
        JunctionLayout layout = BuildAdversarialJunctionLayout(sandbox);
        WindowsFileSystemBoundary fileSystem = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);
        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            new FixedTimeProvider(FixedNowUtc));

        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.DoesNotContain(plan.AgeDeleteItems, item =>
            string.Equals(item.Path, layout.VsInstallerDirPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Path, layout.DirectJunctionPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Path, layout.LoopParentDirPath, StringComparison.OrdinalIgnoreCase));

        Assert.Contains(plan.SkippedCandidates, skipped =>
            string.Equals(skipped.Path, layout.VsInstallerDirPath, StringComparison.OrdinalIgnoreCase)
            && skipped.ReasonCode == nameof(PathGuardStatus.RejectedReparsePoint));

        Assert.Contains(plan.SkippedCandidates, skipped =>
            string.Equals(skipped.Path, layout.DirectJunctionPath, StringComparison.OrdinalIgnoreCase)
            && skipped.ReasonCode == nameof(PathGuardStatus.RejectedReparsePoint));

        AssertVictimUntouched(layout);
    }

    [Fact]
    public void Execute_HandCraftedItemsTargetingNestedAndDirectJunctions_HardRejectsAndPreservesVictim()
    {
        using IsolatedSandbox sandbox = new();
        JunctionLayout layout = BuildAdversarialJunctionLayout(sandbox);
        WindowsFileSystemBoundary fileSystem = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);
        PlanExecutor executor = new(
            fileSystem,
            new StubProcessInspector(),
            new StubToolCommandRunner(),
            new FixedTimeProvider(FixedNowUtc));

        CleanupPlan handCraftedPlan = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = config.Machine.MachineName,
            ProfileName = config.Machine.ProfileName,
            DevCacheRoot = config.Machine.DevCacheRoot,
            TargetDrive = config.TargetDrive,
            Tier = PlanTier.Safe,
            AgeDeleteItems =
            [
                new AgeDeleteItem
                {
                    RuleId = "vs-installer-temp-dirs",
                    Path = layout.VsInstallerDirPath,
                    EntryKind = TargetEntryKind.Directory,
                    SizeBytes = new FileInfo(layout.InstallerExePath).Length,
                    FileCount = 1,
                    LastWriteTimeUtc = StaleTimestampUtc,
                    MaxDescendantWriteTimeUtc = StaleTimestampUtc,
                    NestedReparsePointsVerified = 0
                },
                new AgeDeleteItem
                {
                    RuleId = "empty-temp-dirs",
                    Path = layout.DirectJunctionPath,
                    EntryKind = TargetEntryKind.Directory,
                    SizeBytes = 0,
                    FileCount = 0,
                    LastWriteTimeUtc = StaleTimestampUtc,
                    MaxDescendantWriteTimeUtc = StaleTimestampUtc,
                    NestedReparsePointsVerified = 0
                }
            ],
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

        string planPath = Path.Combine(sandbox.StatePath, "crafted-junction-plan.json");
        ApplyAuditReport report = executor.Execute(handCraftedPlan, config, planPath);

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(2, report.RejectedCount);
        Assert.All(report.AgeDeleteOutcomes, outcome =>
            Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status));
        AssertVictimUntouched(layout);
    }

    private static JunctionLayout BuildAdversarialJunctionLayout(IsolatedSandbox sandbox)
    {
        string victimRootFile = sandbox.CreateFile(
            Path.Combine(sandbox.VictimPath, "important-root.txt"),
            "VICTIM-ROOT-PAYLOAD-DO-NOT-DELETE",
            StaleTimestampUtc);
        string victimNestedFile = sandbox.CreateFile(
            Path.Combine(sandbox.VictimPath, "deep", "important-nested.txt"),
            new string('V', 4096),
            StaleTimestampUtc);

        string vsDir = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "abcd1234.tmp"));
        string installerExe = sandbox.CreateFile(
            Path.Combine(vsDir, "vs_installer.exe"),
            "stub-installer-binary",
            StaleTimestampUtc);
        sandbox.CreateJunction(Path.Combine(vsDir, "nested-escape"), sandbox.VictimPath);
        sandbox.SetDirectoryWriteTimeUtc(vsDir, StaleTimestampUtc);

        string directJunction = sandbox.CreateJunction(
            Path.Combine(sandbox.TempPath, "direct-escape"),
            sandbox.VictimPath);

        string loopParent = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "loop-parent"));
        sandbox.CreateJunction(Path.Combine(loopParent, "loop-back"), loopParent);
        sandbox.SetDirectoryWriteTimeUtc(loopParent, StaleTimestampUtc);

        string localNormalFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "keep-note.txt"),
            "ordinary-temp-note",
            StaleTimestampUtc);

        return new JunctionLayout(
            vsDir,
            installerExe,
            directJunction,
            loopParent,
            localNormalFile,
            victimRootFile,
            victimNestedFile);
    }

    private static void AssertVictimUntouched(JunctionLayout layout)
    {
        Assert.True(File.Exists(layout.VictimRootFilePath));
        Assert.True(File.Exists(layout.VictimNestedFilePath));
        Assert.Equal("VICTIM-ROOT-PAYLOAD-DO-NOT-DELETE", File.ReadAllText(layout.VictimRootFilePath));
        Assert.Equal(new string('V', 4096), File.ReadAllText(layout.VictimNestedFilePath));
    }

    private sealed record JunctionLayout(
        string VsInstallerDirPath,
        string InstallerExePath,
        string DirectJunctionPath,
        string LoopParentDirPath,
        string LocalNormalFilePath,
        string VictimRootFilePath,
        string VictimNestedFilePath);
}
