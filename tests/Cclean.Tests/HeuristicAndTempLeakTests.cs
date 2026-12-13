using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Planning;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class HeuristicAndTempLeakTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime CacheTimestampUtc = FixedNowUtc.AddHours(-2).UtcDateTime;
    private static readonly DateTime AgedClusterTimestampUtc = FixedNowUtc.AddHours(-5).UtcDateTime;
    private static readonly DateTime FreshClusterTimestampUtc = FixedNowUtc.AddMinutes(-45).UtcDateTime;
    private static readonly DateTime VeryFreshDescendantTimestampUtc = FixedNowUtc.AddMinutes(-30).UtcDateTime;
    private static readonly DateTime VsInstallerOverlapTimestampUtc = FixedNowUtc.AddHours(-8).UtcDateTime;
    private static readonly DateTime StaleEmptyOverlapTimestampUtc = FixedNowUtc.AddHours(-30).UtcDateTime;
    private static readonly DateTime FreshEmptyTimestampUtc = FixedNowUtc.AddHours(-1).UtcDateTime;
    private static readonly DateTime AgedEmpty48HoursTimestampUtc = FixedNowUtc.AddHours(-48).UtcDateTime;
    private static readonly DateTime AgedEmpty4HoursTimestampUtc = FixedNowUtc.AddHours(-4).UtcDateTime;

    private const long TestMinCacheBytes = 1024L;
    private const long OneMegabyte = 1024L * 1024L;

    [Fact]
    public void HeuristicCacheDiscovery_UnknownAppsAcrossAllScanRoots_ClassifiesConfidenceTiersAndIgnoresSmallCaches()
    {
        using IsolatedSandbox sandbox = new();
        string localLowRoot = Path.Combine(sandbox.UserProfilePath, "AppData", "LocalLow");
        string roamingRoot = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string programDataRoot = Path.Combine(sandbox.RootPath, "ProgramData");

        string notionCacheDataDir = Path.Combine(sandbox.LocalAppDataPath, "NotionClone", "Cache", "Cache_Data");
        sandbox.CreateFileWithSize(Path.Combine(notionCacheDataDir, "f_0001"), 2048, CacheTimestampUtc);
        sandbox.CreateFileWithSize(Path.Combine(notionCacheDataDir, "nested", "chunk.bin"), 1024, CacheTimestampUtc);

        string shaderCacheDir = Path.Combine(localLowRoot, "GameEngine", "ShaderCache");
        sandbox.CreateFileWithSize(Path.Combine(shaderCacheDir, "dx12.bin"), 4096, CacheTimestampUtc);

        string updaterPendingDir = Path.Combine(sandbox.LocalAppDataPath, "SlackClone-updater", "pending");
        sandbox.CreateFileWithSize(Path.Combine(updaterPendingDir, "update.nupkg"), 3584, CacheTimestampUtc);

        string crashpadReportsDir = Path.Combine(roamingRoot, "BlenderClone", "Crashpad", "reports");
        sandbox.CreateFileWithSize(Path.Combine(crashpadReportsDir, "crash.dmp"), 2560, CacheTimestampUtc);

        string genericCacheDir = Path.Combine(programDataRoot, "MediaTool", "Cache");
        sandbox.CreateFileWithSize(Path.Combine(genericCacheDir, "preview.dat"), 2048, CacheTimestampUtc);

        string gpuCacheDir = Path.Combine(programDataRoot, "RenderStudio", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(gpuCacheDir, "pipeline.bin"), 1536, CacheTimestampUtc);

        string tinyCacheDir = Path.Combine(sandbox.LocalAppDataPath, "TinyApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(tinyCacheDir, "tiny.bin"), 512, CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);
        StampDirectoryTreeBottomUp(sandbox, programDataRoot, CacheTimestampUtc);

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(sandbox, minCacheBytes: TestMinCacheBytes);

        IReadOnlyList<PortableDiscoveredSubItem> discovered = discovery.Discover(sandbox.DriveRoot);

        Assert.Equal(5, discovered.Count);
        Assert.DoesNotContain(discovered, item =>
            string.Equals(item.AppName, "TinyApp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(discovered, item =>
            string.Equals(item.AppName, "MediaTool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.FullPath, genericCacheDir, StringComparison.OrdinalIgnoreCase));
        Assert.All(discovered, item =>
        {
            Assert.Equal(HeuristicConfidence.High, item.Confidence);
            Assert.True(item.CheckedByDefault);
        });

        for (int index = 1; index < discovered.Count; index++)
        {
            Assert.True(discovered[index - 1].ReclaimableBytes >= discovered[index].ReclaimableBytes);
        }

        PortableDiscoveredSubItem notionItem = FindSubItemByPath(discovered, notionCacheDataDir);
        Assert.Equal("NotionClone", notionItem.AppName);
        Assert.Equal(@"Cache\Cache_Data", notionItem.RelativeLeafLabel);
        Assert.Equal(HeuristicConfidence.High, notionItem.Confidence);
        Assert.True(notionItem.CheckedByDefault);
        Assert.True(notionItem.IsSelectable);
        Assert.Equal(3072L, notionItem.ReclaimableBytes);
        Assert.Equal(2L, notionItem.ItemCount);
        AssertValidSubItemPlanAndConfig(notionItem);

        PortableDiscoveredSubItem gameEngineItem = FindSubItemByPath(discovered, shaderCacheDir);
        Assert.Equal("GameEngine", gameEngineItem.AppName);
        Assert.Equal("ShaderCache", gameEngineItem.RelativeLeafLabel);
        Assert.Equal(HeuristicConfidence.High, gameEngineItem.Confidence);
        Assert.True(gameEngineItem.CheckedByDefault);
        Assert.True(gameEngineItem.IsSelectable);
        Assert.Equal(4096L, gameEngineItem.ReclaimableBytes);
        Assert.Equal(1L, gameEngineItem.ItemCount);
        AssertValidSubItemPlanAndConfig(gameEngineItem);

        PortableDiscoveredSubItem blenderItem = FindSubItemByPath(discovered, crashpadReportsDir);
        Assert.Equal("BlenderClone", blenderItem.AppName);
        Assert.Equal(@"Crashpad\reports", blenderItem.RelativeLeafLabel);
        Assert.Equal(HeuristicConfidence.High, blenderItem.Confidence);
        Assert.True(blenderItem.CheckedByDefault);
        Assert.True(blenderItem.IsSelectable);
        Assert.Equal(2560L, blenderItem.ReclaimableBytes);
        Assert.Equal(1L, blenderItem.ItemCount);
        AssertValidSubItemPlanAndConfig(blenderItem);

        PortableDiscoveredSubItem studioItem = FindSubItemByPath(discovered, gpuCacheDir);
        Assert.Equal("RenderStudio", studioItem.AppName);
        Assert.Equal("GPUCache", studioItem.RelativeLeafLabel);
        Assert.Equal(HeuristicConfidence.High, studioItem.Confidence);
        Assert.True(studioItem.CheckedByDefault);
        Assert.True(studioItem.IsSelectable);
        Assert.Equal(1536L, studioItem.ReclaimableBytes);
        Assert.Equal(1L, studioItem.ItemCount);
        AssertValidSubItemPlanAndConfig(studioItem);

        PortableDiscoveredSubItem updaterItem = FindSubItemByPath(discovered, updaterPendingDir);
        Assert.Equal("SlackClone", updaterItem.AppName);
        Assert.Equal("pending", updaterItem.RelativeLeafLabel);
        Assert.Equal(HeuristicConfidence.High, updaterItem.Confidence);
        Assert.True(updaterItem.CheckedByDefault);
        Assert.True(updaterItem.IsSelectable);
        Assert.Equal(3584L, updaterItem.ReclaimableBytes);
        Assert.Equal(1L, updaterItem.ItemCount);
        AssertValidSubItemPlanAndConfig(updaterItem);
    }

    [Fact]
    public void HeuristicCacheDiscovery_ContaminatedProtectedCloudAndJunctionTargets_HardRejectsAllAndDiscoversOnlyCleanControl()
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary cloudBoundary = new(new WindowsFileSystemBoundary());
        string roamingRoot = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string victimFile = sandbox.CreateFileWithSize(
            Path.Combine(sandbox.VictimPath, "precious.dat"),
            4096,
            CacheTimestampUtc);

        CreateContaminatedCache(sandbox, "ContamLocalStorage", @"Local Storage\leveldb\0001.ldb");
        CreateContaminatedCache(sandbox, "ContamIndexedDb", @"IndexedDB\store.bin");
        CreateContaminatedCache(sandbox, "ContamCookies", "Cookies");
        CreateContaminatedCache(sandbox, "ContamLoginData", "Login Data");
        CreateContaminatedCache(sandbox, "ContamSettings", "settings.json");
        CreateContaminatedCache(sandbox, "ContamSqlite", "data.sqlite");
        CreateContaminatedCache(sandbox, "ContamCustomDb", "custom.db");

        sandbox.CreateFileWithSize(
            Path.Combine(roamingRoot, "Apple Computer", "MobileSync", "Backup", "Cache", "backup.bin"),
            2048,
            CacheTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "MobileBackupHost", "MobileSync", "Backup", "Cache", "backup.bin"),
            2048,
            CacheTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "CapCut", "User Data", "Projects", "Cache", "clip.bin"),
            2048,
            CacheTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "com.lveditor.draft", "Cache", "draft.bin"),
            2048,
            CacheTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "DraftHostApp", "com.lveditor.draft", "Cache", "draft.bin"),
            2048,
            CacheTimestampUtc);

        string cloudCacheDir = Path.Combine(sandbox.LocalAppDataPath, "CloudDirApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(cloudCacheDir, "cloud.bin"), 2048, CacheTimestampUtc);

        string cloudFileCacheDir = Path.Combine(sandbox.LocalAppDataPath, "CloudFileApp", "GPUCache");
        string cloudPlaceholderFile = sandbox.CreateFileWithSize(
            Path.Combine(cloudFileCacheDir, "placeholder.bin"),
            2048,
            CacheTimestampUtc);

        string nestedJunctionCacheDir = Path.Combine(sandbox.LocalAppDataPath, "NestedJunctionApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(nestedJunctionCacheDir, "normal.bin"), 2048, CacheTimestampUtc);

        string cleanControlCacheDir = Path.Combine(sandbox.LocalAppDataPath, "CleanControlApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(cleanControlCacheDir, "thumbcache_256.db"), 2048, CacheTimestampUtc);
        sandbox.CreateFileWithSize(Path.Combine(cleanControlCacheDir, "shader.bin"), 1024, CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        sandbox.CreateJunction(
            Path.Combine(sandbox.LocalAppDataPath, "JunctionLeafApp", "GPUCache"),
            sandbox.VictimPath);
        sandbox.CreateJunction(
            Path.Combine(nestedJunctionCacheDir, "escape"),
            sandbox.VictimPath);
        sandbox.SetDirectoryWriteTimeUtc(nestedJunctionCacheDir, CacheTimestampUtc);

        cloudBoundary.OverlayAttributes(cloudCacheDir, FileAttributeFlags.RecallOnDataAccessMask);
        cloudBoundary.OverlayAttributes(cloudPlaceholderFile, FileAttributeFlags.OfflineMask);

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(
            sandbox,
            fileSystem: cloudBoundary,
            minCacheBytes: TestMinCacheBytes);

        IReadOnlyList<PortableDiscoveredSubItem> discovered = discovery.Discover(sandbox.DriveRoot);

        PortableDiscoveredSubItem cleanItem = Assert.Single(discovered);
        Assert.Equal("CleanControlApp", cleanItem.AppName);
        Assert.Equal(cleanControlCacheDir, cleanItem.FullPath, ignoreCase: true);
        Assert.Equal(3072L, cleanItem.ReclaimableBytes);
        Assert.Equal(0, cloudBoundary.CountHandleOpenCallsFor(cloudCacheDir));
        Assert.Equal(0, cloudBoundary.CountHandleOpenCallsFor(cloudPlaceholderFile));
        Assert.True(File.Exists(victimFile));
        Assert.Equal(4096L, new FileInfo(victimFile).Length);
    }

    [Fact]
    public void HeuristicCacheDiscovery_BuiltInAndCustomExcludedRoots_ExcludesCoveredPathsWithoutDoubleCounting()
    {
        using IsolatedSandbox sandbox = new();

        string chromeCacheDataDir = Path.Combine(
            sandbox.LocalAppDataPath,
            "Google",
            "Chrome",
            "User Data",
            "Default",
            "Cache",
            "Cache_Data");
        sandbox.CreateFileWithSize(Path.Combine(chromeCacheDataDir, "f_0001"), 2048, CacheTimestampUtc);

        string spotifyGpuCacheDir = Path.Combine(sandbox.LocalAppDataPath, "Spotify", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(spotifyGpuCacheDir, "shader.bin"), 2048, CacheTimestampUtc);

        string customExcludedAppRoot = Path.Combine(sandbox.LocalAppDataPath, "CustomManagedApp");
        string customExcludedCacheDir = Path.Combine(customExcludedAppRoot, "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(customExcludedCacheDir, "entry.bin"), 2048, CacheTimestampUtc);

        string hybridCacheDir = Path.Combine(sandbox.LocalAppDataPath, "HybridManagedApp", "Cache");
        string hybridExcludedDescendant = Path.Combine(hybridCacheDir, "managed-sub");
        sandbox.CreateFileWithSize(Path.Combine(hybridExcludedDescendant, "entry.bin"), 2048, CacheTimestampUtc);

        string independentCacheDir = Path.Combine(sandbox.LocalAppDataPath, "IndependentApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(independentCacheDir, "blob.bin"), 3072, CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(sandbox, minCacheBytes: TestMinCacheBytes);

        IReadOnlyList<PortableDiscoveredSubItem> baseline = discovery.Discover(sandbox.DriveRoot);
        Assert.Equal(2, baseline.Count);
        Assert.All(baseline, item => Assert.Equal(HeuristicConfidence.High, item.Confidence));
        Assert.DoesNotContain(baseline, item =>
            item.FullPath.Contains(@"Google\Chrome", StringComparison.OrdinalIgnoreCase)
            || item.FullPath.Contains("Spotify", StringComparison.OrdinalIgnoreCase)
            || item.FullPath.Contains("HybridManagedApp", StringComparison.OrdinalIgnoreCase));

        HashSet<string> excludedRoots = new(StringComparer.OrdinalIgnoreCase)
        {
            chromeCacheDataDir,
            customExcludedAppRoot,
            hybridExcludedDescendant
        };

        IReadOnlyList<PortableDiscoveredSubItem> filtered = discovery.Discover(sandbox.DriveRoot, excludedRoots);

        PortableDiscoveredSubItem remaining = Assert.Single(filtered);
        Assert.Equal("IndependentApp", remaining.AppName);
        Assert.Equal(independentCacheDir, remaining.FullPath, ignoreCase: true);
        Assert.Equal(HeuristicConfidence.High, remaining.Confidence);
        Assert.Equal(3072L, remaining.ReclaimableBytes);
    }

    [Fact]
    public void HeuristicCacheDiscovery_ThreeSignalActiveProcessAndLockGuards_MarksBlockedAppsUnselectable()
    {
        using IsolatedSandbox sandbox = new();

        string acmeCacheDir = Path.Combine(sandbox.LocalAppDataPath, "AcmeApp", "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(acmeCacheDir, "gpu.bin"), 2048, CacheTimestampUtc);

        string myToolAppRoot = Path.Combine(sandbox.LocalAppDataPath, "MyTool");
        string myToolCacheDir = Path.Combine(myToolAppRoot, "Code Cache");
        sandbox.CreateFileWithSize(Path.Combine(myToolCacheDir, "script.jsc"), 2048, CacheTimestampUtc);

        string videoEditorCacheDir = Path.Combine(sandbox.LocalAppDataPath, "VideoEditor", "DawnCache");
        string lockedShaderFile = sandbox.CreateFileWithSize(
            Path.Combine(videoEditorCacheDir, "pipeline.bin"),
            2048,
            CacheTimestampUtc);

        string idleAppCacheDir = Path.Combine(sandbox.LocalAppDataPath, "IdleApp", "ShaderCache");
        sandbox.CreateFileWithSize(Path.Combine(idleAppCacheDir, "vert.bin"), 2048, CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        InlineProcessExecutableInspector executableInspector = new();
        executableInspector.AddExecutablePath(Path.Combine(myToolAppRoot, "bin", "tool.exe"));

        InlineFileLockInspector fileLockInspector = new();
        fileLockInspector.LockPath(lockedShaderFile, "VideoRenderer.exe");

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(
            sandbox,
            processInspector: new StubProcessInspector("AcmeApp"),
            processExecutableInspector: executableInspector,
            fileLockInspector: fileLockInspector,
            minCacheBytes: TestMinCacheBytes);

        IReadOnlyList<PortableDiscoveredSubItem> discovered = discovery.Discover(sandbox.DriveRoot);

        Assert.Equal(4, discovered.Count);

        PortableDiscoveredSubItem acmeItem = FindSubItemByPath(discovered, acmeCacheDir);
        Assert.False(acmeItem.IsSelectable);
        Assert.False(acmeItem.CheckedByDefault);
        Assert.NotEmpty(acmeItem.BlockingProcesses);
        Assert.Contains("AcmeApp", acmeItem.BlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableDiscoveredSubItem myToolItem = FindSubItemByPath(discovered, myToolCacheDir);
        Assert.False(myToolItem.IsSelectable);
        Assert.False(myToolItem.CheckedByDefault);
        Assert.NotEmpty(myToolItem.BlockingProcesses);
        Assert.Contains("tool", myToolItem.BlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableDiscoveredSubItem videoEditorItem = FindSubItemByPath(discovered, videoEditorCacheDir);
        Assert.False(videoEditorItem.IsSelectable);
        Assert.False(videoEditorItem.CheckedByDefault);
        Assert.NotEmpty(videoEditorItem.BlockingProcesses);
        Assert.Contains("VideoRenderer", videoEditorItem.BlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableDiscoveredSubItem idleItem = FindSubItemByPath(discovered, idleAppCacheDir);
        Assert.True(idleItem.IsSelectable);
        Assert.True(idleItem.CheckedByDefault);
        Assert.Empty(idleItem.BlockingProcesses);
    }

    [Fact]
    public void TempClusterLeakDetector_KnownPatternsSiblingClustersAndEmptyFloods_DetectsSafeClustersAndExcludesOverlaps()
    {
        using IsolatedSandbox sandbox = new();
        sandbox.SetDirectoryWriteTimeUtc(sandbox.WslCrashesPath, FixedNowUtc.UtcDateTime);

        (string FolderName, int PayloadBytes)[] knownPatternSpecs =
        [
            ("abcd1234.xyz", 1024),
            ("3clnusv1", 2048),
            ("nsa1234.tmp", 1536),
            ("scoped_dir123_456", 2560),
            ("tmp1a2b3c.tmp", 1280),
            ("{11111111-2222-3333-4444-555555555555}", 3072)
        ];

        List<string> expectedKnownPaths = [];
        long expectedTotalBytes = 0;
        foreach ((string folderName, int payloadBytes) in knownPatternSpecs)
        {
            string dirPath = CreateAgedTempClusterFolder(
                sandbox,
                folderName,
                "payload.bin",
                payloadBytes,
                AgedClusterTimestampUtc);
            expectedKnownPaths.Add(dirPath);
            expectedTotalBytes += payloadBytes;
        }

        List<string> expectedSiblingPaths = [];
        for (int index = 1; index <= 5; index++)
        {
            string dirPath = CreateAgedTempClusterFolder(
                sandbox,
                $"installer_{index:D3}",
                "stage.dat",
                512,
                AgedClusterTimestampUtc);
            expectedSiblingPaths.Add(dirPath);
            expectedTotalBytes += 512;
        }

        List<string> expectedEmptyFloodPaths = [];
        for (int index = 1; index <= 10; index++)
        {
            string emptyDir = sandbox.CreateDirectory(
                Path.Combine(sandbox.TempPath, $"empty_orphan_{index:D2}"),
                AgedClusterTimestampUtc);
            expectedEmptyFloodPaths.Add(emptyDir);
        }

        string freshDir = CreateAgedTempClusterFolder(
            sandbox,
            "fresh999.tmp",
            "active.bin",
            2048,
            FreshClusterTimestampUtc);

        string freshDescendantDir = Path.Combine(sandbox.TempPath, "olddir99");
        sandbox.CreateFileWithSize(
            Path.Combine(freshDescendantDir, "recent.bin"),
            1024,
            VeryFreshDescendantTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(freshDescendantDir, AgedClusterTimestampUtc);

        string staleEmpty30h = sandbox.CreateDirectory(
            Path.Combine(sandbox.TempPath, "stale_empty_30h"),
            StaleEmptyOverlapTimestampUtc);
        expectedEmptyFloodPaths.Add(staleEmpty30h);

        string freshEmpty1h = sandbox.CreateDirectory(
            Path.Combine(sandbox.TempPath, "fresh_empty_1h"),
            FreshEmptyTimestampUtc);

        string vsInstallerOwnedByV2 = CreateAgedTempClusterFolder(
            sandbox,
            "vs123456.tmp",
            "vs_installer.exe",
            2048,
            VsInstallerOverlapTimestampUtc);

        List<string> belowThresholdSiblings = [];
        for (int index = 1; index <= 3; index++)
        {
            belowThresholdSiblings.Add(CreateAgedTempClusterFolder(
                sandbox,
                $"minorpkg_{index:D3}",
                "small.dat",
                512,
                AgedClusterTimestampUtc));
        }

        string unrelatedUserDir = CreateAgedTempClusterFolder(
            sandbox,
            "custom_workspace",
            "notes.bin",
            1024,
            AgedClusterTimestampUtc);

        TempClusterLeakDetector detector = CreateTempClusterDetector(sandbox);

        TempClusterDetectionResult result = detector.Detect(sandbox.DriveRoot);

        Assert.Equal(0, result.ProtectedActiveInstallerCount);
        Assert.Equal(11, result.RepeatedClusterFolderCount);
        Assert.Equal(11, result.EmptyOrphanFloodCount);
        Assert.Equal(22, result.SafeClusterItems.Count);
        Assert.Equal(expectedTotalBytes, result.TotalReclaimableBytes);
        Assert.Contains(sandbox.TempPath, result.AllowedDeleteRoots, StringComparer.OrdinalIgnoreCase);

        foreach (string knownPath in expectedKnownPaths)
        {
            AgeDeleteItem matched = Assert.Single(
                result.SafeClusterItems,
                item => string.Equals(item.Path, knownPath, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("temp-cluster-known-pattern", matched.RuleId);
            Assert.Equal(TargetEntryKind.Directory, matched.EntryKind);
        }

        foreach (string siblingPath in expectedSiblingPaths)
        {
            AgeDeleteItem matched = Assert.Single(
                result.SafeClusterItems,
                item => string.Equals(item.Path, siblingPath, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("temp-cluster-sibling-group", matched.RuleId);
            Assert.Equal(TargetEntryKind.Directory, matched.EntryKind);
        }

        foreach (string emptyPath in expectedEmptyFloodPaths)
        {
            AgeDeleteItem matched = Assert.Single(
                result.SafeClusterItems,
                item => string.Equals(item.Path, emptyPath, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("temp-cluster-empty-flood", matched.RuleId);
            Assert.Equal(0L, matched.SizeBytes);
        }

        string[] excludedPaths =
        [
            freshDir,
            freshDescendantDir,
            freshEmpty1h,
            vsInstallerOwnedByV2,
            unrelatedUserDir,
            .. belowThresholdSiblings
        ];

        foreach (string excludedPath in excludedPaths)
        {
            Assert.DoesNotContain(result.SafeClusterItems, item =>
                string.Equals(item.Path, excludedPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void TempClusterLeakDetector_ActiveInstallerRunningOrLockedAtScanTime_ExcludesBothAndCountsProtected()
    {
        using IsolatedSandbox sandbox = new();
        sandbox.SetDirectoryWriteTimeUtc(sandbox.WslCrashesPath, FixedNowUtc.UtcDateTime);

        string runningInstallerDir = Path.Combine(sandbox.TempPath, "3clnusv1");
        string setupExePath = sandbox.CreateFileWithSize(
            Path.Combine(runningInstallerDir, "setup.exe"),
            2048,
            AgedClusterTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(runningInstallerDir, AgedClusterTimestampUtc);

        string lockedInstallerDir = Path.Combine(sandbox.TempPath, "abcd1234");
        string lockedMsiPath = sandbox.CreateFileWithSize(
            Path.Combine(lockedInstallerDir, "installer.msi"),
            2048,
            AgedClusterTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(lockedInstallerDir, "payload.dat"),
            1024,
            AgedClusterTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(lockedInstallerDir, AgedClusterTimestampUtc);

        string safeClusterDir = CreateAgedTempClusterFolder(
            sandbox,
            "safe9876",
            "archive.cab",
            3072,
            AgedClusterTimestampUtc);

        InlineProcessExecutableInspector executableInspector = new();
        executableInspector.AddExecutablePath(setupExePath);

        InlineFileLockInspector fileLockInspector = new();
        fileLockInspector.LockPath(lockedMsiPath, "msiexec.exe");

        TempClusterLeakDetector detector = CreateTempClusterDetector(
            sandbox,
            processExecutableInspector: executableInspector,
            fileLockInspector: fileLockInspector);

        TempClusterDetectionResult result = detector.Detect(sandbox.DriveRoot);

        Assert.Equal(2, result.ProtectedActiveInstallerCount);
        Assert.Equal(1, result.RepeatedClusterFolderCount);
        AgeDeleteItem onlySafe = Assert.Single(result.SafeClusterItems);
        Assert.Equal(safeClusterDir, onlySafe.Path, ignoreCase: true);
        Assert.Equal(3072L, onlySafe.SizeBytes);

        Assert.DoesNotContain(result.SafeClusterItems, item =>
            string.Equals(item.Path, runningInstallerDir, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Path, lockedInstallerDir, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(setupExePath));
        Assert.True(File.Exists(lockedMsiPath));
    }

    [Fact]
    public async Task PortableCleanupEngine_TempClusterBecomesActiveBetweenScanAndClean_PreservesActiveClustersAndDeletesSafeCluster()
    {
        using IsolatedSandbox sandbox = new();
        sandbox.SetDirectoryWriteTimeUtc(sandbox.WslCrashesPath, FixedNowUtc.UtcDateTime);

        string runningClusterDir = Path.Combine(sandbox.TempPath, "3clnusv1");
        string setupExePath = sandbox.CreateFileWithSize(
            Path.Combine(runningClusterDir, "setup.exe"),
            4096,
            AgedClusterTimestampUtc);
        string dataCabPath = sandbox.CreateFileWithSize(
            Path.Combine(runningClusterDir, "data.cab"),
            2048,
            AgedClusterTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(runningClusterDir, AgedClusterTimestampUtc);

        string lockedClusterDir = Path.Combine(sandbox.TempPath, "abcd1234");
        string patchMsiPath = sandbox.CreateFileWithSize(
            Path.Combine(lockedClusterDir, "patch.msi"),
            2048,
            AgedClusterTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(lockedClusterDir, AgedClusterTimestampUtc);

        string safeClusterDir = Path.Combine(sandbox.TempPath, "9z8y7x6w");
        string extractBinPath = sandbox.CreateFileWithSize(
            Path.Combine(safeClusterDir, "extract.bin"),
            3072,
            AgedClusterTimestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(safeClusterDir, AgedClusterTimestampUtc);

        InlineProcessExecutableInspector executableInspector = new();
        InlineFileLockInspector fileLockInspector = new();
        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            processExecutableInspector: executableInspector,
            fileLockInspector: fileLockInspector);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem clusterCategory = FindCategory(scanResult, PortableCategoryIds.TempClusterLeaks);
        Assert.True(clusterCategory.IsSelectable);
        Assert.True(clusterCategory.CheckedByDefault);
        Assert.Equal(3L, clusterCategory.ItemCount);
        Assert.Equal(11264L, clusterCategory.ReclaimableBytes);

        executableInspector.AddExecutablePath(setupExePath);
        fileLockInspector.LockPath(patchMsiPath, "msiexec.exe");

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.TempClusterLeaks });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.TempClusterLeaks);
        Assert.Equal(PortableCategoryCleanStatus.CleanedWithLockedSkips, outcome.Status);
        Assert.Equal(1, outcome.DeletedCount);
        Assert.Equal(3072L, outcome.BytesFreed);
        Assert.Equal(2, outcome.LockedSkippedCount);
        Assert.Equal(0, outcome.GuardrailRejectedCount);

        Assert.False(Directory.Exists(safeClusterDir));
        Assert.False(File.Exists(extractBinPath));
        Assert.True(Directory.Exists(runningClusterDir));
        Assert.True(File.Exists(setupExePath));
        Assert.True(File.Exists(dataCabPath));
        Assert.Equal(4096L, new FileInfo(setupExePath).Length);
        Assert.True(Directory.Exists(lockedClusterDir));
        Assert.True(File.Exists(patchMsiPath));
        Assert.Equal(2048L, new FileInfo(patchMsiPath).Length);
    }

    [Fact]
    public async Task PortableCleanupEngine_CleanAsyncWithSelectedHeuristicSubItem_DeletesOnlySelectedHighItemAndPreservesMediumItem()
    {
        using IsolatedSandbox sandbox = new();

        string selectedHighDir = Path.Combine(sandbox.LocalAppDataPath, "RenderApp", "GPUCache");
        string selectedHighFilePath = sandbox.CreateFileWithSize(
            Path.Combine(selectedHighDir, "shader.bin"),
            2048,
            CacheTimestampUtc);
        string selectedHighNestedDir = Path.Combine(selectedHighDir, "nested");
        string selectedHighNestedFilePath = sandbox.CreateFileWithSize(
            Path.Combine(selectedHighNestedDir, "blob.dat"),
            1024,
            CacheTimestampUtc);

        string unselectedHighDir = Path.Combine(sandbox.LocalAppDataPath, "ShaderTool", "Code Cache");
        string unselectedHighFilePath = sandbox.CreateFileWithSize(
            Path.Combine(unselectedHighDir, "bytecode.jsc"),
            4096,
            CacheTimestampUtc);

        string genericCacheDir = Path.Combine(sandbox.LocalAppDataPath, "NotePadClone", "Cache");
        string genericCacheFilePath = sandbox.CreateFileWithSize(
            Path.Combine(genericCacheDir, "entry.cache"),
            4096,
            CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(sandbox, minCacheBytes: TestMinCacheBytes);
        IReadOnlyList<PortableDiscoveredSubItem> subItems = discovery.Discover(sandbox.DriveRoot);

        Assert.Equal(2, subItems.Count);
        Assert.DoesNotContain(subItems, item =>
            string.Equals(item.AppName, "NotePadClone", StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.FullPath, genericCacheDir, StringComparison.OrdinalIgnoreCase));

        PortableDiscoveredSubItem selectedHighSubItem = FindSubItemByPath(subItems, selectedHighDir);
        PortableDiscoveredSubItem unselectedHighSubItem = FindSubItemByPath(subItems, unselectedHighDir);
        Assert.Equal(HeuristicConfidence.High, selectedHighSubItem.Confidence);
        Assert.True(selectedHighSubItem.CheckedByDefault);
        Assert.Equal(HeuristicConfidence.High, unselectedHighSubItem.Confidence);
        Assert.True(unselectedHighSubItem.CheckedByDefault);

        PortableScanResult scanResult = BuildHeuristicScanResult(sandbox, subItems);
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.SmartDiscoveredAppCaches },
            selectedSubItemIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { selectedHighSubItem.Id },
            progress: null,
            cancellationToken: default);

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.SmartDiscoveredAppCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(3072L, outcome.BytesFreed);
        Assert.Equal(2, outcome.DeletedCount);
        Assert.Equal(0, outcome.LockedSkippedCount);
        Assert.Equal(0, outcome.GuardrailRejectedCount);

        Assert.False(File.Exists(selectedHighFilePath));
        Assert.False(File.Exists(selectedHighNestedFilePath));
        Assert.False(Directory.Exists(selectedHighNestedDir));
        Assert.True(Directory.Exists(selectedHighDir));
        Assert.True(File.Exists(unselectedHighFilePath));
        Assert.Equal(4096L, new FileInfo(unselectedHighFilePath).Length);
        Assert.True(File.Exists(genericCacheFilePath));
        Assert.Equal(4096L, new FileInfo(genericCacheFilePath).Length);
    }

    [Fact]
    public async Task PortableCleanupEngine_CleanAsyncHeuristicSubItemStartsRunningBeforeClean_SkipsLiveRunningAppAndCleansIdleSelection()
    {
        using IsolatedSandbox sandbox = new();

        string idleHighDir = Path.Combine(sandbox.LocalAppDataPath, "RenderApp", "GPUCache");
        string idleHighFile = sandbox.CreateFileWithSize(
            Path.Combine(idleHighDir, "shader.bin"),
            2048,
            CacheTimestampUtc);

        string liveStartDir = Path.Combine(sandbox.LocalAppDataPath, "LiveStartApp", "Code Cache");
        string liveStartFile = sandbox.CreateFileWithSize(
            Path.Combine(liveStartDir, "chunk.js"),
            2048,
            CacheTimestampUtc);

        string genericCacheDir = Path.Combine(sandbox.LocalAppDataPath, "NotePadClone", "Cache");
        string genericCacheFile = sandbox.CreateFileWithSize(
            Path.Combine(genericCacheDir, "entry.cache"),
            4096,
            CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        InlineMutableProcessInspector processInspector = new();
        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(
            sandbox,
            processInspector: processInspector,
            minCacheBytes: TestMinCacheBytes);
        IReadOnlyList<PortableDiscoveredSubItem> subItems = discovery.Discover(sandbox.DriveRoot);

        Assert.Equal(2, subItems.Count);
        Assert.DoesNotContain(subItems, item =>
            string.Equals(item.FullPath, genericCacheDir, StringComparison.OrdinalIgnoreCase));
        Assert.All(subItems, item => Assert.Equal(HeuristicConfidence.High, item.Confidence));

        PortableDiscoveredSubItem idleHighSubItem = FindSubItemByPath(subItems, idleHighDir);
        PortableDiscoveredSubItem liveStartSubItem = FindSubItemByPath(subItems, liveStartDir);
        Assert.True(idleHighSubItem.IsSelectable);
        Assert.True(liveStartSubItem.IsSelectable);

        PortableScanResult scanResult = BuildHeuristicScanResult(sandbox, subItems);
        PortableCleanupEngine engine = CreateEngine(sandbox, processInspector: processInspector);

        processInspector.Add("LiveStartApp");

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.SmartDiscoveredAppCaches },
            selectedSubItemIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                idleHighSubItem.Id,
                liveStartSubItem.Id
            },
            progress: null,
            cancellationToken: default);

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.SmartDiscoveredAppCaches);
        Assert.Equal(PortableCategoryCleanStatus.CleanedWithLockedSkips, outcome.Status);
        Assert.Equal(2048L, outcome.BytesFreed);
        Assert.Equal(1, outcome.DeletedCount);
        Assert.Equal(1, outcome.LockedSkippedCount);
        Assert.Equal(0, outcome.GuardrailRejectedCount);

        Assert.False(File.Exists(idleHighFile));
        Assert.True(File.Exists(liveStartFile));
        Assert.Equal(2048L, new FileInfo(liveStartFile).Length);
        Assert.True(File.Exists(genericCacheFile));
        Assert.Equal(4096L, new FileInfo(genericCacheFile).Length);
    }

    [Fact]
    public void HeuristicCacheDiscovery_DepthSevenElectronCacheAnd20MbThreshold_DiscoversHighAndRejectsMedium()
    {
        using IsolatedSandbox sandbox = new();

        string deepElectronCacheDir = Path.Combine(
            sandbox.LocalAppDataPath,
            "VendorCorp",
            "DeepSuite",
            "User Data",
            "Default",
            "Cache",
            "Cache_Data");
        CreateSizedFileInSandbox(
            sandbox,
            Path.Combine(deepElectronCacheDir, "f_0001"),
            21L * OneMegabyte,
            CacheTimestampUtc);

        string smallAppCacheDir = Path.Combine(sandbox.LocalAppDataPath, "SmallApp", "Code Cache");
        CreateSizedFileInSandbox(
            sandbox,
            Path.Combine(smallAppCacheDir, "script.jsc"),
            15L * OneMegabyte,
            CacheTimestampUtc);

        string ambiguousCacheDir = Path.Combine(sandbox.LocalAppDataPath, "AmbiguousApp", "Cache");
        CreateSizedFileInSandbox(
            sandbox,
            Path.Combine(ambiguousCacheDir, "payload.dat"),
            80L * OneMegabyte,
            CacheTimestampUtc);

        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        HeuristicCacheDiscovery discovery = CreateHeuristicDiscovery(sandbox, minCacheBytes: null);

        IReadOnlyList<PortableDiscoveredSubItem> discovered = discovery.Discover(sandbox.DriveRoot);

        Assert.DoesNotContain(discovered, item => item.Confidence == HeuristicConfidence.Medium);
        Assert.DoesNotContain(discovered, item =>
            string.Equals(item.AppName, "SmallApp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(discovered, item =>
            string.Equals(item.AppName, "AmbiguousApp", StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.FullPath, ambiguousCacheDir, StringComparison.OrdinalIgnoreCase));

        PortableDiscoveredSubItem deepItem = Assert.Single(discovered);
        Assert.Equal("VendorCorp", deepItem.AppName);
        Assert.Equal(@"DeepSuite\User Data\Default\Cache\Cache_Data", deepItem.RelativeLeafLabel);
        Assert.Equal(deepElectronCacheDir, deepItem.FullPath, ignoreCase: true);
        Assert.Equal(HeuristicConfidence.High, deepItem.Confidence);
        Assert.True(deepItem.CheckedByDefault);
        Assert.True(deepItem.IsSelectable);
        Assert.Equal(21L * OneMegabyte, deepItem.ReclaimableBytes);
        Assert.Equal(1L, deepItem.ItemCount);
        AssertValidSubItemPlanAndConfig(deepItem);
    }

    [Fact]
    public async Task TempClusterLeakDetector_EmptyOrphanFloodAged48Hours_DetectedAndDeduplicatedAgainstTempFiles()
    {
        using IsolatedSandbox sandbox = new();
        sandbox.SetDirectoryWriteTimeUtc(sandbox.WslCrashesPath, FixedNowUtc.UtcDateTime);

        List<string> aged48hPaths = [];
        for (int index = 1; index <= 6; index++)
        {
            aged48hPaths.Add(sandbox.CreateDirectory(
                Path.Combine(sandbox.TempPath, $"orphan_48h_{index:D2}"),
                AgedEmpty48HoursTimestampUtc));
        }

        List<string> aged4hPaths = [];
        for (int index = 1; index <= 6; index++)
        {
            aged4hPaths.Add(sandbox.CreateDirectory(
                Path.Combine(sandbox.TempPath, $"orphan_4h_{index:D2}"),
                AgedEmpty4HoursTimestampUtc));
        }

        TempClusterLeakDetector detector = CreateTempClusterDetector(sandbox);
        TempClusterDetectionResult detection = detector.Detect(sandbox.DriveRoot);

        Assert.Equal(12, detection.EmptyOrphanFloodCount);
        Assert.Equal(12, detection.SafeClusterItems.Count);
        foreach (string expectedPath in aged48hPaths.Concat(aged4hPaths))
        {
            AgeDeleteItem matched = Assert.Single(
                detection.SafeClusterItems,
                item => string.Equals(item.Path, expectedPath, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("temp-cluster-empty-flood", matched.RuleId);
            Assert.Equal(0L, matched.SizeBytes);
        }

        PortableCleanupEngine engine = CreateEngine(sandbox);
        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem tempFilesCategory = FindCategory(scanResult, PortableCategoryIds.TempFiles);
        PortableCategoryScanItem tempClusterCategory = FindCategory(scanResult, PortableCategoryIds.TempClusterLeaks);
        Assert.NotNull(tempFilesCategory.Plan);
        Assert.NotNull(tempClusterCategory.Plan);

        List<string> tempFilesPlannedPaths = tempFilesCategory.Plan.AgeDeleteItems
            .Select(item => item.Path)
            .ToList();
        List<string> tempClusterPlannedPaths = tempClusterCategory.Plan.AgeDeleteItems
            .Select(item => item.Path)
            .ToList();

        Assert.Equal(6, tempFilesPlannedPaths.Count);
        Assert.Equal(6, tempClusterPlannedPaths.Count);
        Assert.Equal(6L, tempClusterCategory.ItemCount);

        foreach (string path48h in aged48hPaths)
        {
            Assert.Contains(path48h, tempFilesPlannedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(path48h, tempClusterPlannedPaths, StringComparer.OrdinalIgnoreCase);
        }

        foreach (string path4h in aged4hPaths)
        {
            Assert.Contains(path4h, tempClusterPlannedPaths, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(path4h, tempFilesPlannedPaths, StringComparer.OrdinalIgnoreCase);
        }

        Assert.Empty(tempFilesPlannedPaths.Intersect(tempClusterPlannedPaths, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void WindowsRestartManagerBoundary_DefaultTimeout_IsFourSeconds()
    {
        Assert.Equal(
            TimeSpan.FromMilliseconds(4000),
            WindowsRestartManagerBoundary.DefaultRestartManagerTimeout);
    }

    [Fact]
    public async Task PortableCleanupEngine_TamperedMediumConfidenceSubItem_HardRejectedWithoutDeletingFiles()
    {
        using IsolatedSandbox sandbox = new();

        string tamperedCacheDir = Path.Combine(sandbox.LocalAppDataPath, "AmbiguousApp", "Cache");
        string targetFilePath = sandbox.CreateFileWithSize(
            Path.Combine(tamperedCacheDir, "precious-cache.dat"),
            4096,
            CacheTimestampUtc);
        StampDirectoryTreeBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        WindowsFileSystemBoundary fileSystem = new();
        string normalizedLeafPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            fileSystem.NormalizeLongPath(tamperedCacheDir));

        ResolvedConfig trustedConfig = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            TargetDrive = sandbox.DriveRoot,
            ScanDepth = 3,
            Machine = new ResolvedMachineProfile("SANDBOXHOST", "Portable", string.Empty),
            DefaultDatabasePath = string.Empty,
            UserProfilePath = sandbox.UserProfilePath,
            LocalAppDataPath = sandbox.LocalAppDataPath,
            KnownScanRoots = [],
            ActiveDevProcesses = [],
            AgeDeleteRules =
            [
                new ResolvedAgeDeleteRule
                {
                    Id = "tampered-medium-files",
                    Tier = RuleTier.Safe,
                    ResolvedRoot = normalizedLeafPath,
                    TargetKind = TargetEntryKind.File,
                    EmptyOnly = false,
                    GlobPatterns = [],
                    MinAgeHours = 0
                }
            ],
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

        StubProcessInspector processInspector = new();
        PlanGenerator planGenerator = new(
            fileSystem,
            processInspector,
            new WslAdvisor(fileSystem, processInspector),
            new FixedTimeProvider(FixedNowUtc));
        CleanupPlan validPlan = planGenerator.Generate(trustedConfig, PlanTier.Safe);
        Assert.Single(validPlan.AgeDeleteItems);

        const string tamperedSubItemId = "heuristic-local-ambiguousapp-cache";
        PortableDiscoveredSubItem tamperedSubItem = new()
        {
            Id = tamperedSubItemId,
            AppName = "AmbiguousApp",
            RelativeLeafLabel = "Cache",
            FullPath = normalizedLeafPath,
            ReclaimableBytes = 4096L,
            ItemCount = 1L,
            Confidence = HeuristicConfidence.Medium,
            IsSelectable = true,
            CheckedByDefault = true,
            BlockingProcesses = [],
            RequiredClosedProcesses = [],
            Plan = validPlan,
            TrustedConfig = trustedConfig
        };

        PortableScanResult tamperedScanResult = BuildHeuristicScanResult(sandbox, [tamperedSubItem]);
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            tamperedScanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.SmartDiscoveredAppCaches },
            selectedSubItemIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { tamperedSubItemId },
            progress: null,
            cancellationToken: default);

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.SmartDiscoveredAppCaches);
        Assert.Equal(PortableCategoryCleanStatus.Failed, outcome.Status);
        Assert.True(outcome.GuardrailRejectedCount >= 1);
        Assert.Equal(0, outcome.DeletedCount);
        Assert.Equal(0L, outcome.BytesFreed);
        Assert.Equal(0, outcome.LockedSkippedCount);
        Assert.True(File.Exists(targetFilePath));
        Assert.Equal(4096L, new FileInfo(targetFilePath).Length);
    }

    private static HeuristicCacheDiscovery CreateHeuristicDiscovery(
        IsolatedSandbox sandbox,
        IFileSystemBoundary? fileSystem = null,
        IProcessInspector? processInspector = null,
        IProcessExecutableInspector? processExecutableInspector = null,
        IFileLockInspector? fileLockInspector = null,
        long? minCacheBytes = TestMinCacheBytes)
    {
        HeuristicDiscoveryBoundaries boundaries = new(
            fileSystem ?? new WindowsFileSystemBoundary(),
            processInspector ?? new StubProcessInspector(),
            processExecutableInspector ?? new InlineProcessExecutableInspector(),
            fileLockInspector ?? new InlineFileLockInspector(),
            StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        return minCacheBytes.HasValue
            ? new HeuristicCacheDiscovery(boundaries, new FixedTimeProvider(FixedNowUtc), minCacheBytes.Value)
            : new HeuristicCacheDiscovery(boundaries, new FixedTimeProvider(FixedNowUtc));
    }

    private static TempClusterLeakDetector CreateTempClusterDetector(
        IsolatedSandbox sandbox,
        IProcessExecutableInspector? processExecutableInspector = null,
        IFileLockInspector? fileLockInspector = null)
    {
        HeuristicDiscoveryBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            new StubProcessInspector(),
            processExecutableInspector ?? new InlineProcessExecutableInspector(),
            fileLockInspector ?? new InlineFileLockInspector(),
            StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        return new TempClusterLeakDetector(boundaries, new FixedTimeProvider(FixedNowUtc));
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        IProcessInspector? processInspector = null,
        IProcessExecutableInspector? processExecutableInspector = null,
        IFileLockInspector? fileLockInspector = null)
    {
        string usbDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "usb"));
        PortableEngineBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            processInspector ?? new StubProcessInspector(),
            new StubRecycleBinBoundary(),
            StubSystemEnvironmentBoundary.ForSandbox(sandbox));
        PortableEngineV3Boundaries v3Boundaries = new(
            fileLockInspector ?? new InlineFileLockInspector(),
            processExecutableInspector ?? new InlineProcessExecutableInspector(),
            new InlineStorageDriveInspector(),
            new InlineUserEnvironmentBoundary(),
            new InlinePortableActionRunner(),
            new InlineFileVersionInspector());

        return new PortableCleanupEngine(
            boundaries,
            new PortableStorageManager(usbDir),
            new FixedTimeProvider(FixedNowUtc),
            v3Boundaries);
    }

    private static PortableScanResult BuildHeuristicScanResult(
        IsolatedSandbox sandbox,
        IReadOnlyList<PortableDiscoveredSubItem> subItems)
    {
        long totalBytes = subItems.Sum(item => item.ReclaimableBytes);
        long safeDefaultBytes = subItems
            .Where(item => item.IsSelectable && item.CheckedByDefault)
            .Sum(item => item.ReclaimableBytes);

        PortableCategoryScanItem heuristicCategory = new()
        {
            Id = PortableCategoryIds.SmartDiscoveredAppCaches,
            Kind = PortableCategoryKind.HeuristicAppCaches,
            TitleKey = PortableTextKeys.CatSmartDiscoveredTitle,
            DescriptionKey = PortableTextKeys.CatSmartDiscoveredDesc,
            CheckedByDefault = subItems.Any(item => item.IsSelectable && item.CheckedByDefault),
            IsVisible = true,
            IsSelectable = subItems.Any(item => item.IsSelectable),
            BlockReason = PortableCategoryBlockReason.None,
            ActiveBlockingProcesses = [],
            RequiredClosedProcesses = [],
            ReclaimableBytes = totalBytes,
            ItemCount = subItems.Sum(item => item.ItemCount),
            LockedSkippedDuringScan = 0,
            Plan = null,
            TrustedConfig = null,
            SubItems = subItems
        };

        return new PortableScanResult
        {
            ScannedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = "SANDBOXHOST",
            TargetDrive = sandbox.DriveRoot,
            IsElevated = false,
            IsWindowsUpdateActive = false,
            DriveSpace = new DriveSpaceSnapshot(
                sandbox.DriveRoot,
                512L * 1024 * 1024 * 1024,
                128L * 1024 * 1024 * 1024),
            Categories = [heuristicCategory],
            TotalReclaimableBytes = totalBytes,
            SafeDefaultReclaimableBytes = safeDefaultBytes
        };
    }

    private static void CreateContaminatedCache(
        IsolatedSandbox sandbox,
        string appFolderName,
        string contaminatingRelativePath)
    {
        string cacheDir = Path.Combine(sandbox.LocalAppDataPath, appFolderName, "GPUCache");
        sandbox.CreateFileWithSize(Path.Combine(cacheDir, "payload.bin"), 2048, CacheTimestampUtc);
        sandbox.CreateFileWithSize(Path.Combine(cacheDir, contaminatingRelativePath), 2048, CacheTimestampUtc);
    }

    private static string CreateAgedTempClusterFolder(
        IsolatedSandbox sandbox,
        string folderName,
        string fileName,
        int payloadBytes,
        DateTime timestampUtc)
    {
        string folderPath = Path.Combine(sandbox.TempPath, folderName);
        sandbox.CreateFileWithSize(Path.Combine(folderPath, fileName), payloadBytes, timestampUtc);
        sandbox.SetDirectoryWriteTimeUtc(folderPath, timestampUtc);
        return folderPath;
    }

    private static string CreateSizedFileInSandbox(
        IsolatedSandbox sandbox,
        string path,
        long sizeBytes,
        DateTime lastWriteTimeUtc)
    {
        string fullPath = Path.GetFullPath(path);
        if (!PathNormalization.IsEqualOrDescendantOf(fullPath, sandbox.RootPath))
        {
            throw new InvalidOperationException(
                $"Path '{fullPath}' escapes sandbox root '{sandbox.RootPath}'.");
        }

        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using (FileStream stream = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(sizeBytes);
        }

        File.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc);
        return fullPath;
    }

    private static void StampDirectoryTreeBottomUp(IsolatedSandbox sandbox, string rootDir, DateTime timestampUtc)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        List<string> safeDirectories = [];
        Stack<string> pending = new();
        pending.Push(rootDir);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            safeDirectories.Add(current);
            foreach (string child in Directory.GetDirectories(current))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                {
                    pending.Push(child);
                }
            }
        }

        foreach (string directory in safeDirectories.OrderByDescending(path => path.Length))
        {
            sandbox.SetDirectoryWriteTimeUtc(directory, timestampUtc);
        }
    }

    private static PortableDiscoveredSubItem FindSubItemByPath(
        IReadOnlyList<PortableDiscoveredSubItem> subItems,
        string expectedFullPath) =>
        Assert.Single(
            subItems,
            item => string.Equals(item.FullPath, expectedFullPath, StringComparison.OrdinalIgnoreCase));

    private static void AssertValidSubItemPlanAndConfig(PortableDiscoveredSubItem item)
    {
        Assert.NotNull(item.Plan);
        Assert.NotEmpty(item.Plan.AgeDeleteItems);
        Assert.NotNull(item.TrustedConfig);
        Assert.NotEmpty(item.TrustedConfig.AgeDeleteRules);
    }

    private static PortableCategoryScanItem FindCategory(PortableScanResult scanResult, string categoryId) =>
        Assert.Single(
            scanResult.Categories,
            category => string.Equals(category.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    private static PortableCategoryAuditEntry FindOutcome(PortableCleanResult cleanResult, string categoryId) =>
        Assert.Single(
            cleanResult.AuditReport.CategoryOutcomes,
            entry => string.Equals(entry.CategoryId, categoryId, StringComparison.OrdinalIgnoreCase));

    private sealed class InlineFileLockInspector : IFileLockInspector
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, IReadOnlyList<string>> _lockedPaths = new(StringComparer.OrdinalIgnoreCase);

        public void LockPath(string path, params string[] processNames)
        {
            string normalized = NormalizePath(path);
            lock (_sync)
            {
                _lockedPaths[normalized] = processNames.Length > 0 ? processNames : ["LockHolder.exe"];
            }
        }

        public FileLockInspectionResult InspectFiles(IReadOnlyList<string> filePaths, TimeSpan timeout)
        {
            HashSet<string> lockingProcesses = new(StringComparer.OrdinalIgnoreCase);
            lock (_sync)
            {
                foreach (string candidatePath in filePaths)
                {
                    string normalizedCandidate = NormalizePath(candidatePath);
                    foreach (KeyValuePair<string, IReadOnlyList<string>> lockedEntry in _lockedPaths)
                    {
                        if (PathNormalization.IsEqualOrDescendantOf(normalizedCandidate, lockedEntry.Key))
                        {
                            lockingProcesses.UnionWith(lockedEntry.Value);
                        }
                    }
                }
            }

            return lockingProcesses.Count > 0
                ? new FileLockInspectionResult(true, lockingProcesses.ToList())
                : new FileLockInspectionResult(false, []);
        }

        private static string NormalizePath(string path) =>
            PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(Path.GetFullPath(path));
    }

    private sealed class InlineProcessExecutableInspector : IProcessExecutableInspector
    {
        private readonly object _sync = new();
        private readonly List<string> _executablePaths = [];

        public void AddExecutablePath(string executablePath)
        {
            lock (_sync)
            {
                _executablePaths.Add(executablePath);
            }
        }

        public IReadOnlyList<string> GetRunningProcessExecutablePaths()
        {
            lock (_sync)
            {
                return _executablePaths.ToArray();
            }
        }
    }

    private sealed class InlineMutableProcessInspector : IProcessInspector
    {
        private readonly object _sync = new();
        private readonly HashSet<string> _processes = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string processName)
        {
            lock (_sync)
            {
                _processes.Add(processName);
            }
        }

        public IReadOnlyCollection<string> GetRunningProcessNames()
        {
            lock (_sync)
            {
                return _processes.ToArray();
            }
        }
    }

    private sealed class InlineStorageDriveInspector : IStorageDriveInspector
    {
        public IReadOnlyList<StorageDriveDescriptor> GetDrives() => [];
    }

    private sealed class InlineUserEnvironmentBoundary : IUserEnvironmentBoundary
    {
        private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);

        public string? GetUserEnvironmentVariable(string variableName) =>
            _variables.TryGetValue(variableName, out string? value) ? value : null;

        public void SetUserEnvironmentVariable(string variableName, string value)
        {
            _variables[variableName] = value;
        }
    }

    private sealed class InlinePortableActionRunner : IPortableActionRunner
    {
        public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout) =>
            new(
                ExitCode: -1,
                StandardOutput: string.Empty,
                StandardError: "External portable actions are disabled in inline test stub.",
                FailedToStart: true,
                ErrorMessage: "External portable actions are disabled in inline test stub.");

        public bool TryOpenFolder(string directoryPath) => false;
    }

    private sealed class InlineFileVersionInspector : IFileVersionInspector
    {
        public Version? TryGetFileVersion(string filePath) => null;
    }
}
