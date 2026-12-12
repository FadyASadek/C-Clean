using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Safety;
using Cclean.Scanning;
using Cclean.Storage;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class CloudPlaceholderTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Theory]
    [InlineData(FileAttributeFlags.RecallOnDataAccessMask)]
    [InlineData(FileAttributeFlags.RecallOnOpenMask)]
    [InlineData(FileAttributeFlags.OfflineMask)]
    public void Scan_CloudTaggedFile_SkipsWithoutOpeningHandleAndExcludesBytes(int cloudAttributeMask)
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();

        string localFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.TempPath, "local-data.bin"),
            byteCount: 256,
            StaleTimestampUtc);
        string cloudFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.TempPath, "onedrive-placeholder.tmp"),
            byteCount: 8192,
            StaleTimestampUtc);
        boundary.OverlayAttributes(cloudFile, cloudAttributeMask);

        FilesystemScanner scanner = new(boundary, new FixedTimeProvider(FixedNowUtc));
        ScanOutcome outcome = scanner.Scan(new FilesystemScanRequest(
            sandbox.TempPath,
            MaxDepth: 4,
            KnownScanRoots: [sandbox.TempPath],
            MachineName: "TESTHOST"));

        Assert.Equal(1, outcome.Metadata.SkippedCloudCount);
        Assert.Equal(256, outcome.Metadata.TotalBytes);
        Assert.Equal(1, outcome.Metadata.TotalFiles);
        Assert.Equal(0, boundary.CountHandleOpenCallsFor(cloudFile));
        Assert.Equal(0, boundary.CountDeleteCallsFor(cloudFile));
        Assert.True(File.Exists(localFile));
        Assert.True(File.Exists(cloudFile));
    }

    [Theory]
    [InlineData(FileAttributeFlags.RecallOnDataAccessMask)]
    [InlineData(FileAttributeFlags.RecallOnOpenMask)]
    [InlineData(FileAttributeFlags.OfflineMask)]
    public void PlanSafe_StaleCloudTaggedTempFile_SkipsAndNeverOpensHandle(int cloudAttributeMask)
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(boundary);

        string cloudFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.TempPath, "stale-cloud.tmp"),
            byteCount: 4096,
            StaleTimestampUtc);
        boundary.OverlayAttributes(cloudFile, cloudAttributeMask);
        boundary.ClearRecordedCalls();

        StubProcessInspector processInspector = new();
        PlanGenerator generator = new(
            boundary,
            processInspector,
            new WslAdvisor(boundary, processInspector),
            new FixedTimeProvider(FixedNowUtc));

        CleanupPlan plan = generator.Generate(config, PlanTier.Safe);

        Assert.DoesNotContain(plan.AgeDeleteItems, item =>
            string.Equals(item.Path, cloudFile, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.SkippedCandidates, skipped =>
            string.Equals(skipped.Path, cloudFile, StringComparison.OrdinalIgnoreCase)
            && skipped.ReasonCode == nameof(PathGuardStatus.RejectedCloudPlaceholder));
        Assert.Equal(0, boundary.CountHandleOpenCallsFor(cloudFile));
        Assert.Equal(0, boundary.CountDeleteCallsFor(cloudFile));
    }

    [Theory]
    [InlineData(FileAttributeFlags.RecallOnDataAccessMask)]
    [InlineData(FileAttributeFlags.RecallOnOpenMask)]
    [InlineData(FileAttributeFlags.OfflineMask)]
    public void Execute_HandCraftedCloudTaggedItem_HardRejectsWithZeroHandleOrDeleteCalls(int cloudAttributeMask)
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new();
        ResolvedConfig config = sandbox.BuildResolvedConfig(boundary);

        string cloudFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "crafted-cloud.tmp"),
            "CLOUD-PLACEHOLDER-BODY",
            StaleTimestampUtc);
        FileInfo liveInfo = new(cloudFile);
        boundary.OverlayAttributes(cloudFile, cloudAttributeMask);
        boundary.ClearRecordedCalls();

        CleanupPlan handCraftedPlan = CreateSingleFilePlan(config, cloudFile, liveInfo.Length, liveInfo.LastWriteTimeUtc);
        PlanExecutor executor = new(
            boundary,
            new StubProcessInspector(),
            new StubToolCommandRunner(),
            new FixedTimeProvider(FixedNowUtc));

        ApplyAuditReport report = executor.Execute(
            handCraftedPlan,
            config,
            Path.Combine(sandbox.StatePath, "crafted-cloud-plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        AgeDeleteAuditOutcome outcome = Assert.Single(report.AgeDeleteOutcomes);
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status);
        Assert.Equal(0, boundary.CountHandleOpenCallsFor(cloudFile));
        Assert.Equal(0, boundary.CountDeleteCallsFor(cloudFile));
        Assert.True(File.Exists(cloudFile));
        Assert.Equal("CLOUD-PLACEHOLDER-BODY", File.ReadAllText(cloudFile));
    }

    [Fact]
    public void RealNtfsOfflineAttribute_SkippedAcrossScanPlanAndExecuteWithoutDeletion()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary realBoundary = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);
        ResolvedConfig config = sandbox.BuildResolvedConfig(realBoundary);

        string offlineFile = sandbox.CreateFile(
            Path.Combine(sandbox.TempPath, "real-ntfs-offline.tmp"),
            "REAL-OFFLINE-NTFS-DATA",
            StaleTimestampUtc);
        FileInfo preAttrInfo = new(offlineFile);
        File.SetAttributes(offlineFile, File.GetAttributes(offlineFile) | FileAttributes.Offline);

        Assert.True(realBoundary.TryGetRawAttributes(offlineFile, out int rawAttrs));
        Assert.True(FileAttributeFlags.IsCloudPlaceholder(rawAttrs));

        ScanOutcome scanOutcome = new FilesystemScanner(realBoundary, timeProvider).Scan(
            new FilesystemScanRequest(sandbox.TempPath, 4, [sandbox.TempPath], "TESTHOST"));
        Assert.Equal(1, scanOutcome.Metadata.SkippedCloudCount);
        Assert.Equal(0, scanOutcome.Metadata.TotalBytes);

        StubProcessInspector processInspector = new();
        CleanupPlan plan = new PlanGenerator(
            realBoundary,
            processInspector,
            new WslAdvisor(realBoundary, processInspector),
            timeProvider).Generate(config, PlanTier.Safe);

        Assert.DoesNotContain(plan.AgeDeleteItems, item =>
            string.Equals(item.Path, offlineFile, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.SkippedCandidates, skipped =>
            string.Equals(skipped.Path, offlineFile, StringComparison.OrdinalIgnoreCase)
            && skipped.ReasonCode == nameof(PathGuardStatus.RejectedCloudPlaceholder));

        CleanupPlan handCraftedPlan = CreateSingleFilePlan(config, offlineFile, preAttrInfo.Length, preAttrInfo.LastWriteTimeUtc);
        ApplyAuditReport report = new PlanExecutor(
            realBoundary,
            processInspector,
            new StubToolCommandRunner(),
            timeProvider).Execute(handCraftedPlan, config, Path.Combine(sandbox.StatePath, "offline-plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(AuditActionStatus.RejectedByGuardrail, Assert.Single(report.AgeDeleteOutcomes).Status);
        Assert.True(File.Exists(offlineFile));
    }

    private static CleanupPlan CreateSingleFilePlan(
        ResolvedConfig config,
        string filePath,
        long sizeBytes,
        DateTime lastWriteUtc) =>
        new()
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
                    RuleId = "stale-temp-files",
                    Path = filePath,
                    EntryKind = TargetEntryKind.File,
                    SizeBytes = sizeBytes,
                    FileCount = 1,
                    LastWriteTimeUtc = lastWriteUtc,
                    MaxDescendantWriteTimeUtc = lastWriteUtc,
                    NestedReparsePointsVerified = 0
                }
            ],
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };
}
