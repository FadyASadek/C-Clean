using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class LockedFileTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Fact]
    public void Execute_LockedFileAmongUnlockedSiblings_SkipsLockedAndDeletesUnlockedFiles()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        string unlockedFirst = sandbox.CreateFile(Path.Combine(sandbox.TempPath, "a-unlocked.tmp"), "first", StaleTimestampUtc);
        string lockedMiddle = sandbox.CreateFile(Path.Combine(sandbox.TempPath, "b-locked.tmp"), "locked", StaleTimestampUtc);
        string unlockedLast = sandbox.CreateFile(Path.Combine(sandbox.TempPath, "c-unlocked.tmp"), "last", StaleTimestampUtc);

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.Equal(3, plan.AgeDeleteItems.Count);

        ApplyAuditReport report;
        using (FileStream exclusiveLock = new(lockedMiddle, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            PlanExecutor executor = new(
                fileSystem,
                processInspector,
                new StubToolCommandRunner(),
                timeProvider);
            report = executor.Execute(plan, config, Path.Combine(sandbox.StatePath, "locked-siblings-plan.json"));
        }

        Assert.False(report.HasHardRejections);
        Assert.Equal(2, report.DeletedCount);
        Assert.Equal(1, report.LockedEntriesCount);

        AgeDeleteAuditOutcome lockedOutcome = Assert.Single(
            report.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, lockedMiddle, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.SkippedLocked, lockedOutcome.Status);
        Assert.Equal(1, lockedOutcome.LockedEntriesCount);

        AgeDeleteAuditOutcome firstOutcome = Assert.Single(
            report.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, unlockedFirst, StringComparison.OrdinalIgnoreCase));
        AgeDeleteAuditOutcome lastOutcome = Assert.Single(
            report.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, unlockedLast, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.Deleted, firstOutcome.Status);
        Assert.Equal(AuditActionStatus.Deleted, lastOutcome.Status);

        Assert.False(File.Exists(unlockedFirst));
        Assert.True(File.Exists(lockedMiddle));
        Assert.False(File.Exists(unlockedLast));
    }

    [Fact]
    public void Execute_LockedFileInsidePlannedDirectory_DeletesUnlockedSiblingsAndSubsequentPlanItem()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(fileSystem);

        string vsDir = sandbox.CreateDirectory(Path.Combine(sandbox.TempPath, "cafe1234.dir"));
        string installerExe = sandbox.CreateFile(Path.Combine(vsDir, "vs_installer.exe"), "installer", StaleTimestampUtc);
        string unlockedInsideA = sandbox.CreateFile(Path.Combine(vsDir, "a-sibling.bin"), "alpha", StaleTimestampUtc);
        string lockedInside = sandbox.CreateFile(Path.Combine(vsDir, "m-locked.bin"), "held-open", StaleTimestampUtc);
        string unlockedInsideB = sandbox.CreateFile(Path.Combine(vsDir, "z-sibling.bin"), "omega", StaleTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(vsDir, StaleTimestampUtc);

        string subsequentCleanableFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "after-dir-cleanup.tmp"),
            "subsequent-item",
            StaleTimestampUtc);

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            timeProvider);
        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.Equal(2, plan.AgeDeleteItems.Count);
        Assert.Equal(vsDir, plan.AgeDeleteItems[0].Path, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(subsequentCleanableFile, plan.AgeDeleteItems[1].Path, StringComparer.OrdinalIgnoreCase);

        ApplyAuditReport report;
        using (FileStream exclusiveLock = new(lockedInside, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            PlanExecutor executor = new(
                fileSystem,
                processInspector,
                new StubToolCommandRunner(),
                timeProvider);
            report = executor.Execute(plan, config, Path.Combine(sandbox.StatePath, "locked-dir-plan.json"));
        }

        Assert.False(report.HasHardRejections);
        Assert.True(report.LockedEntriesCount >= 1);
        Assert.Equal(1, report.DeletedCount);

        AgeDeleteAuditOutcome dirOutcome = Assert.Single(
            report.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, vsDir, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.SkippedLocked, dirOutcome.Status);
        Assert.True(dirOutcome.LockedEntriesCount >= 1);

        AgeDeleteAuditOutcome subsequentOutcome = Assert.Single(
            report.AgeDeleteOutcomes,
            outcome => string.Equals(outcome.Path, subsequentCleanableFile, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AuditActionStatus.Deleted, subsequentOutcome.Status);

        Assert.False(File.Exists(installerExe));
        Assert.False(File.Exists(unlockedInsideA));
        Assert.False(File.Exists(unlockedInsideB));
        Assert.True(File.Exists(lockedInside));
        Assert.False(File.Exists(subsequentCleanableFile));
    }
}
