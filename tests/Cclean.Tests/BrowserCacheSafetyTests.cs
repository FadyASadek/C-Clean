using Cclean.Boundaries;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class BrowserCacheSafetyTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime CacheTimestampUtc = FixedNowUtc.AddHours(-2).UtcDateTime;

    private static readonly (string RelativePath, string Content)[] ChromiumPreciousFiles =
    [
        ("Cookies", "PRECIOUS-COOKIES-SQLITE"),
        (@"Network\Cookies", "PRECIOUS-NETWORK-COOKIES-SQLITE"),
        ("Login Data", "PRECIOUS-SAVED-PASSWORDS"),
        ("Web Data", "PRECIOUS-AUTOFILL-DATA"),
        ("History", "PRECIOUS-BROWSING-HISTORY"),
        ("Bookmarks", """{"roots":{"bookmark_bar":{"children":[]}}}"""),
        ("Favicons", "PRECIOUS-FAVICONS-DB"),
        (@"Local Storage\leveldb\0001.ldb", "PRECIOUS-LOCAL-STORAGE"),
        (@"Session Storage\0001.ldb", "PRECIOUS-SESSION-STORAGE"),
        (@"IndexedDB\db.bin", "PRECIOUS-INDEXED-DB"),
        ("Preferences", """{"profile":{"name":"Primary"}}"""),
        (@"Extensions\ext1\manifest.json", """{"manifest_version":3,"name":"Keeper"}""")
    ];

    private static readonly (string RelativePath, string Content)[] FirefoxPreciousFiles =
    [
        ("cookies.sqlite", "PRECIOUS-FIREFOX-COOKIES"),
        ("logins.json", """{"logins":[{"hostname":"https://example.test"}]}"""),
        ("key4.db", "PRECIOUS-FIREFOX-KEY-DB"),
        ("places.sqlite", "PRECIOUS-FIREFOX-PLACES")
    ];

    [Fact]
    public async Task CleanAsync_AllSupportedBrowsersWithMultiProfileAndPreciousData_DeletesOnlyCachesAndPreservesPreciousFiles()
    {
        using IsolatedSandbox sandbox = new();
        BrowserSuiteFixture fixture = BuildFullBrowserSuite(sandbox);
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableScanResult scanResult = await engine.ScanAsync();

        string[] browserCategoryIds =
        [
            PortableCategoryIds.BrowserChrome,
            PortableCategoryIds.BrowserEdge,
            PortableCategoryIds.BrowserBrave,
            PortableCategoryIds.BrowserFirefox
        ];

        foreach (string categoryId in browserCategoryIds)
        {
            PortableCategoryScanItem item = FindCategory(scanResult, categoryId);
            Assert.True(item.IsSelectable);
            Assert.True(item.CheckedByDefault);
            Assert.Equal(PortableCategoryBlockReason.None, item.BlockReason);
            Assert.Equal(fixture.ExpectedBytesByCategory[categoryId], item.ReclaimableBytes);
        }

        long expectedTotalBytes = fixture.ExpectedBytesByCategory.Values.Sum();
        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(browserCategoryIds, StringComparer.OrdinalIgnoreCase));

        Assert.Equal(expectedTotalBytes, cleanResult.AuditReport.TotalBytesFreed);
        Assert.True(cleanResult.AuditReport.TotalBytesFreed > 0);
        Assert.Equal(0, cleanResult.AuditReport.TotalGuardrailRejectedCount);
        Assert.True(cleanResult.SavedAuditToUsb);
        Assert.NotNull(cleanResult.AuditLogPath);
        Assert.True(File.Exists(cleanResult.AuditLogPath));

        foreach (string categoryId in browserCategoryIds)
        {
            PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, categoryId);
            Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
            Assert.Equal(fixture.ExpectedBytesByCategory[categoryId], outcome.BytesFreed);
        }

        foreach (string deletedFile in fixture.DisposableCacheFiles)
        {
            Assert.False(File.Exists(deletedFile), $"Expected disposable cache file to be deleted: {deletedFile}");
        }

        foreach (string deletedSubdir in fixture.DisposableCacheSubdirectories)
        {
            Assert.False(Directory.Exists(deletedSubdir), $"Expected disposable cache subdir to be deleted: {deletedSubdir}");
        }

        foreach (string containerDir in fixture.CacheContainerDirectories)
        {
            Assert.True(Directory.Exists(containerDir), $"Expected cache container directory to remain: {containerDir}");
        }

        AssertPreciousFilesIntact(fixture.PreciousFiles);
    }

    [Fact]
    public async Task ScanAndClean_ChromeRunningWhileEdgeClosed_BlocksChromeEvenWhenForcedAndCleansEdge()
    {
        using IsolatedSandbox sandbox = new();
        ChromiumProfileArtifacts chromeDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Default"),
            "chrome-default");
        ChromiumProfileArtifacts edgeDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Microsoft", "Edge", "User Data", "Default"),
            "edge-default");
        StampDirectoriesBottomUp(sandbox, sandbox.LocalAppDataPath, CacheTimestampUtc);

        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            processInspector: new StubProcessInspector("chrome"));

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem chromeScan = FindCategory(scanResult, PortableCategoryIds.BrowserChrome);
        Assert.Equal(PortableCategoryBlockReason.BrowserRunning, chromeScan.BlockReason);
        Assert.False(chromeScan.IsSelectable);
        Assert.Equal(chromeDefault.TotalDisposableBytes, chromeScan.ReclaimableBytes);
        Assert.True(chromeScan.ReclaimableBytes > 0);
        Assert.Contains("chrome", chromeScan.ActiveBlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableCategoryScanItem edgeScan = FindCategory(scanResult, PortableCategoryIds.BrowserEdge);
        Assert.Equal(PortableCategoryBlockReason.None, edgeScan.BlockReason);
        Assert.True(edgeScan.IsSelectable);
        Assert.Equal(edgeDefault.TotalDisposableBytes, edgeScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                PortableCategoryIds.BrowserChrome,
                PortableCategoryIds.BrowserEdge
            });

        PortableCategoryAuditEntry chromeOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserChrome);
        Assert.Equal(PortableCategoryCleanStatus.SkippedBlockedByProcess, chromeOutcome.Status);
        Assert.Equal(0, chromeOutcome.BytesFreed);
        Assert.Equal(0, chromeOutcome.DeletedCount);

        PortableCategoryAuditEntry edgeOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserEdge);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, edgeOutcome.Status);
        Assert.Equal(edgeDefault.TotalDisposableBytes, edgeOutcome.BytesFreed);

        foreach (string chromeCacheFile in chromeDefault.DisposableFiles)
        {
            Assert.True(File.Exists(chromeCacheFile), $"Running Chrome cache file must remain intact: {chromeCacheFile}");
        }

        foreach (string edgeCacheFile in edgeDefault.DisposableFiles)
        {
            Assert.False(File.Exists(edgeCacheFile), $"Closed Edge cache file should be deleted: {edgeCacheFile}");
        }

        AssertPreciousFilesIntact(chromeDefault.PreciousFiles);
        AssertPreciousFilesIntact(edgeDefault.PreciousFiles);
    }

    [Fact]
    public async Task CleanAsync_ChromeStartsBetweenScanAndClean_SkipsBlockedByProcessAndPreservesAllChromeCacheFiles()
    {
        using IsolatedSandbox sandbox = new();
        ChromiumProfileArtifacts chromeDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Default"),
            "chrome-toctou-default");
        ChromiumProfileArtifacts chromeProfile1 = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Profile 1"),
            "chrome-toctou-p1");
        StampDirectoriesBottomUp(sandbox, sandbox.LocalAppDataPath, CacheTimestampUtc);

        MutableProcessInspector processInspector = new();
        PortableCleanupEngine engine = CreateEngine(sandbox, processInspector: processInspector);

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem chromeScan = FindCategory(scanResult, PortableCategoryIds.BrowserChrome);
        Assert.True(chromeScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, chromeScan.BlockReason);
        Assert.Equal(
            chromeDefault.TotalDisposableBytes + chromeProfile1.TotalDisposableBytes,
            chromeScan.ReclaimableBytes);

        processInspector.Add("chrome");

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.BrowserChrome });

        PortableCategoryAuditEntry chromeOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserChrome);
        Assert.Equal(PortableCategoryCleanStatus.SkippedBlockedByProcess, chromeOutcome.Status);
        Assert.Equal(0, chromeOutcome.BytesFreed);
        Assert.Equal(0, chromeOutcome.DeletedCount);
        Assert.Equal(0, cleanResult.AuditReport.TotalBytesFreed);

        foreach (string cacheFile in chromeDefault.DisposableFiles.Concat(chromeProfile1.DisposableFiles))
        {
            Assert.True(File.Exists(cacheFile), $"TOCTOU Chrome cache file must stay intact: {cacheFile}");
        }

        AssertPreciousFilesIntact(chromeDefault.PreciousFiles);
        AssertPreciousFilesIntact(chromeProfile1.PreciousFiles);
    }

    [Fact]
    public async Task CleanAsync_AppCachesWithAllAppsClosed_DeletesCachesAndPreservesTokensSettingsAndUnrelatedDb()
    {
        using IsolatedSandbox sandbox = new();
        AppCacheFixture fixture = BuildAppCacheFixture(sandbox);
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem appCachesScan = FindCategory(scanResult, PortableCategoryIds.AppCaches);
        Assert.True(appCachesScan.IsSelectable);
        Assert.Equal(fixture.AllDisposableBytes, appCachesScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.AppCaches });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.AppCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(fixture.AllDisposableBytes, outcome.BytesFreed);

        Assert.False(File.Exists(fixture.DiscordCacheFile));
        Assert.False(File.Exists(fixture.DiscordCodeCacheFile));
        Assert.False(File.Exists(fixture.SpotifyCacheFile));
        Assert.False(File.Exists(fixture.ExplorerThumbcacheFile));

        AssertPreciousFilesIntact(fixture.ProtectedFiles);
    }

    [Fact]
    public async Task CleanAsync_AppCachesWithDiscordRunning_PreservesDiscordCacheWhileCleaningSpotifyAndExplorer()
    {
        using IsolatedSandbox sandbox = new();
        AppCacheFixture fixture = BuildAppCacheFixture(sandbox);
        PortableCleanupEngine engine = CreateEngine(
            sandbox,
            processInspector: new StubProcessInspector("Discord"));

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem appCachesScan = FindCategory(scanResult, PortableCategoryIds.AppCaches);
        Assert.True(appCachesScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, appCachesScan.BlockReason);
        Assert.Equal(fixture.NonDiscordDisposableBytes, appCachesScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.AppCaches });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.AppCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(fixture.NonDiscordDisposableBytes, outcome.BytesFreed);

        Assert.True(File.Exists(fixture.DiscordCacheFile));
        Assert.True(File.Exists(fixture.DiscordCodeCacheFile));
        Assert.False(File.Exists(fixture.SpotifyCacheFile));
        Assert.False(File.Exists(fixture.ExplorerThumbcacheFile));

        AssertPreciousFilesIntact(fixture.ProtectedFiles);
    }

    [Fact]
    public async Task ScanAsync_AbsentDevCachesAndBrowsers_OmitsAbsentCategoriesFromResult()
    {
        using IsolatedSandbox sandbox = new();
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableScanResult scanResult = await engine.ScanAsync();

        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.DevCaches);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserChrome);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserEdge);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserBrave);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserFirefox);
    }

    [Fact]
    public async Task ScanAndClean_DetectedDevCaches_AreOptInAndCleanedWhenExplicitlySelected()
    {
        using IsolatedSandbox sandbox = new();
        string nugetDir = Path.Combine(sandbox.LocalAppDataPath, "NuGet", "v3-cache");
        string pipDir = Path.Combine(sandbox.LocalAppDataPath, "pip", "cache");
        string nugetFile = sandbox.CreateFile(Path.Combine(nugetDir, "pkg.dat"), new string('N', 512), CacheTimestampUtc);
        string pipFile = sandbox.CreateFile(Path.Combine(pipDir, "wheel.whl"), new string('P', 1024), CacheTimestampUtc);
        StampDirectoriesBottomUp(sandbox, sandbox.LocalAppDataPath, CacheTimestampUtc);

        long expectedBytes = new FileInfo(nugetFile).Length + new FileInfo(pipFile).Length;
        PortableCleanupEngine engine = CreateEngine(sandbox);

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem devCaches = FindCategory(scanResult, PortableCategoryIds.DevCaches);
        Assert.False(devCaches.CheckedByDefault);
        Assert.True(devCaches.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, devCaches.BlockReason);
        Assert.Equal(expectedBytes, devCaches.ReclaimableBytes);
        Assert.Equal(0, scanResult.SafeDefaultReclaimableBytes);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserBrave);
        Assert.DoesNotContain(scanResult.Categories, c => c.Id == PortableCategoryIds.BrowserFirefox);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.DevCaches });

        PortableCategoryAuditEntry outcome = FindOutcome(cleanResult, PortableCategoryIds.DevCaches);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        Assert.Equal(expectedBytes, outcome.BytesFreed);
        Assert.False(File.Exists(nugetFile));
        Assert.False(File.Exists(pipFile));
        Assert.True(Directory.Exists(nugetDir));
        Assert.True(Directory.Exists(pipDir));
    }

    [Theory]
    [InlineData(false, false, PortableCategoryBlockReason.RequiresElevation, PortableCategoryCleanStatus.SkippedRequiresElevation)]
    [InlineData(true, true, PortableCategoryBlockReason.WindowsUpdateActive, PortableCategoryCleanStatus.SkippedWindowsUpdateActive)]
    public async Task ScanAndClean_WindowsUpdateCacheWhenGated_BlocksScanAndRefusesForcedClean(
        bool isElevated,
        bool isWindowsUpdateActive,
        PortableCategoryBlockReason expectedBlockReason,
        PortableCategoryCleanStatus expectedCleanStatus)
    {
        using IsolatedSandbox sandbox = new();
        string updateCab = CreateWindowsUpdateDownloadFile(sandbox, out _);
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: isElevated,
            isWindowsUpdateActive: isWindowsUpdateActive);
        PortableCleanupEngine engine = CreateEngine(sandbox, systemEnvironment: environment);

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem wuScan = FindCategory(scanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.Equal(expectedBlockReason, wuScan.BlockReason);
        Assert.False(wuScan.IsSelectable);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsUpdateCache });

        PortableCategoryAuditEntry wuOutcome = FindOutcome(cleanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.Equal(expectedCleanStatus, wuOutcome.Status);
        Assert.Equal(0, wuOutcome.BytesFreed);
        Assert.Equal(0, wuOutcome.DeletedCount);
        Assert.True(File.Exists(updateCab));
        Assert.Equal("WINDOWS-UPDATE-PAYLOAD", File.ReadAllText(updateCab));
    }

    [Fact]
    public async Task CleanAsync_WindowsUpdateActivatesBetweenScanAndClean_SkipsAndPreservesDownloadFile()
    {
        using IsolatedSandbox sandbox = new();
        string updateCab = CreateWindowsUpdateDownloadFile(sandbox, out long expectedBytes);
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        PortableCleanupEngine engine = CreateEngine(sandbox, systemEnvironment: environment);

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem wuScan = FindCategory(scanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.True(wuScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, wuScan.BlockReason);
        Assert.Equal(expectedBytes, wuScan.ReclaimableBytes);

        environment.IsWindowsUpdateActiveValue = true;

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsUpdateCache });

        PortableCategoryAuditEntry wuOutcome = FindOutcome(cleanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.Equal(PortableCategoryCleanStatus.SkippedWindowsUpdateActive, wuOutcome.Status);
        Assert.Equal(0, wuOutcome.BytesFreed);
        Assert.Equal(0, wuOutcome.DeletedCount);
        Assert.True(File.Exists(updateCab));
        Assert.Equal("WINDOWS-UPDATE-PAYLOAD", File.ReadAllText(updateCab));
    }

    [Fact]
    public async Task CleanAsync_WindowsUpdateCacheWhenElevatedAndIdle_DeletesDownloadFileAndKeepsFolder()
    {
        using IsolatedSandbox sandbox = new();
        string updateCab = CreateWindowsUpdateDownloadFile(sandbox, out long expectedBytes);
        string downloadDir = Path.GetDirectoryName(updateCab)!;
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(
            sandbox,
            isElevated: true,
            isWindowsUpdateActive: false);
        PortableCleanupEngine engine = CreateEngine(sandbox, systemEnvironment: environment);

        PortableScanResult scanResult = await engine.ScanAsync();
        PortableCategoryScanItem wuScan = FindCategory(scanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.True(wuScan.IsSelectable);
        Assert.True(wuScan.CheckedByDefault);
        Assert.Equal(PortableCategoryBlockReason.None, wuScan.BlockReason);
        Assert.Equal(expectedBytes, wuScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.WindowsUpdateCache });

        PortableCategoryAuditEntry wuOutcome = FindOutcome(cleanResult, PortableCategoryIds.WindowsUpdateCache);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, wuOutcome.Status);
        Assert.Equal(expectedBytes, wuOutcome.BytesFreed);
        Assert.Equal(1, wuOutcome.DeletedCount);
        Assert.False(File.Exists(updateCab));
        Assert.True(Directory.Exists(downloadDir));
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        IProcessInspector? processInspector = null,
        StubSystemEnvironmentBoundary? systemEnvironment = null,
        StubRecycleBinBoundary? recycleBin = null)
    {
        string usbDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "usb"));
        PortableEngineBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            processInspector ?? new StubProcessInspector(),
            recycleBin ?? new StubRecycleBinBoundary(),
            systemEnvironment ?? StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        return new PortableCleanupEngine(
            boundaries,
            new PortableStorageManager(usbDir),
            new FixedTimeProvider(FixedNowUtc));
    }

    private static BrowserSuiteFixture BuildFullBrowserSuite(IsolatedSandbox sandbox)
    {
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");

        ChromiumProfileArtifacts chromeDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Default"),
            "chrome-default");
        ChromiumProfileArtifacts chromeProfile1 = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Profile 1"),
            "chrome-profile1");
        ChromiumProfileArtifacts edgeDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Microsoft", "Edge", "User Data", "Default"),
            "edge-default");
        ChromiumProfileArtifacts braveDefault = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "BraveSoftware", "Brave-Browser", "User Data", "Default"),
            "brave-default");
        ChromiumProfileArtifacts braveProfile1 = PopulateChromiumProfile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "BraveSoftware", "Brave-Browser", "User Data", "Profile 1"),
            "brave-profile1");

        string firefoxLocalProfile = Path.Combine(
            sandbox.LocalAppDataPath,
            "Mozilla",
            "Firefox",
            "Profiles",
            "xyz.default-release");
        string firefoxRoamingProfile = Path.Combine(
            roamingAppData,
            "Mozilla",
            "Firefox",
            "Profiles",
            "xyz.default-release");

        string firefoxCache2Dir = Path.Combine(firefoxLocalProfile, "cache2");
        string firefoxEntriesDir = Path.Combine(firefoxCache2Dir, "entries");
        string firefoxEntryFile = sandbox.CreateFile(
            Path.Combine(firefoxEntriesDir, "e001"),
            "FIREFOX-CACHE-ENTRY-001",
            CacheTimestampUtc);
        string firefoxNestedDir = Path.Combine(firefoxEntriesDir, "nested");
        string firefoxNestedFile = sandbox.CreateFile(
            Path.Combine(firefoxNestedDir, "chunk.bin"),
            "FIREFOX-NESTED-CACHE-CHUNK",
            CacheTimestampUtc);
        string firefoxIndexFile = sandbox.CreateFile(
            Path.Combine(firefoxCache2Dir, "index"),
            "FIREFOX-CACHE-INDEX",
            CacheTimestampUtc);

        Dictionary<string, string> preciousFiles = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string relativePath, string content) in FirefoxPreciousFiles)
        {
            string roamingPath = sandbox.CreateFile(
                Path.Combine(firefoxRoamingProfile, relativePath),
                $"roaming:{content}",
                CacheTimestampUtc);
            preciousFiles[roamingPath] = $"roaming:{content}";

            string localSiblingPath = sandbox.CreateFile(
                Path.Combine(firefoxLocalProfile, relativePath),
                $"local:{content}",
                CacheTimestampUtc);
            preciousFiles[localSiblingPath] = $"local:{content}";
        }

        ChromiumProfileArtifacts[] chromiumProfiles =
        [
            chromeDefault,
            chromeProfile1,
            edgeDefault,
            braveDefault,
            braveProfile1
        ];

        List<string> disposableFiles = [firefoxEntryFile, firefoxNestedFile, firefoxIndexFile];
        List<string> disposableSubdirs = [firefoxEntriesDir, firefoxNestedDir];
        List<string> containerDirs = [firefoxCache2Dir];

        foreach (ChromiumProfileArtifacts profile in chromiumProfiles)
        {
            disposableFiles.AddRange(profile.DisposableFiles);
            disposableSubdirs.AddRange(profile.DisposableSubdirectories);
            containerDirs.AddRange(profile.ContainerDirectories);
            foreach (KeyValuePair<string, string> precious in profile.PreciousFiles)
            {
                preciousFiles[precious.Key] = precious.Value;
            }
        }

        StampDirectoriesBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        long firefoxBytes = new FileInfo(firefoxEntryFile).Length
            + new FileInfo(firefoxNestedFile).Length
            + new FileInfo(firefoxIndexFile).Length;

        Dictionary<string, long> expectedByCategory = new(StringComparer.OrdinalIgnoreCase)
        {
            [PortableCategoryIds.BrowserChrome] = chromeDefault.TotalDisposableBytes + chromeProfile1.TotalDisposableBytes,
            [PortableCategoryIds.BrowserEdge] = edgeDefault.TotalDisposableBytes,
            [PortableCategoryIds.BrowserBrave] = braveDefault.TotalDisposableBytes + braveProfile1.TotalDisposableBytes,
            [PortableCategoryIds.BrowserFirefox] = firefoxBytes
        };

        return new BrowserSuiteFixture(
            expectedByCategory,
            disposableFiles,
            disposableSubdirs,
            containerDirs,
            preciousFiles);
    }

    private static ChromiumProfileArtifacts PopulateChromiumProfile(
        IsolatedSandbox sandbox,
        string profileDir,
        string tag)
    {
        string cacheDataDir = Path.Combine(profileDir, "Cache", "Cache_Data");
        string codeCacheDir = Path.Combine(profileDir, "Code Cache");
        string gpuCacheDir = Path.Combine(profileDir, "GPUCache");
        string swCacheDir = Path.Combine(profileDir, "Service Worker", "CacheStorage");
        string dawnCacheDir = Path.Combine(profileDir, "DawnCache");

        string cacheNestedDir = Path.Combine(cacheDataDir, "nested");
        string codeCacheJsDir = Path.Combine(codeCacheDir, "js");
        string gpuNestedDir = Path.Combine(gpuCacheDir, "sub");
        string swSubDir = Path.Combine(swCacheDir, "sub");
        string dawnNestedDir = Path.Combine(dawnCacheDir, "sub");

        string[] disposableFiles =
        [
            sandbox.CreateFile(Path.Combine(cacheDataDir, "f_0001"), $"{tag}-cache-direct", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(cacheNestedDir, "deep.bin"), $"{tag}-cache-nested", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(codeCacheJsDir, "bundle.js"), $"{tag}-code-cache-js", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(gpuCacheDir, "data_0"), $"{tag}-gpu-direct", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(gpuNestedDir, "shader.bin"), $"{tag}-gpu-nested", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(swSubDir, "response.dat"), $"{tag}-sw-cache-sub", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(dawnCacheDir, "pipeline.bin"), $"{tag}-dawn-direct", CacheTimestampUtc),
            sandbox.CreateFile(Path.Combine(dawnNestedDir, "stage.bin"), $"{tag}-dawn-nested", CacheTimestampUtc)
        ];

        string[] disposableSubdirs = [cacheNestedDir, codeCacheJsDir, gpuNestedDir, swSubDir, dawnNestedDir];
        string[] containerDirs = [cacheDataDir, codeCacheDir, gpuCacheDir, swCacheDir, dawnCacheDir];

        Dictionary<string, string> preciousFiles = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string relativePath, string content) in ChromiumPreciousFiles)
        {
            string uniqueContent = $"{tag}:{content}";
            string fullPath = sandbox.CreateFile(
                Path.Combine(profileDir, relativePath),
                uniqueContent,
                CacheTimestampUtc);
            preciousFiles[fullPath] = uniqueContent;
        }

        long totalDisposableBytes = disposableFiles.Sum(filePath => new FileInfo(filePath).Length);
        return new ChromiumProfileArtifacts(
            disposableFiles,
            disposableSubdirs,
            containerDirs,
            preciousFiles,
            totalDisposableBytes);
    }

    private static AppCacheFixture BuildAppCacheFixture(IsolatedSandbox sandbox)
    {
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string discordRoot = Path.Combine(roamingAppData, "discord");
        string spotifyDataDir = Path.Combine(sandbox.LocalAppDataPath, "Spotify", "Data");
        string explorerDir = Path.Combine(sandbox.LocalAppDataPath, "Microsoft", "Windows", "Explorer");

        string discordCacheFile = sandbox.CreateFile(
            Path.Combine(discordRoot, "Cache", "Cache_Data", "f_1"),
            "DISCORD-CACHE-ENTRY",
            CacheTimestampUtc);
        string discordCodeCacheFile = sandbox.CreateFile(
            Path.Combine(discordRoot, "Code Cache", "js", "a.js"),
            "DISCORD-JS-CACHE",
            CacheTimestampUtc);
        string spotifyCacheFile = sandbox.CreateFile(
            Path.Combine(spotifyDataDir, "track.cache"),
            "SPOTIFY-AUDIO-CACHE-PAYLOAD",
            CacheTimestampUtc);
        string explorerThumbcacheFile = sandbox.CreateFile(
            Path.Combine(explorerDir, "thumbcache_256.db"),
            "EXPLORER-THUMBNAIL-CACHE",
            CacheTimestampUtc);

        Dictionary<string, string> protectedFiles = new(StringComparer.OrdinalIgnoreCase);
        string discordTokenPath = sandbox.CreateFile(
            Path.Combine(discordRoot, "Local Storage", "leveldb", "token.ldb"),
            "SACRED-DISCORD-AUTH-TOKEN",
            CacheTimestampUtc);
        protectedFiles[discordTokenPath] = "SACRED-DISCORD-AUTH-TOKEN";

        string discordSettingsPath = sandbox.CreateFile(
            Path.Combine(discordRoot, "settings.json"),
            """{"IS_MAXIMIZED":true}""",
            CacheTimestampUtc);
        protectedFiles[discordSettingsPath] = """{"IS_MAXIMIZED":true}""";

        string unrelatedExplorerDb = sandbox.CreateFile(
            Path.Combine(explorerDir, "unrelated.db"),
            "KEEP-UNRELATED-EXPLORER-DB",
            CacheTimestampUtc);
        protectedFiles[unrelatedExplorerDb] = "KEEP-UNRELATED-EXPLORER-DB";

        StampDirectoriesBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        long discordBytes = new FileInfo(discordCacheFile).Length + new FileInfo(discordCodeCacheFile).Length;
        long nonDiscordBytes = new FileInfo(spotifyCacheFile).Length + new FileInfo(explorerThumbcacheFile).Length;

        return new AppCacheFixture(
            discordCacheFile,
            discordCodeCacheFile,
            spotifyCacheFile,
            explorerThumbcacheFile,
            protectedFiles,
            discordBytes + nonDiscordBytes,
            nonDiscordBytes);
    }

    private static string CreateWindowsUpdateDownloadFile(IsolatedSandbox sandbox, out long fileBytes)
    {
        string windowsDir = Path.Combine(sandbox.RootPath, "Windows");
        string updateCab = sandbox.CreateFile(
            Path.Combine(windowsDir, "SoftwareDistribution", "Download", "update.cab"),
            "WINDOWS-UPDATE-PAYLOAD",
            CacheTimestampUtc);
        StampDirectoriesBottomUp(sandbox, windowsDir, CacheTimestampUtc);
        fileBytes = new FileInfo(updateCab).Length;
        return updateCab;
    }

    private static void StampDirectoriesBottomUp(IsolatedSandbox sandbox, string rootDir, DateTime timestampUtc)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        string[] allDirectories = Directory.GetDirectories(rootDir, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length)
            .ToArray();

        foreach (string directory in allDirectories)
        {
            sandbox.SetDirectoryWriteTimeUtc(directory, timestampUtc);
        }

        sandbox.SetDirectoryWriteTimeUtc(rootDir, timestampUtc);
    }

    private static PortableCategoryScanItem FindCategory(PortableScanResult scanResult, string categoryId) =>
        Assert.Single(
            scanResult.Categories,
            category => string.Equals(category.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    private static PortableCategoryAuditEntry FindOutcome(PortableCleanResult cleanResult, string categoryId) =>
        Assert.Single(
            cleanResult.AuditReport.CategoryOutcomes,
            entry => string.Equals(entry.CategoryId, categoryId, StringComparison.OrdinalIgnoreCase));

    private static void AssertPreciousFilesIntact(IReadOnlyDictionary<string, string> preciousFiles)
    {
        foreach (KeyValuePair<string, string> entry in preciousFiles)
        {
            Assert.True(File.Exists(entry.Key), $"Precious file must remain untouched: {entry.Key}");
            Assert.Equal(entry.Value, File.ReadAllText(entry.Key));
        }
    }

    private sealed class MutableProcessInspector : IProcessInspector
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

    private sealed record ChromiumProfileArtifacts(
        IReadOnlyList<string> DisposableFiles,
        IReadOnlyList<string> DisposableSubdirectories,
        IReadOnlyList<string> ContainerDirectories,
        IReadOnlyDictionary<string, string> PreciousFiles,
        long TotalDisposableBytes);

    private sealed record BrowserSuiteFixture(
        IReadOnlyDictionary<string, long> ExpectedBytesByCategory,
        IReadOnlyList<string> DisposableCacheFiles,
        IReadOnlyList<string> DisposableCacheSubdirectories,
        IReadOnlyList<string> CacheContainerDirectories,
        IReadOnlyDictionary<string, string> PreciousFiles);

    private sealed record AppCacheFixture(
        string DiscordCacheFile,
        string DiscordCodeCacheFile,
        string SpotifyCacheFile,
        string ExplorerThumbcacheFile,
        IReadOnlyDictionary<string, string> ProtectedFiles,
        long AllDisposableBytes,
        long NonDiscordDisposableBytes);
}
