using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cclean.Boundaries;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Serialization;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class RecycleBinAndMaintenanceV4Tests
{
    private const int Version1MetadataLength = 544;
    private const int Version2HeaderLength = 28;
    private const int MaxVersion2PathChars = 32_768;
    private const int OversizedMetadataFileBytes = 65_538;

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Theory]
    [InlineData("version-1-vista-win7")]
    [InlineData("version-2-with-nul")]
    [InlineData("version-2-omitted-trailing-nul")]
    public void TryParseRecycleBinMetadataFile_ValidVersion1AndVersion2Payloads_ParsesSizeTimestampAndPath(
        string formatVariant)
    {
        DateTime expectedDeletedAtUtc = FixedNowUtc.AddDays(-35).UtcDateTime;
        const long expectedSizeBytes = 123_456L;
        const string expectedOriginalPath = @"C:\Users\Alex\Documents\quarterly-report.pdf";

        byte[] bytes = formatVariant switch
        {
            "version-1-vista-win7" => BuildVersion1MetadataBytes(
                expectedSizeBytes,
                expectedDeletedAtUtc,
                expectedOriginalPath,
                fillTrailingGarbageAfterNull: true),
            "version-2-with-nul" => BuildVersion2MetadataBytes(
                expectedSizeBytes,
                expectedDeletedAtUtc,
                expectedOriginalPath,
                omitTrailingNulBytes: false),
            "version-2-omitted-trailing-nul" => BuildVersion2MetadataBytes(
                expectedSizeBytes,
                expectedDeletedAtUtc,
                expectedOriginalPath,
                omitTrailingNulBytes: true),
            _ => throw new ArgumentOutOfRangeException(nameof(formatVariant), formatVariant, "Unsupported test variant.")
        };

        bool parsed = RecycleBinAgedService.TryParseRecycleBinMetadataFile(
            bytes,
            out long actualSizeBytes,
            out DateTime actualDeletedAtUtc,
            out string actualOriginalPath);

        Assert.True(parsed);
        Assert.Equal(expectedSizeBytes, actualSizeBytes);
        Assert.Equal(expectedDeletedAtUtc, actualDeletedAtUtc);
        Assert.Equal(expectedOriginalPath, actualOriginalPath);
    }

    [Theory]
    [InlineData("unknown-version")]
    [InlineData("truncated-header")]
    [InlineData("version-2-truncated-path")]
    [InlineData("negative-size")]
    [InlineData("zero-filetime")]
    [InlineData("invalid-filetime-overflow")]
    [InlineData("version-1-empty-path")]
    [InlineData("version-2-zero-char-count")]
    [InlineData("version-2-whitespace-path")]
    [InlineData("version-2-oversized-path")]
    public void TryParseRecycleBinMetadataFile_InvalidOrCorruptPayloads_ReturnsFalseAndClearsOutputs(
        string corruptionCase)
    {
        byte[] payload = BuildCorruptMetadataBytes(corruptionCase);

        bool parsed = RecycleBinAgedService.TryParseRecycleBinMetadataFile(
            payload,
            out long originalSizeBytes,
            out DateTime deletedAtUtc,
            out string originalPath);

        Assert.False(parsed);
        Assert.Equal(0L, originalSizeBytes);
        Assert.Equal(default(DateTime), deletedAtUtc);
        Assert.Equal(string.Empty, originalPath);
    }

    [Fact]
    public void RecycleBinAgedService_InspectAndCleanSystemDrive_DeletesOnlyAgedPairsAndPreservesRecentAndTop5Order()
    {
        using IsolatedSandbox sandbox = new();
        string sidFolder = sandbox.CreateDirectory(
            Path.Combine(sandbox.RootPath, "$Recycle.Bin", "S-1-5-21-1000-2000-3000-1001"));

        string agedFileMeta = Path.Combine(sidFolder, "$IAGED01.log");
        string agedFilePayload = sandbox.CreateFileWithSize(
            Path.Combine(sidFolder, "$RAGED01.log"),
            4_096,
            FixedNowUtc.AddDays(-35).UtcDateTime);
        WriteSandboxBytes(
            sandbox,
            agedFileMeta,
            BuildVersion2MetadataBytes(4_096L, FixedNowUtc.AddDays(-35).UtcDateTime, @"C:\Users\Alex\aged-file.log"));

        string agedDirMeta = Path.Combine(sidFolder, "$IAGED02");
        string agedDirPayload = sandbox.CreateDirectory(Path.Combine(sidFolder, "$RAGED02"));
        sandbox.CreateFileWithSize(
            Path.Combine(agedDirPayload, "nested", "chunk-a.bin"),
            2_048,
            FixedNowUtc.AddDays(-45).UtcDateTime);
        sandbox.CreateFileWithSize(
            Path.Combine(agedDirPayload, "nested", "deep", "chunk-b.bin"),
            3_072,
            FixedNowUtc.AddDays(-45).UtcDateTime);
        WriteSandboxBytes(
            sandbox,
            agedDirMeta,
            BuildVersion1MetadataBytes(0L, FixedNowUtc.AddDays(-45).UtcDateTime, @"C:\Users\Alex\aged-folder"));

        string oversizedMeta = Path.Combine(sidFolder, "$IOVERSIZED");
        string oversizedPayload = sandbox.CreateFile(
            Path.Combine(sidFolder, "$ROVERSIZED"),
            "KEEP-OVERSIZED-METADATA-PAIR");
        byte[] oversizedMetadataBytes = new byte[OversizedMetadataFileBytes];
        BuildVersion1MetadataBytes(1_024L, FixedNowUtc.AddDays(-40).UtcDateTime, @"C:\Users\Alex\oversized.dat")
            .CopyTo(oversizedMetadataBytes, 0);
        WriteSandboxBytes(sandbox, oversizedMeta, oversizedMetadataBytes);

        (string Suffix, string OriginalPath, DateTime DeletedAtUtc, string Content)[] recentItems =
        [
            ("REC01", @"C:\Users\Alex\newest-1h.png", FixedNowUtc.AddHours(-1).UtcDateTime, "KEEP-1H"),
            ("REC02", @"C:\Users\Alex\recent-1d.xlsx", FixedNowUtc.AddDays(-1).UtcDateTime, "KEEP-1D"),
            ("REC03", @"C:\Users\Alex\recent-2d.pptx", FixedNowUtc.AddDays(-2).UtcDateTime, "KEEP-2D"),
            ("REC04", @"C:\Users\Alex\recent-5d.docx", FixedNowUtc.AddDays(-5).UtcDateTime, "KEEP-5D"),
            ("REC05", @"C:\Users\Alex\recent-10d.zip", FixedNowUtc.AddDays(-10).UtcDateTime, "KEEP-10D"),
            ("REC06", @"C:\Users\Alex\recent-29d.pdf", FixedNowUtc.AddDays(-29).UtcDateTime, "KEEP-29D")
        ];

        List<(string MetaPath, string PayloadPath, string ExpectedContent)> seededRecentPairs = [];
        foreach ((string suffix, string originalPath, DateTime deletedAtUtc, string content) in recentItems)
        {
            string metaPath = Path.Combine(sidFolder, "$I" + suffix);
            string payloadPath = sandbox.CreateFile(Path.Combine(sidFolder, "$R" + suffix), content, deletedAtUtc);
            WriteSandboxBytes(
                sandbox,
                metaPath,
                BuildVersion2MetadataBytes(content.Length, deletedAtUtc, originalPath));
            seededRecentPairs.Add((metaPath, payloadPath, content));
        }

        RecycleBinAgedService service = new(
            new WindowsFileSystemBoundary(),
            new FixedTimeProvider(FixedNowUtc),
            _ => sidFolder);

        const long expectedAgedBytes = 4_096L + 2_048L + 3_072L;
        string[] expectedTop5Names =
        [
            "newest-1h.png",
            "recent-1d.xlsx",
            "recent-2d.pptx",
            "recent-5d.docx",
            "recent-10d.zip"
        ];

        RecycleBinAgedScanSnapshot snapshot = service.InspectSystemDrive(@"C:\", TimeSpan.FromDays(30));

        Assert.Equal(2L, snapshot.AgedItemCount);
        Assert.Equal(expectedAgedBytes, snapshot.AgedSizeBytes);
        Assert.Equal(5, snapshot.RecentOriginalFileNames.Count);
        Assert.Equal<string>(expectedTop5Names, snapshot.RecentOriginalFileNames);

        RecycleBinAgedCleanOutcome outcome = service.CleanAgedSystemDrive(@"C:\", TimeSpan.FromDays(30));

        Assert.Equal(2, outcome.DeletedCount);
        Assert.Equal(expectedAgedBytes, outcome.BytesFreed);
        Assert.Equal(0, outcome.LockedSkippedCount);
        Assert.Equal(0, outcome.GuardrailRejectedCount);

        Assert.False(File.Exists(agedFileMeta));
        Assert.False(File.Exists(agedFilePayload));
        Assert.False(File.Exists(agedDirMeta));
        Assert.False(Directory.Exists(agedDirPayload));

        foreach ((string metaPath, string payloadPath, string expectedContent) in seededRecentPairs)
        {
            Assert.True(File.Exists(metaPath));
            Assert.True(File.Exists(payloadPath));
            Assert.Equal(expectedContent, File.ReadAllText(payloadPath));
        }

        Assert.True(File.Exists(oversizedMeta));
        Assert.True(File.Exists(oversizedPayload));
        Assert.Equal("KEEP-OVERSIZED-METADATA-PAIR", File.ReadAllText(oversizedPayload));

        RecycleBinAgedScanSnapshot afterCleanSnapshot = service.InspectSystemDrive(@"C:\", TimeSpan.FromDays(30));
        Assert.Equal(0L, afterCleanSnapshot.AgedItemCount);
        Assert.Equal(0L, afterCleanSnapshot.AgedSizeBytes);
        Assert.Equal<string>(expectedTop5Names, afterCleanSnapshot.RecentOriginalFileNames);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"D:\")]
    [InlineData(@"E:\")]
    [InlineData(@"C:\Windows")]
    public void RecycleBinAgedService_NonSystemDriveOrMalformedRoot_ThrowsArgumentExceptionWithoutTouchingDisk(
        string? badRoot)
    {
        int resolverInvocations = 0;
        RecycleBinAgedService service = new(
            new SystemDriveForbiddenFileSystemBoundary(),
            new FixedTimeProvider(FixedNowUtc),
            _ =>
            {
                resolverInvocations++;
                return null;
            });

        Assert.Throws<ArgumentException>(() => service.InspectSystemDrive(badRoot!, TimeSpan.FromDays(30)));
        Assert.Throws<ArgumentException>(() => service.CleanAgedSystemDrive(badRoot!, TimeSpan.FromDays(30)));
        Assert.Equal(0, resolverInvocations);
    }

    [Fact]
    public void RecycleBinAgedService_AgedJunctionPayloadEscapingRecycleBin_RejectsByGuardrailAndPreservesSentinelAndMetadata()
    {
        using IsolatedSandbox sandbox = new();
        string sidFolder = sandbox.CreateDirectory(
            Path.Combine(sandbox.RootPath, "$Recycle.Bin", "S-1-5-21-9000-1001"));
        string sentinelDirectory = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "outside-sentinel"));
        string sentinelFile = sandbox.CreateFile(
            Path.Combine(sentinelDirectory, "protected.txt"),
            "SENTINEL-MUST-REMAIN-UNTOUCHED",
            FixedNowUtc.AddDays(-60).UtcDateTime);

        string payloadJunction = sandbox.CreateJunction(Path.Combine(sidFolder, "$RJUNCT1"), sentinelDirectory);
        string metadataPath = Path.Combine(sidFolder, "$IJUNCT1");
        WriteSandboxBytes(
            sandbox,
            metadataPath,
            BuildVersion2MetadataBytes(
                4_096L,
                FixedNowUtc.AddDays(-45).UtcDateTime,
                @"C:\Users\Alex\escaped-junction-folder"));

        RecycleBinAgedService service = new(
            new WindowsFileSystemBoundary(),
            new FixedTimeProvider(FixedNowUtc),
            _ => sidFolder);

        RecycleBinAgedScanSnapshot snapshot = service.InspectSystemDrive(@"C:\", TimeSpan.FromDays(30));
        Assert.Equal(0L, snapshot.AgedItemCount);
        Assert.Equal(0L, snapshot.AgedSizeBytes);

        RecycleBinAgedCleanOutcome outcome = service.CleanAgedSystemDrive(@"C:\", TimeSpan.FromDays(30));

        Assert.True(outcome.GuardrailRejectedCount >= 1);
        Assert.Equal(0, outcome.DeletedCount);
        Assert.Equal(0L, outcome.BytesFreed);
        Assert.True(File.Exists(sentinelFile));
        Assert.Equal("SENTINEL-MUST-REMAIN-UNTOUCHED", File.ReadAllText(sentinelFile));
        Assert.True(File.Exists(metadataPath));
        Assert.True(Directory.Exists(payloadJunction));
    }

    [Fact]
    public async Task PortableCleanupEngine_ScanAsync_ClassifiesSmartCleanSafeAndHibernationMetadata()
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        string roamingAppData = environment.EnvironmentVariables["APPDATA"];

        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data", "c.bin"),
            1_024,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "e.bin"),
            1_024,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "BraveSoftware", "Brave-Browser", "User Data", "Default", "Cache", "Cache_Data", "b.bin"),
            1_024,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Mozilla", "Firefox", "Profiles", "abc.default", "cache2", "f.bin"),
            1_024,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "NVIDIA", "DXCache", "shader.bin"),
            2_048,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(roamingAppData, "Code", "Cache", "Cache_Data", "vs.bin"),
            2_048,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "npm-cache", "pkg.tgz"),
            2_048,
            StaleTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "Windows.old", "Windows", "explorer.exe"),
            4_096,
            StaleTimestampUtc);
        sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Windows", "WinSxS"));
        sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "EmptyOrphanFolder"));

        const long expectedHibernationBytes = 16_384L;
        string hiberfilPath = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "hiberfil.sys"),
            (int)expectedHibernationBytes,
            StaleTimestampUtc);

        PortableCleanupEngine engine = CreateEngine(sandbox, environment);

        PortableScanResult scanWithHiberfil = await engine.ScanAsync();

        string[] expectedSmartCleanSafeIds =
        [
            PortableCategoryIds.TempFiles,
            PortableCategoryIds.CrashReports,
            PortableCategoryIds.BrowserChrome,
            PortableCategoryIds.BrowserEdge,
            PortableCategoryIds.BrowserBrave,
            PortableCategoryIds.BrowserFirefox,
            PortableCategoryIds.AppCaches,
            PortableCategoryIds.GpuDriverCaches,
            PortableCategoryIds.CreatorWorkCaches,
            PortableCategoryIds.WindowsUpdateCache
        ];

        foreach (string categoryId in expectedSmartCleanSafeIds)
        {
            PortableCategoryScanItem category = FindCategory(scanWithHiberfil, categoryId);
            Assert.True(category.IsSmartCleanSafe, $"Expected '{categoryId}' to be SmartCleanSafe.");
        }

        string[] expectedNonSmartCleanSafeIds =
        [
            PortableCategoryIds.RecycleBin,
            PortableCategoryIds.RecycleBinAged,
            PortableCategoryIds.DevCaches,
            PortableCategoryIds.WindowsOld,
            PortableCategoryIds.DismWinSxS,
            PortableCategoryIds.EmptyRootOrphans
        ];

        foreach (string categoryId in expectedNonSmartCleanSafeIds)
        {
            PortableCategoryScanItem category = FindCategory(scanWithHiberfil, categoryId);
            Assert.False(category.IsSmartCleanSafe, $"Expected '{categoryId}' NOT to be SmartCleanSafe.");
        }

        PortableCategoryScanItem fullRecycleBin = FindCategory(scanWithHiberfil, PortableCategoryIds.RecycleBin);
        Assert.False(fullRecycleBin.IsVisible);

        PortableCategoryScanItem agedRecycleBin = FindCategory(scanWithHiberfil, PortableCategoryIds.RecycleBinAged);
        Assert.True(agedRecycleBin.IsVisible);
        Assert.False(agedRecycleBin.CheckedByDefault);

        Assert.True(scanWithHiberfil.IsHibernationEnabled);
        Assert.Equal(expectedHibernationBytes, scanWithHiberfil.HibernationFileBytes);

        File.Delete(hiberfilPath);

        PortableScanResult scanWithoutHiberfil = await engine.ScanAsync();
        Assert.False(scanWithoutHiberfil.IsHibernationEnabled);
        Assert.Equal(0L, scanWithoutHiberfil.HibernationFileBytes);
    }

    [Fact]
    public async Task PortableCleanupEngine_ScanAsyncOnSystemDrive_PopulatesRecycleBinDetailsAndAgedVisibilityWithoutTouchingCDrive()
    {
        using IsolatedSandbox sandbox = new();
        SystemDriveForbiddenFileSystemBoundary fileSystem = new();
        StubRecycleBinBoundary recycleBin = new(sizeBytes: 98_304L, itemCount: 12L);
        string[] expectedRecentNames = ["photo.jpg", "invoice.pdf", "notes.txt"];
        StubRecycleBinAgedInspector agedInspector = new(
            new RecycleBinAgedScanSnapshot(
                AgedSizeBytes: 32_768L,
                AgedItemCount: 4L,
                RecentOriginalFileNames: expectedRecentNames,
                AgedEntries: []));
        StubSystemEnvironmentBoundary environment = CreateSystemDriveRedirectedEnvironment(sandbox, isElevated: true);

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            environment,
            fileSystem: fileSystem,
            recycleBin: recycleBin,
            recycleBinAgedInspector: agedInspector);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem fullBin = FindCategory(scanResult, PortableCategoryIds.RecycleBin);
        Assert.False(fullBin.IsVisible);
        Assert.False(fullBin.CheckedByDefault);
        Assert.False(fullBin.IsSmartCleanSafe);
        Assert.Equal(98_304L, fullBin.ReclaimableBytes);
        Assert.Equal(12L, fullBin.ItemCount);

        PortableCategoryScanItem agedBin = FindCategory(scanResult, PortableCategoryIds.RecycleBinAged);
        Assert.True(agedBin.IsVisible);
        Assert.False(agedBin.CheckedByDefault);
        Assert.True(agedBin.IsSelectable);
        Assert.False(agedBin.IsSmartCleanSafe);
        Assert.Equal(32_768L, agedBin.ReclaimableBytes);
        Assert.Equal(4L, agedBin.ItemCount);

        Assert.NotNull(scanResult.RecycleBinDetails);
        Assert.Equal(98_304L, scanResult.RecycleBinDetails.TotalSizeBytes);
        Assert.Equal(12L, scanResult.RecycleBinDetails.TotalItemCount);
        Assert.Equal(32_768L, scanResult.RecycleBinDetails.AgedSizeBytes);
        Assert.Equal(4L, scanResult.RecycleBinDetails.AgedItemCount);
        Assert.Equal<string>(expectedRecentNames, scanResult.RecycleBinDetails.RecentOriginalFileNames);
        Assert.Equal(98_304L, scanResult.TotalReclaimableBytes);

        (string inspectedRoot, TimeSpan inspectedMinAge) = Assert.Single(agedInspector.InspectCalls);
        Assert.Equal(@"C:\", inspectedRoot);
        Assert.Equal(TimeSpan.FromDays(30), inspectedMinAge);
    }

    [Theory]
    [InlineData(0, PortableCategoryCleanStatus.Cleaned)]
    [InlineData(1, PortableCategoryCleanStatus.Failed)]
    public async Task PortableCleanupEngine_WindowsOldCleanMgrSuccessAndFailure_DeletesStateFlags0099InFinally(
        int cleanMgrExitCode,
        PortableCategoryCleanStatus expectedStatus)
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "Windows.old", "Windows", "explorer.exe"),
            4_096,
            StaleTimestampUtc);

        RecordingPortableActionRunner actionRunner = new((executable, _, _, _) =>
        {
            if (string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase))
            {
                return CreateCommandFailure(failedToStart: true, exitCode: -1, "Docker unavailable in test.");
            }

            if (string.Equals(executable, "cleanmgr.exe", StringComparison.OrdinalIgnoreCase) && cleanMgrExitCode != 0)
            {
                return CreateCommandFailure(failedToStart: false, exitCode: cleanMgrExitCode, "cleanmgr failed.");
            }

            return CreateCommandSuccess("ok");
        });

        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);
        PortableScanResult scanResult = await engine.ScanAsync();
        actionRunner.Clear();

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsOld });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.WindowsOld);
        Assert.Equal(expectedStatus, outcome.Status);

        Assert.Equal(3, actionRunner.Commands.Count);
        AssertWindowsOldCommandSequence(actionRunner.Commands);
        Assert.Equal(CancellationToken.None, actionRunner.Commands[2].CancellationToken);
    }

    [Fact]
    public async Task PortableCleanupEngine_WindowsOldCleanMgrCanceled_PropagatesCancellationAndDeletesStateFlags0099WithNonCanceledToken()
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.RootPath, "Windows.old", "Windows", "explorer.exe"),
            4_096,
            StaleTimestampUtc);

        using CancellationTokenSource cts = new();
        RecordingPortableActionRunner actionRunner = new((executable, _, _, cancellationToken) =>
        {
            if (string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase))
            {
                return CreateCommandFailure(failedToStart: true, exitCode: -1, "Docker unavailable in test.");
            }

            if (string.Equals(executable, "cleanmgr.exe", StringComparison.OrdinalIgnoreCase))
            {
                cts.Cancel();
                throw new OperationCanceledException(cancellationToken);
            }

            return CreateCommandSuccess("ok");
        });

        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);
        PortableScanResult scanResult = await engine.ScanAsync();
        actionRunner.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsOld },
            cancellationToken: cts.Token));

        Assert.Equal(3, actionRunner.Commands.Count);
        AssertWindowsOldCommandSequence(actionRunner.Commands);
        Assert.Equal(cts.Token, actionRunner.Commands[0].CancellationToken);
        Assert.Equal(cts.Token, actionRunner.Commands[1].CancellationToken);
        Assert.Equal(CancellationToken.None, actionRunner.Commands[2].CancellationToken);
        Assert.False(actionRunner.Commands[2].CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task PortableCleanupEngine_DismCleanupCanceled_ForwardsCancellationTokenAndPropagatesOperationCanceledException()
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Windows", "WinSxS"));

        using CancellationTokenSource cts = new();
        RecordingPortableActionRunner actionRunner = new((executable, _, _, cancellationToken) =>
        {
            if (string.Equals(executable, "docker", StringComparison.OrdinalIgnoreCase))
            {
                return CreateCommandFailure(failedToStart: true, exitCode: -1, "Docker unavailable in test.");
            }

            if (string.Equals(executable, "dism.exe", StringComparison.OrdinalIgnoreCase))
            {
                cts.Cancel();
                throw new OperationCanceledException(cancellationToken);
            }

            return CreateCommandSuccess("ok");
        });

        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);
        PortableScanResult scanResult = await engine.ScanAsync();
        actionRunner.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.DismWinSxS },
            cancellationToken: cts.Token));

        RecordedCommand dismCommand = Assert.Single(actionRunner.Commands);
        Assert.Equal("dism.exe", dismCommand.Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("/Online /Cleanup-Image /StartComponentCleanup", dismCommand.Arguments);
        Assert.Equal(cts.Token, dismCommand.CancellationToken);
    }

    [Fact]
    public void WindowsPortableActionRunner_RunCommandCanceledMidFlight_ThrowsOperationCanceledExceptionPromptly()
    {
        WindowsPortableActionRunner runner = new();
        using CancellationTokenSource cts = new();
        Stopwatch stopwatch = Stopwatch.StartNew();
        cts.CancelAfter(TimeSpan.FromMilliseconds(250));

        OperationCanceledException thrown = Assert.Throws<OperationCanceledException>(() =>
            runner.RunCommand(
                "cmd.exe",
                "/c ping -n 10 127.0.0.1 >nul",
                TimeSpan.FromSeconds(15),
                cts.Token));

        stopwatch.Stop();

        Assert.Equal(cts.Token, thrown.CancellationToken);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(3),
            $"Expected cancellation well under 3 seconds, but elapsed time was {stopwatch.Elapsed.TotalMilliseconds:F0} ms.");
    }

    [Fact]
    public async Task PortableCleanupEngine_EnableHibernationAsync_WhenNotElevated_ReturnsFailureWithoutInvokingPowerCfg()
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: false);
        RecordingPortableActionRunner actionRunner = new((_, _, _, _) => CreateCommandSuccess("ok"));
        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);

        HibernationDisableResult result = await engine.EnableHibernationAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(0L, result.EstimatedBytesFreed);
        Assert.Empty(actionRunner.Commands);
    }

    [Fact]
    public async Task PortableCleanupEngine_EnableHibernationAsync_WhenElevated_InvokesPowerCfgOnWithForwardedCancellationToken()
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true);
        RecordingPortableActionRunner actionRunner = new((_, _, _, _) => CreateCommandSuccess("ok"));
        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);
        using CancellationTokenSource cts = new();

        HibernationDisableResult result = await engine.EnableHibernationAsync(cts.Token);

        Assert.True(result.Succeeded);
        Assert.Equal(0L, result.EstimatedBytesFreed);
        RecordedCommand powerCfgCommand = Assert.Single(actionRunner.Commands);
        Assert.Equal("powercfg.exe", powerCfgCommand.Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("-h on", powerCfgCommand.Arguments);
        Assert.Equal(cts.Token, powerCfgCommand.CancellationToken);
    }

    [Fact]
    public async Task PortableCleanupEngine_EmptyRecycleBinFullAsync_EmptiesSystemDriveAndWritesAuditReportToSandboxLogs()
    {
        using IsolatedSandbox sandbox = new();
        SystemDriveForbiddenFileSystemBoundary fileSystem = new();
        StubRecycleBinBoundary recycleBin = new(sizeBytes: 65_536L, itemCount: 7L);
        StubSystemEnvironmentBoundary environment = CreateSystemDriveRedirectedEnvironment(sandbox, isElevated: false);
        PortableStorageManager storageManager = new(Path.Combine(sandbox.RootPath, "usb-drive"));

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            environment,
            fileSystem: fileSystem,
            recycleBin: recycleBin,
            storageManager: storageManager);

        PortableCategoryAuditEntry outcome = await engine.EmptyRecycleBinFullAsync();

        Assert.Equal(PortableCategoryIds.RecycleBin, outcome.CategoryId);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(65_536L, outcome.BytesFreed);
        Assert.Equal(7, outcome.DeletedCount);
        Assert.Equal(@"C:\", Assert.Single(recycleBin.EmptyCalls));

        Assert.True(Directory.Exists(storageManager.LogsDirectory));
        Assert.EndsWith(
            Path.Combine("C-Clean-Data", "logs"),
            storageManager.LogsDirectory,
            StringComparison.OrdinalIgnoreCase);

        string auditFilePath = Assert.Single(Directory.GetFiles(storageManager.LogsDirectory, "audit-*.json"));
        Assert.False(auditFilePath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase));

        PortableCleanAuditReport? savedReport = JsonSerializer.Deserialize(
            File.ReadAllText(auditFilePath),
            CcleanJsonContext.Default.PortableCleanAuditReport);
        Assert.NotNull(savedReport);
        Assert.Equal(@"C:\", savedReport.TargetDrive);
        Assert.Equal(65_536L, savedReport.TotalBytesFreed);
        Assert.Equal(7, savedReport.TotalDeletedCount);

        PortableCategoryAuditEntry savedEntry = Assert.Single(savedReport.CategoryOutcomes);
        Assert.Equal(PortableCategoryIds.RecycleBin, savedEntry.CategoryId);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, savedEntry.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PortableCleanupEngine_TryOpenRecycleBin_DelegatesToActionRunner(bool expectedResult)
    {
        using IsolatedSandbox sandbox = new();
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        RecordingPortableActionRunner actionRunner = new((_, _, _, _) => CreateCommandSuccess("ok"))
        {
            OpenRecycleBinResult = expectedResult
        };
        PortableCleanupEngine engine = CreateEngine(sandbox, environment, actionRunner: actionRunner);

        bool actual = engine.TryOpenRecycleBin();

        Assert.Equal(expectedResult, actual);
        Assert.Equal(1, actionRunner.OpenRecycleBinCallCount);
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        ISystemEnvironmentBoundary environment,
        IFileSystemBoundary? fileSystem = null,
        IRecycleBinBoundary? recycleBin = null,
        IPortableActionRunner? actionRunner = null,
        IRecycleBinAgedInspector? recycleBinAgedInspector = null,
        PortableStorageManager? storageManager = null)
    {
        PortableEngineBoundaries boundaries = new(
            fileSystem ?? new WindowsFileSystemBoundary(),
            new StubProcessInspector(),
            recycleBin ?? new StubRecycleBinBoundary(),
            environment);
        PortableEngineV3Boundaries v3Boundaries = PortableEngineV3Boundaries.CreatePassiveNoOp() with
        {
            ActionRunner = actionRunner ?? new RecordingPortableActionRunner((_, _, _, _) =>
                CreateCommandFailure(failedToStart: true, exitCode: -1, "External commands disabled in test.")),
            RecycleBinAgedInspector = recycleBinAgedInspector
        };

        return new PortableCleanupEngine(
            boundaries,
            storageManager ?? new PortableStorageManager(sandbox.StatePath),
            new FixedTimeProvider(FixedNowUtc),
            v3Boundaries);
    }

    private static StubSystemEnvironmentBoundary CreateSystemDriveRedirectedEnvironment(
        IsolatedSandbox sandbox,
        bool isElevated) =>
        new()
        {
            SystemDriveRoot = @"C:\",
            DriveSpace = new DriveSpaceSnapshot(@"C:\", 512L * 1024 * 1024 * 1024, 128L * 1024 * 1024 * 1024),
            IsElevatedValue = isElevated,
            MachineName = "SANDBOXHOST",
            // Redirect fallback Windows/ProgramData roots into the E:\ sandbox so catalog discovery never probes C:\.
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["WINDIR"] = Path.Combine(sandbox.RootPath, "Windows"),
                ["SystemRoot"] = Path.Combine(sandbox.RootPath, "Windows"),
                ["ProgramData"] = Path.Combine(sandbox.RootPath, "ProgramData"),
                ["ALLUSERSPROFILE"] = Path.Combine(sandbox.RootPath, "ProgramData")
            }
        };

    private static void AssertWindowsOldCommandSequence(IReadOnlyList<RecordedCommand> commands)
    {
        Assert.Equal("reg.exe", commands[0].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("add ", commands[0].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Previous Installations", commands[0].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("StateFlags0099", commands[0].Arguments, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("cleanmgr.exe", commands[1].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("/sagerun:99", commands[1].Arguments);

        Assert.Equal("reg.exe", commands[2].Executable, StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith("delete ", commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Previous Installations", commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/v StateFlags0099 /f", commands[2].Arguments, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] BuildVersion1MetadataBytes(
        long originalSizeBytes,
        DateTime deletedAtUtc,
        string originalPath,
        bool fillTrailingGarbageAfterNull = false)
    {
        byte[] buffer = new byte[Version1MetadataLength];
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 1L);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), originalSizeBytes);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), deletedAtUtc.ToFileTimeUtc());

        byte[] pathBytes = Encoding.Unicode.GetBytes(originalPath);
        pathBytes.CopyTo(buffer.AsSpan(24));

        if (fillTrailingGarbageAfterNull)
        {
            int garbageOffset = 24 + pathBytes.Length + 2;
            if (garbageOffset < buffer.Length)
            {
                buffer.AsSpan(garbageOffset).Fill((byte)'Z');
            }
        }

        return buffer;
    }

    private static byte[] BuildVersion2MetadataBytes(
        long originalSizeBytes,
        DateTime deletedAtUtc,
        string originalPath,
        bool omitTrailingNulBytes = false)
    {
        byte[] pathBytes = Encoding.Unicode.GetBytes(originalPath);
        int charCount = originalPath.Length + 1;
        int totalLength = omitTrailingNulBytes
            ? Version2HeaderLength + pathBytes.Length
            : Version2HeaderLength + (charCount * 2);

        byte[] buffer = new byte[totalLength];
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 2L);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), originalSizeBytes);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), deletedAtUtc.ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), charCount);
        pathBytes.CopyTo(buffer.AsSpan(Version2HeaderLength));
        return buffer;
    }

    private static byte[] BuildCorruptMetadataBytes(string corruptionCase)
    {
        DateTime validDeletedAtUtc = FixedNowUtc.AddDays(-35).UtcDateTime;
        const string validPath = @"C:\Users\Alex\sample.txt";

        switch (corruptionCase)
        {
            case "unknown-version":
            {
                byte[] buffer = BuildVersion2MetadataBytes(512L, validDeletedAtUtc, validPath);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 99L);
                return buffer;
            }
            case "truncated-header":
                return new byte[Version2HeaderLength - 1];
            case "version-2-truncated-path":
            {
                byte[] full = BuildVersion2MetadataBytes(512L, validDeletedAtUtc, validPath);
                return full[..(Version2HeaderLength + 6)];
            }
            case "negative-size":
            {
                byte[] buffer = BuildVersion2MetadataBytes(0L, validDeletedAtUtc, validPath);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), -1L);
                return buffer;
            }
            case "zero-filetime":
            {
                byte[] buffer = BuildVersion2MetadataBytes(512L, validDeletedAtUtc, validPath);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), 0L);
                return buffer;
            }
            case "invalid-filetime-overflow":
            {
                byte[] buffer = BuildVersion2MetadataBytes(512L, validDeletedAtUtc, validPath);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), long.MaxValue);
                return buffer;
            }
            case "version-1-empty-path":
                return BuildVersion1MetadataBytes(512L, validDeletedAtUtc, string.Empty);
            case "version-2-zero-char-count":
            {
                byte[] buffer = new byte[Version2HeaderLength];
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 2L);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), 512L);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), validDeletedAtUtc.ToFileTimeUtc());
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), 0);
                return buffer;
            }
            case "version-2-whitespace-path":
                return BuildVersion2MetadataBytes(512L, validDeletedAtUtc, "   ");
            case "version-2-oversized-path":
            {
                int oversizedCharCount = MaxVersion2PathChars + 1;
                byte[] buffer = new byte[Version2HeaderLength + (oversizedCharCount * 2)];
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 2L);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), 512L);
                BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), validDeletedAtUtc.ToFileTimeUtc());
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), oversizedCharCount);
                Encoding.Unicode.GetBytes(validPath).CopyTo(buffer.AsSpan(Version2HeaderLength));
                return buffer;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(corruptionCase), corruptionCase, "Unsupported corruption case.");
        }
    }

    private static void WriteSandboxBytes(IsolatedSandbox sandbox, string targetPath, byte[] bytes)
    {
        string fullPath = Path.GetFullPath(targetPath);
        if (!PathNormalization.IsEqualOrDescendantOf(fullPath, sandbox.RootPath))
        {
            throw new InvalidOperationException($"Path '{fullPath}' escapes sandbox root '{sandbox.RootPath}'.");
        }

        string? parentDirectory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        File.WriteAllBytes(fullPath, bytes);
    }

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

    private sealed record RecordedCommand(
        string Executable,
        string Arguments,
        TimeSpan Timeout,
        CancellationToken CancellationToken);

    private sealed class RecordingPortableActionRunner : IPortableActionRunner
    {
        private readonly Func<string, string, TimeSpan, CancellationToken, ToolCommandExecutionOutcome> _handler;
        private readonly ConcurrentQueue<RecordedCommand> _commands = new();
        private int _openRecycleBinCallCount;

        public RecordingPortableActionRunner(
            Func<string, string, TimeSpan, CancellationToken, ToolCommandExecutionOutcome> handler)
        {
            _handler = handler;
        }

        public bool OpenRecycleBinResult { get; set; }

        public int OpenRecycleBinCallCount => Volatile.Read(ref _openRecycleBinCallCount);

        public IReadOnlyList<RecordedCommand> Commands => _commands.ToArray();

        public void Clear() => _commands.Clear();

        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout) =>
            RunCommand(executable, arguments, timeout, CancellationToken.None);

        public ToolCommandExecutionOutcome RunCommand(
            string executable,
            string arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            _commands.Enqueue(new RecordedCommand(executable, arguments, timeout, cancellationToken));
            return _handler(executable, arguments, timeout, cancellationToken);
        }

        public bool TryOpenFolder(string directoryPath) => false;

        public bool TryOpenRecycleBin()
        {
            Interlocked.Increment(ref _openRecycleBinCallCount);
            return OpenRecycleBinResult;
        }
    }

    private sealed class StubRecycleBinAgedInspector : IRecycleBinAgedInspector
    {
        private readonly RecycleBinAgedScanSnapshot _snapshot;
        private readonly RecycleBinAgedCleanOutcome _cleanOutcome;
        private readonly ConcurrentQueue<(string RootPath, TimeSpan MinAge)> _inspectCalls = new();

        public StubRecycleBinAgedInspector(
            RecycleBinAgedScanSnapshot snapshot,
            RecycleBinAgedCleanOutcome? cleanOutcome = null)
        {
            _snapshot = snapshot;
            _cleanOutcome = cleanOutcome ?? new RecycleBinAgedCleanOutcome(0L, 0, 0, 0);
        }

        public IReadOnlyList<(string RootPath, TimeSpan MinAge)> InspectCalls => _inspectCalls.ToArray();

        public RecycleBinAgedScanSnapshot InspectSystemDrive(string rootPath, TimeSpan minAge)
        {
            _inspectCalls.Enqueue((rootPath, minAge));
            return _snapshot;
        }

        public RecycleBinAgedCleanOutcome CleanAgedSystemDrive(
            string rootPath,
            TimeSpan minAge,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _cleanOutcome;
        }
    }

    private sealed class SystemDriveForbiddenFileSystemBoundary : IFileSystemBoundary
    {
        private readonly WindowsFileSystemBoundary _inner = new();

        public bool TryGetRawAttributes(string path, out int rawAttributes)
        {
            RejectSystemDrive(path);
            return _inner.TryGetRawAttributes(path, out rawAttributes);
        }

        public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error)
        {
            RejectSystemDrive(path);
            return _inner.TryResolveFinalPath(path, out finalPath, out win32Error);
        }

        public string NormalizeLongPath(string path)
        {
            RejectSystemDrive(path);
            return _inner.NormalizeLongPath(path);
        }

        public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath)
        {
            RejectSystemDrive(directoryPath);
            return _inner.EnumerateEntriesSkippingReparse(directoryPath);
        }

        public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath)
        {
            RejectSystemDrive(directoryPath);
            return _inner.EnumerateAllEntriesForAudit(directoryPath);
        }

        public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc)
        {
            RejectSystemDrive(path);
            return _inner.TryGetFileMetadata(path, out sizeBytes, out lastWriteTimeUtc);
        }

        public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc)
        {
            RejectSystemDrive(path);
            return _inner.TryGetDirectoryWriteTimeUtc(path, out lastWriteTimeUtc);
        }

        public bool TryReadTextFile(string path, out string content)
        {
            RejectSystemDrive(path);
            return _inner.TryReadTextFile(path, out content);
        }

        public void DeleteFile(string path)
        {
            RejectSystemDrive(path);
            _inner.DeleteFile(path);
        }

        public void DeleteEmptyDirectory(string path)
        {
            RejectSystemDrive(path);
            _inner.DeleteEmptyDirectory(path);
        }

        private static void RejectSystemDrive(string path)
        {
            if (path.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("C:/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(@"\\?\C:\", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Test refused filesystem access on C:\\ path: '{path}'.");
            }
        }
    }
}
