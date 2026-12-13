using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Cclean.Boundaries;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class BrowserAndProfileV41Tests
{
    private const long HeuristicTestMinCacheBytes = 1024L;
    private const int Version2MetadataHeaderLength = 28;

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime CacheTimestampUtc = FixedNowUtc.AddHours(-2).UtcDateTime;

    private static readonly (string RelativePath, string Content)[] OperaProtectedProfileFiles =
    [
        ("Login Data", "OPERA-SAVED-PASSWORDS"),
        ("Cookies", "OPERA-COOKIES-SQLITE"),
        (@"Network\Cookies", "OPERA-NETWORK-COOKIES-SQLITE"),
        ("History", "OPERA-BROWSING-HISTORY"),
        ("Bookmarks", """{"roots":{"bookmark_bar":{"children":[]}}}"""),
        ("Preferences", """{"profile":{"name":"OperaUser"}}"""),
        (@"Local Storage\leveldb\0001.ldb", "OPERA-LOCAL-STORAGE"),
        ("Wand", "OPERA-LEGACY-WAND-CREDENTIALS"),
        ("Notes", "OPERA-PERSONAL-NOTES")
    ];

    private static readonly (string RelativePath, string Content)[] VivaldiProtectedProfileFiles =
    [
        ("Login Data", "VIVALDI-SAVED-PASSWORDS"),
        ("Cookies", "VIVALDI-COOKIES-SQLITE"),
        (@"Network\Cookies", "VIVALDI-NETWORK-COOKIES-SQLITE"),
        ("History", "VIVALDI-BROWSING-HISTORY"),
        ("Bookmarks", """{"roots":{"bookmark_bar":{"children":[]}}}"""),
        ("Preferences", """{"profile":{"name":"VivaldiUser"}}""")
    ];

    [Fact]
    public async Task OperaAndOperaGx_CleansLocalAndRoamingDisposableCachesOnly_PreservesAllProfileCredentialsAndCookies()
    {
        using IsolatedSandbox sandbox = new();
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string operaStableLocal = Path.Combine(sandbox.LocalAppDataPath, "Opera Software", "Opera Stable");
        string operaStableRoaming = Path.Combine(roamingAppData, "Opera Software", "Opera Stable");
        string operaGxLocal = Path.Combine(sandbox.LocalAppDataPath, "Opera Software", "Opera GX Stable");
        string operaGxRoaming = Path.Combine(roamingAppData, "Opera Software", "Opera GX Stable");

        string[] operaStableDisposableFiles =
        [
            sandbox.CreateFile(
                Path.Combine(operaStableLocal, "Cache", "Cache_Data", "f_0001"),
                "OPERA-STABLE-HTTP-CACHE",
                CacheTimestampUtc),
            sandbox.CreateFile(
                Path.Combine(operaStableLocal, "System Cache", "Cache_Data", "s_0001"),
                "OPERA-STABLE-SYSTEM-CACHE",
                CacheTimestampUtc),
            sandbox.CreateFile(
                Path.Combine(operaStableLocal, "Code Cache", "js", "bundle"),
                "OPERA-STABLE-JS-CODE-CACHE",
                CacheTimestampUtc),
            sandbox.CreateFile(
                Path.Combine(operaStableRoaming, "GPUCache", "data_0"),
                "OPERA-STABLE-ROAMING-GPU-CACHE",
                CacheTimestampUtc)
        ];

        string[] operaGxDisposableFiles =
        [
            sandbox.CreateFile(
                Path.Combine(operaGxLocal, "Cache", "Cache_Data", "gx_0001"),
                "OPERA-GX-HTTP-CACHE",
                CacheTimestampUtc),
            sandbox.CreateFile(
                Path.Combine(operaGxLocal, "Default", "Code Cache", "js", "gx_bundle"),
                "OPERA-GX-DEFAULT-CODE-CACHE",
                CacheTimestampUtc)
        ];

        string[] cacheContainerDirectories =
        [
            Path.Combine(operaStableLocal, "Cache", "Cache_Data"),
            Path.Combine(operaStableLocal, "System Cache", "Cache_Data"),
            Path.Combine(operaStableLocal, "Code Cache"),
            Path.Combine(operaStableRoaming, "GPUCache"),
            Path.Combine(operaGxLocal, "Cache", "Cache_Data"),
            Path.Combine(operaGxLocal, "Default", "Code Cache")
        ];

        Dictionary<string, string> protectedFiles = new(StringComparer.OrdinalIgnoreCase);
        SeedProtectedFiles(sandbox, operaStableRoaming, "opera-stable", OperaProtectedProfileFiles, protectedFiles);
        SeedProtectedFiles(sandbox, operaGxRoaming, "opera-gx", OperaProtectedProfileFiles, protectedFiles);

        StampDirectoriesBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        long expectedOperaBytes = operaStableDisposableFiles.Sum(file => new FileInfo(file).Length);
        long expectedOperaGxBytes = operaGxDisposableFiles.Sum(file => new FileInfo(file).Length);

        PortableCleanupEngine engine = CreateEngine(sandbox);
        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem operaScan = FindCategory(scanResult, PortableCategoryIds.BrowserOpera);
        Assert.True(operaScan.IsSmartCleanSafe);
        Assert.True(operaScan.CheckedByDefault);
        Assert.True(operaScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, operaScan.BlockReason);
        Assert.Equal(expectedOperaBytes, operaScan.ReclaimableBytes);

        PortableCategoryScanItem operaGxScan = FindCategory(scanResult, PortableCategoryIds.BrowserOperaGx);
        Assert.True(operaGxScan.IsSmartCleanSafe);
        Assert.True(operaGxScan.CheckedByDefault);
        Assert.True(operaGxScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, operaGxScan.BlockReason);
        Assert.Equal(expectedOperaGxBytes, operaGxScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                PortableCategoryIds.BrowserOpera,
                PortableCategoryIds.BrowserOperaGx
            });

        Assert.Equal(expectedOperaBytes + expectedOperaGxBytes, cleanResult.AuditReport.TotalBytesFreed);
        Assert.Equal(0, cleanResult.AuditReport.TotalGuardrailRejectedCount);

        PortableCategoryAuditEntry operaOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserOpera);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, operaOutcome.Status);
        Assert.Equal(expectedOperaBytes, operaOutcome.BytesFreed);

        PortableCategoryAuditEntry operaGxOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserOperaGx);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, operaGxOutcome.Status);
        Assert.Equal(expectedOperaGxBytes, operaGxOutcome.BytesFreed);

        foreach (string cacheFile in operaStableDisposableFiles.Concat(operaGxDisposableFiles))
        {
            Assert.False(File.Exists(cacheFile), $"Expected disposable Opera cache file to be deleted: {cacheFile}");
        }

        foreach (string containerDir in cacheContainerDirectories)
        {
            Assert.True(Directory.Exists(containerDir), $"Expected cache container directory to remain: {containerDir}");
        }

        AssertProtectedFilesIntact(protectedFiles);
    }

    [Theory]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera Stable\Login Data", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera Stable\Network\Cookies", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera GX Stable\Preferences", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera Stable\Wand", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera Stable\Local Storage\leveldb\001.ldb", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Opera Software\Opera Stable\UserSecret.dat", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Vivaldi\User Data\Default\Login Data", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Vivaldi\User Data\Default\Cookies", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Vivaldi\User Data\Profile 1\History", true)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Opera Software\Opera Stable\Cache\Cache_Data\f_0001", false)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Opera Software\Opera Stable\System Cache\Cache_Data\s_0001", false)]
    [InlineData(@"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera GX Stable\GPUCache\data_0", false)]
    [InlineData(@"C:\Users\Ahmed\AppData\Local\Vivaldi\User Data\Default\Cache\Cache_Data\v_0001", false)]
    public void HardProtectedPaths_OperaSoftwareAndVivaldi_HardBlocksTamperedNonCacheAndCredentialPaths(
        string candidatePath,
        bool expectedHardProtected)
    {
        SafetyPolicy tamperedPermissivePolicy = new(
            @"C:\",
            [
                @"C:\Users\Ahmed",
                @"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera Stable",
                @"C:\Users\Ahmed\AppData\Roaming\Opera Software\Opera GX Stable",
                @"C:\Users\Ahmed\AppData\Local\Opera Software\Opera Stable",
                @"C:\Users\Ahmed\AppData\Local\Vivaldi\User Data"
            ]);

        bool isProtected = HardProtectedPaths.IsHardProtected(candidatePath, tamperedPermissivePolicy);

        Assert.Equal(expectedHardProtected, isProtected);
    }

    [Fact]
    public async Task OperaAndVivaldi_WhenBrowserProcessRunning_BlocksScanAndCleanSafely()
    {
        using IsolatedSandbox sandbox = new();
        string operaCacheFile = sandbox.CreateFile(
            Path.Combine(sandbox.LocalAppDataPath, "Opera Software", "Opera Stable", "Cache", "Cache_Data", "f_0001"),
            "OPERA-RUNNING-CACHE",
            CacheTimestampUtc);
        string operaGxCacheFile = sandbox.CreateFile(
            Path.Combine(sandbox.LocalAppDataPath, "Opera Software", "Opera GX Stable", "Cache", "Cache_Data", "gx_0001"),
            "OPERA-GX-RUNNING-CACHE",
            CacheTimestampUtc);
        string vivaldiCacheFile = sandbox.CreateFile(
            Path.Combine(sandbox.LocalAppDataPath, "Vivaldi", "User Data", "Default", "Cache", "Cache_Data", "v_0001"),
            "VIVALDI-RUNNING-CACHE",
            CacheTimestampUtc);
        StampDirectoriesBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        PortableCleanupEngine operaRunningEngine = CreateEngine(
            sandbox,
            processInspector: new StubProcessInspector("opera"));
        PortableScanResult operaRunningScan = await operaRunningEngine.ScanAsync();

        PortableCategoryScanItem operaBlocked = FindCategory(operaRunningScan, PortableCategoryIds.BrowserOpera);
        Assert.Equal(PortableCategoryBlockReason.BrowserRunning, operaBlocked.BlockReason);
        Assert.False(operaBlocked.IsSelectable);
        Assert.True(operaBlocked.ReclaimableBytes > 0);
        Assert.Contains("opera", operaBlocked.ActiveBlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableCategoryScanItem operaGxBlocked = FindCategory(operaRunningScan, PortableCategoryIds.BrowserOperaGx);
        Assert.Equal(PortableCategoryBlockReason.BrowserRunning, operaGxBlocked.BlockReason);
        Assert.False(operaGxBlocked.IsSelectable);
        Assert.True(operaGxBlocked.ReclaimableBytes > 0);
        Assert.Contains("opera", operaGxBlocked.ActiveBlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableCategoryScanItem vivaldiWhenOperaRunning = FindCategory(operaRunningScan, PortableCategoryIds.BrowserVivaldi);
        Assert.Equal(PortableCategoryBlockReason.None, vivaldiWhenOperaRunning.BlockReason);
        Assert.True(vivaldiWhenOperaRunning.IsSelectable);

        PortableCleanResult operaCleanResult = await operaRunningEngine.CleanAsync(
            operaRunningScan,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                PortableCategoryIds.BrowserOpera,
                PortableCategoryIds.BrowserOperaGx
            });

        PortableCategoryAuditEntry operaOutcome = FindOutcome(operaCleanResult, PortableCategoryIds.BrowserOpera);
        Assert.Equal(PortableCategoryCleanStatus.SkippedBlockedByProcess, operaOutcome.Status);
        Assert.Equal(0L, operaOutcome.BytesFreed);
        Assert.Equal(0, operaOutcome.DeletedCount);

        PortableCategoryAuditEntry operaGxOutcome = FindOutcome(operaCleanResult, PortableCategoryIds.BrowserOperaGx);
        Assert.Equal(PortableCategoryCleanStatus.SkippedBlockedByProcess, operaGxOutcome.Status);
        Assert.Equal(0L, operaGxOutcome.BytesFreed);
        Assert.Equal(0, operaGxOutcome.DeletedCount);

        Assert.True(File.Exists(operaCacheFile));
        Assert.True(File.Exists(operaGxCacheFile));

        PortableCleanupEngine vivaldiRunningEngine = CreateEngine(
            sandbox,
            processInspector: new StubProcessInspector("vivaldi"));
        PortableScanResult vivaldiRunningScan = await vivaldiRunningEngine.ScanAsync();

        PortableCategoryScanItem vivaldiBlocked = FindCategory(vivaldiRunningScan, PortableCategoryIds.BrowserVivaldi);
        Assert.Equal(PortableCategoryBlockReason.BrowserRunning, vivaldiBlocked.BlockReason);
        Assert.False(vivaldiBlocked.IsSelectable);
        Assert.True(vivaldiBlocked.ReclaimableBytes > 0);
        Assert.Contains("vivaldi", vivaldiBlocked.ActiveBlockingProcesses, StringComparer.OrdinalIgnoreCase);

        PortableCleanResult vivaldiCleanResult = await vivaldiRunningEngine.CleanAsync(
            vivaldiRunningScan,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.BrowserVivaldi });

        PortableCategoryAuditEntry vivaldiOutcome = FindOutcome(vivaldiCleanResult, PortableCategoryIds.BrowserVivaldi);
        Assert.Equal(PortableCategoryCleanStatus.SkippedBlockedByProcess, vivaldiOutcome.Status);
        Assert.Equal(0L, vivaldiOutcome.BytesFreed);
        Assert.Equal(0, vivaldiOutcome.DeletedCount);

        Assert.True(File.Exists(vivaldiCacheFile));
        Assert.True(File.Exists(operaCacheFile));
        Assert.True(File.Exists(operaGxCacheFile));
    }

    [Fact]
    public async Task Vivaldi_CleansDefaultAndProfile1CachesOnly_AndHeuristicDiscoverySkipsOperaAndVivaldi()
    {
        using IsolatedSandbox sandbox = new();
        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string vivaldiUserData = Path.Combine(sandbox.LocalAppDataPath, "Vivaldi", "User Data");
        string vivaldiDefault = Path.Combine(vivaldiUserData, "Default");
        string vivaldiProfile1 = Path.Combine(vivaldiUserData, "Profile 1");

        string[] vivaldiDisposableFiles =
        [
            sandbox.CreateFileWithSize(
                Path.Combine(vivaldiDefault, "Cache", "Cache_Data", "v_default_0001"),
                4096,
                CacheTimestampUtc),
            sandbox.CreateFileWithSize(
                Path.Combine(vivaldiDefault, "Code Cache", "js", "v_default.js"),
                4096,
                CacheTimestampUtc),
            sandbox.CreateFileWithSize(
                Path.Combine(vivaldiProfile1, "Cache", "Cache_Data", "v_profile1_0001"),
                4096,
                CacheTimestampUtc),
            sandbox.CreateFileWithSize(
                Path.Combine(vivaldiProfile1, "Code Cache", "js", "v_profile1.js"),
                4096,
                CacheTimestampUtc)
        ];

        sandbox.CreateFileWithSize(
            Path.Combine(sandbox.LocalAppDataPath, "Opera Software", "Opera Stable", "Cache", "Cache_Data", "op_0001"),
            8192,
            CacheTimestampUtc);
        sandbox.CreateFileWithSize(
            Path.Combine(roamingAppData, "Opera Software", "Opera GX Stable", "GPUCache", "gx_gpu_0"),
            8192,
            CacheTimestampUtc);

        string controlAppGpuCache = Path.Combine(sandbox.LocalAppDataPath, "UnlistedControlApp", "GPUCache");
        sandbox.CreateFileWithSize(
            Path.Combine(controlAppGpuCache, "shader.bin"),
            4096,
            CacheTimestampUtc);

        Dictionary<string, string> vivaldiProtectedFiles = new(StringComparer.OrdinalIgnoreCase);
        SeedProtectedFiles(sandbox, vivaldiDefault, "vivaldi-default", VivaldiProtectedProfileFiles, vivaldiProtectedFiles);
        SeedProtectedFiles(sandbox, vivaldiProfile1, "vivaldi-profile1", VivaldiProtectedProfileFiles, vivaldiProtectedFiles);

        StampDirectoriesBottomUp(sandbox, sandbox.UserProfilePath, CacheTimestampUtc);

        HeuristicCacheDiscovery heuristicDiscovery = CreateHeuristicDiscovery(sandbox, HeuristicTestMinCacheBytes);
        IReadOnlyList<PortableDiscoveredSubItem> discoveredItems = heuristicDiscovery.Discover(sandbox.DriveRoot);

        PortableDiscoveredSubItem controlItem = Assert.Single(discoveredItems);
        Assert.Equal("UnlistedControlApp", controlItem.AppName);
        Assert.Equal(controlAppGpuCache, controlItem.FullPath, ignoreCase: true);
        Assert.DoesNotContain(discoveredItems, item =>
            item.FullPath.Contains("Opera Software", StringComparison.OrdinalIgnoreCase)
            || item.FullPath.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase));

        long expectedVivaldiBytes = vivaldiDisposableFiles.Sum(file => new FileInfo(file).Length);
        PortableCleanupEngine engine = CreateEngine(sandbox);
        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem vivaldiScan = FindCategory(scanResult, PortableCategoryIds.BrowserVivaldi);
        Assert.True(vivaldiScan.IsSmartCleanSafe);
        Assert.True(vivaldiScan.CheckedByDefault);
        Assert.True(vivaldiScan.IsSelectable);
        Assert.Equal(PortableCategoryBlockReason.None, vivaldiScan.BlockReason);
        Assert.Equal(expectedVivaldiBytes, vivaldiScan.ReclaimableBytes);

        PortableCleanResult cleanResult = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.BrowserVivaldi });

        PortableCategoryAuditEntry vivaldiOutcome = FindOutcome(cleanResult, PortableCategoryIds.BrowserVivaldi);
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, vivaldiOutcome.Status);
        Assert.Equal(expectedVivaldiBytes, vivaldiOutcome.BytesFreed);
        Assert.Equal(0, vivaldiOutcome.GuardrailRejectedCount);

        foreach (string vivaldiCacheFile in vivaldiDisposableFiles)
        {
            Assert.False(File.Exists(vivaldiCacheFile), $"Expected Vivaldi cache file to be deleted: {vivaldiCacheFile}");
        }

        AssertProtectedFilesIntact(vivaldiProtectedFiles);
    }

    [Fact]
    public void TargetUserProfileResolver_TryParseCommandLineArgs_ParsesSpaceAndEqualsFormatsAndIgnoresNoise()
    {
        (string[] Args, bool ExpectedParsed, string? ExpectedProfile, string? ExpectedSid)[] cases =
        [
            (
                ["--verbose", "--target-profile", @"C:\Users\Ahmed", "--lang=ar", "--target-sid", "S-1-5-21-1-2-3-1001"],
                true,
                @"C:\Users\Ahmed",
                "S-1-5-21-1-2-3-1001"
            ),
            (
                ["--unrelated", @"--target-profile=C:\Users\Ahmed", "--target-sid=S-1-12-1-10-20-30-40", "--mode", "portable"],
                true,
                @"C:\Users\Ahmed",
                "S-1-12-1-10-20-30-40"
            ),
            (
                [@"--target-profile=C:\Users\Ahmed", "--ignored-flag"],
                true,
                @"C:\Users\Ahmed",
                null
            ),
            (
                ["--lang", "en", "--target-sid", "S-1-5-21-1-2-3-1001"],
                false,
                null,
                null
            ),
            (
                ["--target-profile", "--target-sid", "S-1-5-21-1-2-3-1001"],
                false,
                null,
                null
            ),
            (
                ["--target-profile=", "--target-sid=S-1-5-21-1-2-3-1001"],
                false,
                null,
                null
            ),
            (
                [],
                false,
                null,
                null
            )
        ];

        foreach ((string[] args, bool expectedParsed, string? expectedProfile, string? expectedSid) in cases)
        {
            bool parsed = TargetUserProfileResolver.TryParseCommandLineArgs(
                args,
                out string? actualProfile,
                out string? actualSid);

            Assert.Equal(expectedParsed, parsed);
            Assert.Equal(expectedProfile, actualProfile);
            Assert.Equal(expectedSid, actualSid);
        }
    }

    [Theory]
    [InlineData("S-1-5-21-100-200-300-1001", true)]
    [InlineData("s-1-5-21-100-200-300-1001", true)]
    [InlineData("S-1-12-1-100-200-300-400", true)]
    [InlineData("S-1-5-21-3623811015-3361044348-30300820-1013", true)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData("S-1-5-21-1-2", false)]
    [InlineData("../S-1-5-21-1-2-3-4", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("S-1-5-21-100-200-300-1001\r\n", false)]
    [InlineData("S-1-5-21-100-200-300-1001\0", false)]
    [InlineData("S-1-5-21-100-200-abc-1001", false)]
    [InlineData("S-1-5-21-100--300-1001", false)]
    [InlineData("S-1-5-21-100-200-300-1001-", false)]
    public void TargetUserProfileResolver_IsValidUserSid_AcceptsLocalDomainAndEntraIdSidsAndRejectsSystemOrTampered(
        string? candidateSid,
        bool expectedValid)
    {
        bool actualValid = TargetUserProfileResolver.IsValidUserSid(candidateSid);

        Assert.Equal(expectedValid, actualValid);
    }

    [Fact]
    public void TargetUserProfileResolver_TryValidate_AcceptsRealSandboxUserProfileAndRejectsTraversalBuiltInsAndJunctions()
    {
        using IsolatedSandbox sandbox = new();
        WindowsFileSystemBoundary fileSystem = new();

        string sandboxUsersRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "Users"));
        string ahmedProfile = sandbox.CreateDirectory(Path.Combine(sandboxUsersRoot, "Ahmed"));
        string ahmedDocuments = sandbox.CreateDirectory(Path.Combine(ahmedProfile, "Documents"));
        string defaultProfile = sandbox.CreateDirectory(Path.Combine(sandboxUsersRoot, "Default"));
        string publicProfile = sandbox.CreateDirectory(Path.Combine(sandboxUsersRoot, "Public"));
        string allUsersProfile = sandbox.CreateDirectory(Path.Combine(sandboxUsersRoot, "All Users"));
        string defaultUserProfile = sandbox.CreateDirectory(Path.Combine(sandboxUsersRoot, "Default User"));
        string outsideTarget = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "OutsideTarget"));
        string evilJunctionProfile = sandbox.CreateJunction(Path.Combine(sandboxUsersRoot, "EvilLink"), outsideTarget);

        bool validWithSid = TargetUserProfileResolver.TryValidate(
            ahmedProfile,
            "s-1-5-21-100-200-300-1001",
            sandbox.DriveRoot,
            fileSystem,
            out TargetUserProfileOverride? overrideWithSid,
            usersDirectoryOverride: sandboxUsersRoot);

        Assert.True(validWithSid);
        Assert.NotNull(overrideWithSid);
        Assert.Equal(ahmedProfile, overrideWithSid.ProfilePath, ignoreCase: true);
        Assert.Equal("S-1-5-21-100-200-300-1001", overrideWithSid.UserSid);
        Assert.Equal(Path.Combine(overrideWithSid.ProfilePath, "AppData", "Local"), overrideWithSid.LocalAppDataPath);
        Assert.Equal(Path.Combine(overrideWithSid.ProfilePath, "AppData", "Roaming"), overrideWithSid.AppDataPath);
        Assert.Equal(Path.Combine(overrideWithSid.ProfilePath, "AppData", "Local", "Temp"), overrideWithSid.TempPath);

        bool validWithInvalidSid = TargetUserProfileResolver.TryValidate(
            ahmedProfile,
            "S-1-5-18",
            sandbox.DriveRoot,
            fileSystem,
            out TargetUserProfileOverride? overrideWithInvalidSid,
            usersDirectoryOverride: sandboxUsersRoot);

        Assert.True(validWithInvalidSid);
        Assert.NotNull(overrideWithInvalidSid);
        Assert.Equal(ahmedProfile, overrideWithInvalidSid.ProfilePath, ignoreCase: true);
        Assert.Null(overrideWithInvalidSid.UserSid);

        bool validWithOmittedSid = TargetUserProfileResolver.TryValidate(
            ahmedProfile,
            null,
            sandbox.DriveRoot,
            fileSystem,
            out TargetUserProfileOverride? overrideWithOmittedSid,
            usersDirectoryOverride: sandboxUsersRoot);

        Assert.True(validWithOmittedSid);
        Assert.NotNull(overrideWithOmittedSid);
        Assert.Equal(ahmedProfile, overrideWithOmittedSid.ProfilePath, ignoreCase: true);
        Assert.Null(overrideWithOmittedSid.UserSid);

        string[] rejectedCandidatePaths =
        [
            defaultProfile,
            publicProfile,
            allUsersProfile,
            defaultUserProfile,
            ahmedDocuments,
            sandboxUsersRoot,
            @"C:\Windows",
            @"\\server\share\Ahmed",
            $@"{sandboxUsersRoot}\..\OutsideTarget",
            $@"{ahmedProfile}\..\Ahmed",
            $"{ahmedProfile}:stream",
            $"\"{ahmedProfile}\"",
            $" {ahmedProfile}",
            $"{ahmedProfile} ",
            evilJunctionProfile
        ];

        foreach (string rejectedPath in rejectedCandidatePaths)
        {
            bool accepted = TargetUserProfileResolver.TryValidate(
                rejectedPath,
                "S-1-5-21-100-200-300-1001",
                sandbox.DriveRoot,
                fileSystem,
                out TargetUserProfileOverride? rejectedOverride,
                usersDirectoryOverride: sandboxUsersRoot);

            Assert.False(accepted, $"Expected TryValidate to reject candidate profile path: '{rejectedPath}'");
            Assert.Null(rejectedOverride);
        }
    }

    [Fact]
    public void WindowsSystemEnvironmentBoundary_TargetUserProfileOverride_AppliesOnlyWhenElevated()
    {
        using IsolatedSandbox sandbox = new();
        string overriddenProfilePath = Path.Combine(sandbox.RootPath, "Users", "Ahmed");
        TargetUserProfileOverride profileOverride = new(overriddenProfilePath, "S-1-5-21-100-200-300-1001");

        WindowsSystemEnvironmentBoundary elevatedBoundary = new(
            processInspector: new StubProcessInspector(),
            targetUserProfile: profileOverride,
            elevationProbe: () => true);

        Assert.True(elevatedBoundary.IsElevated());
        Assert.Equal(profileOverride.ProfilePath, elevatedBoundary.GetEnvironmentVariable("USERPROFILE"));
        Assert.Equal(profileOverride.ProfilePath, elevatedBoundary.GetEnvironmentVariable("userprofile"));
        Assert.Equal(profileOverride.LocalAppDataPath, elevatedBoundary.GetEnvironmentVariable("LOCALAPPDATA"));
        Assert.Equal(profileOverride.AppDataPath, elevatedBoundary.GetEnvironmentVariable("APPDATA"));
        Assert.Equal(profileOverride.TempPath, elevatedBoundary.GetEnvironmentVariable("TEMP"));
        Assert.Equal(profileOverride.TempPath, elevatedBoundary.GetEnvironmentVariable("TMP"));
        string? systemWinDir = Environment.GetEnvironmentVariable("WINDIR");
        Assert.False(string.IsNullOrWhiteSpace(systemWinDir));
        Assert.Equal(systemWinDir, elevatedBoundary.GetEnvironmentVariable("WINDIR"));

        WindowsSystemEnvironmentBoundary nonElevatedBoundary = new(
            processInspector: new StubProcessInspector(),
            targetUserProfile: profileOverride,
            elevationProbe: () => false);

        Assert.False(nonElevatedBoundary.IsElevated());
        Assert.Equal(Environment.GetEnvironmentVariable("USERPROFILE"), nonElevatedBoundary.GetEnvironmentVariable("USERPROFILE"));
        Assert.Equal(Environment.GetEnvironmentVariable("LOCALAPPDATA"), nonElevatedBoundary.GetEnvironmentVariable("LOCALAPPDATA"));
        Assert.Equal(Environment.GetEnvironmentVariable("APPDATA"), nonElevatedBoundary.GetEnvironmentVariable("APPDATA"));
        Assert.Equal(Environment.GetEnvironmentVariable("TEMP"), nonElevatedBoundary.GetEnvironmentVariable("TEMP"));
        Assert.Equal(Environment.GetEnvironmentVariable("TMP"), nonElevatedBoundary.GetEnvironmentVariable("TMP"));
        Assert.NotEqual(profileOverride.ProfilePath, nonElevatedBoundary.GetEnvironmentVariable("USERPROFILE"));
        Assert.NotEqual(profileOverride.LocalAppDataPath, nonElevatedBoundary.GetEnvironmentVariable("LOCALAPPDATA"));
        Assert.NotEqual(profileOverride.TempPath, nonElevatedBoundary.GetEnvironmentVariable("TEMP"));
    }

    [Fact]
    public void RecycleBinAgedService_CreateForTargetUserSid_TargetsSpecifiedUserSidFolder()
    {
        using IsolatedSandbox sandbox = new();
        const string localUserSid = "S-1-5-21-111-222-333-1001";
        const string entraUserSid = "S-1-12-1-111-222-333-400";
        const string invalidTruncatedSid = "S-1-5-21-1-2";

        SeedAgedRecycleBinItem(
            sandbox,
            localUserSid,
            "LOC01.log",
            4096,
            FixedNowUtc.AddDays(-40).UtcDateTime,
            @"C:\Users\Ahmed\local-user-old.log");
        SeedAgedRecycleBinItem(
            sandbox,
            entraUserSid,
            "ENT01.log",
            8192,
            FixedNowUtc.AddDays(-45).UtcDateTime,
            @"C:\Users\EntraUser\entra-user-old.log");
        SeedAgedRecycleBinItem(
            sandbox,
            invalidTruncatedSid,
            "INV01.log",
            16384,
            FixedNowUtc.AddDays(-50).UtcDateTime,
            @"C:\Users\Invalid\must-ignore.log");

        FixedTimeProvider timeProvider = new(FixedNowUtc);
        SandboxRecycleBinRedirectBoundary localBoundary = new(sandbox.RootPath);
        RecycleBinAgedService localUserService = RecycleBinAgedService.CreateForTargetUserSid(
            localBoundary,
            $"  {localUserSid.ToLowerInvariant()}  ",
            timeProvider);

        RecycleBinAgedScanSnapshot localSnapshot = localUserService.InspectSystemDrive(@"C:\", TimeSpan.FromDays(30));

        Assert.Equal(1L, localSnapshot.AgedItemCount);
        Assert.Equal(4096L, localSnapshot.AgedSizeBytes);
        Assert.Equal("local-user-old.log", Assert.Single(localSnapshot.RecentOriginalFileNames));
        Assert.Contains(
            $@"C:\$Recycle.Bin\{localUserSid}",
            localBoundary.QueriedAttributePaths,
            StringComparer.OrdinalIgnoreCase);

        SandboxRecycleBinRedirectBoundary entraBoundary = new(sandbox.RootPath);
        RecycleBinAgedService entraUserService = RecycleBinAgedService.CreateForTargetUserSid(
            entraBoundary,
            entraUserSid,
            timeProvider);

        RecycleBinAgedScanSnapshot entraSnapshot = entraUserService.InspectSystemDrive(@"C:\", TimeSpan.FromDays(30));

        Assert.Equal(1L, entraSnapshot.AgedItemCount);
        Assert.Equal(8192L, entraSnapshot.AgedSizeBytes);
        Assert.Equal("entra-user-old.log", Assert.Single(entraSnapshot.RecentOriginalFileNames));
        Assert.Contains(
            $@"C:\$Recycle.Bin\{entraUserSid}",
            entraBoundary.QueriedAttributePaths,
            StringComparer.OrdinalIgnoreCase);

        string? currentUserSid = RecycleBinAgedService.TryGetCurrentUserSid();
        string?[] invalidSids = ["S-1-5-18", "S-1-5-19", invalidTruncatedSid, $"../{localUserSid}", "", null, "not-a-sid"];
        foreach (string? invalidSid in invalidSids)
        {
            SandboxRecycleBinRedirectBoundary fallbackBoundary = new(sandbox.RootPath);
            RecycleBinAgedService fallbackService = RecycleBinAgedService.CreateForTargetUserSid(
                fallbackBoundary,
                invalidSid,
                timeProvider);

            RecycleBinAgedScanSnapshot fallbackSnapshot = fallbackService.InspectSystemDrive(
                @"C:\",
                TimeSpan.FromDays(30));

            Assert.Equal(0L, fallbackSnapshot.AgedItemCount);
            Assert.Equal(0L, fallbackSnapshot.AgedSizeBytes);
            Assert.Empty(fallbackSnapshot.RecentOriginalFileNames);

            if (string.IsNullOrWhiteSpace(currentUserSid))
            {
                Assert.Empty(fallbackBoundary.QueriedAttributePaths);
            }
            else
            {
                string queriedPath = Assert.Single(fallbackBoundary.QueriedAttributePaths);
                Assert.Equal($@"C:\$Recycle.Bin\{currentUserSid}", queriedPath, ignoreCase: true);
            }
        }
    }

    private static PortableCleanupEngine CreateEngine(
        IsolatedSandbox sandbox,
        IProcessInspector? processInspector = null)
    {
        string usbDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "usb"));
        PortableEngineBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            processInspector ?? new StubProcessInspector(),
            new StubRecycleBinBoundary(),
            StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        return new PortableCleanupEngine(
            boundaries,
            new PortableStorageManager(usbDir),
            new FixedTimeProvider(FixedNowUtc));
    }

    private static HeuristicCacheDiscovery CreateHeuristicDiscovery(
        IsolatedSandbox sandbox,
        long minCacheBytes)
    {
        PortableEngineV3Boundaries passiveV3 = PortableEngineV3Boundaries.CreatePassiveNoOp();
        HeuristicDiscoveryBoundaries boundaries = new(
            new WindowsFileSystemBoundary(),
            new StubProcessInspector(),
            passiveV3.ProcessExecutableInspector,
            passiveV3.FileLockInspector,
            StubSystemEnvironmentBoundary.ForSandbox(sandbox));

        return new HeuristicCacheDiscovery(boundaries, new FixedTimeProvider(FixedNowUtc), minCacheBytes);
    }

    private static void SeedProtectedFiles(
        IsolatedSandbox sandbox,
        string profileDirectory,
        string contentTag,
        IReadOnlyList<(string RelativePath, string Content)> specs,
        Dictionary<string, string> targetDictionary)
    {
        foreach ((string relativePath, string content) in specs)
        {
            string uniqueContent = $"{contentTag}:{content}";
            string fullPath = sandbox.CreateFile(
                Path.Combine(profileDirectory, relativePath),
                uniqueContent,
                CacheTimestampUtc);
            targetDictionary[fullPath] = uniqueContent;
        }
    }

    private static void SeedAgedRecycleBinItem(
        IsolatedSandbox sandbox,
        string userSid,
        string suffix,
        int sizeBytes,
        DateTime deletedAtUtc,
        string originalPath)
    {
        string sidFolder = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "$Recycle.Bin", userSid));
        sandbox.CreateFileWithSize(Path.Combine(sidFolder, "$R" + suffix), sizeBytes, deletedAtUtc);

        string metadataPath = Path.Combine(sidFolder, "$I" + suffix);
        byte[] metadataBytes = BuildVersion2MetadataBytes(sizeBytes, deletedAtUtc, originalPath);
        File.WriteAllBytes(metadataPath, metadataBytes);
        File.SetLastWriteTimeUtc(metadataPath, deletedAtUtc);
    }

    private static byte[] BuildVersion2MetadataBytes(
        long originalSizeBytes,
        DateTime deletedAtUtc,
        string originalPath)
    {
        byte[] pathBytes = Encoding.Unicode.GetBytes(originalPath);
        int charCount = originalPath.Length + 1;
        byte[] buffer = new byte[Version2MetadataHeaderLength + (charCount * 2)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0, 8), 2L);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8, 8), originalSizeBytes);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16, 8), deletedAtUtc.ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), charCount);
        pathBytes.CopyTo(buffer.AsSpan(Version2MetadataHeaderLength));
        return buffer;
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

    private static void AssertProtectedFilesIntact(IReadOnlyDictionary<string, string> protectedFiles)
    {
        foreach (KeyValuePair<string, string> entry in protectedFiles)
        {
            Assert.True(File.Exists(entry.Key), $"Protected profile file must remain untouched: {entry.Key}");
            Assert.Equal(entry.Value, File.ReadAllText(entry.Key));
        }
    }

    private sealed class SandboxRecycleBinRedirectBoundary(string sandboxRoot) : IFileSystemBoundary
    {
        private const string SystemRecycleBinRoot = @"C:\$Recycle.Bin";
        private const string SystemRecycleBinPrefix = @"C:\$Recycle.Bin\";

        private readonly WindowsFileSystemBoundary _inner = new();
        private readonly string _sandboxRoot = Path.GetFullPath(sandboxRoot);
        private readonly ConcurrentQueue<string> _queriedAttributePaths = new();

        public IReadOnlyList<string> QueriedAttributePaths => _queriedAttributePaths.ToArray();

        public bool TryGetRawAttributes(string path, out int rawAttributes)
        {
            _queriedAttributePaths.Enqueue(path);
            return _inner.TryGetRawAttributes(RemapPath(path), out rawAttributes);
        }

        public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error) =>
            _inner.TryResolveFinalPath(RemapPath(path), out finalPath, out win32Error);

        public string NormalizeLongPath(string path) =>
            _inner.NormalizeLongPath(RemapPath(path));

        public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath) =>
            _inner.EnumerateEntriesSkippingReparse(RemapPath(directoryPath));

        public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath) =>
            _inner.EnumerateAllEntriesForAudit(RemapPath(directoryPath));

        public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc) =>
            _inner.TryGetFileMetadata(RemapPath(path), out sizeBytes, out lastWriteTimeUtc);

        public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc) =>
            _inner.TryGetDirectoryWriteTimeUtc(RemapPath(path), out lastWriteTimeUtc);

        public bool TryReadTextFile(string path, out string content) =>
            _inner.TryReadTextFile(RemapPath(path), out content);

        public void DeleteFile(string path) =>
            _inner.DeleteFile(RemapPath(path));

        public void DeleteEmptyDirectory(string path) =>
            _inner.DeleteEmptyDirectory(RemapPath(path));

        private string RemapPath(string path)
        {
            string normalized = path.Replace('/', '\\');
            if (string.Equals(normalized, SystemRecycleBinRoot, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(_sandboxRoot, "$Recycle.Bin");
            }

            if (normalized.StartsWith(SystemRecycleBinPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string relativeTail = normalized[SystemRecycleBinPrefix.Length..];
                string redirected = Path.GetFullPath(Path.Combine(_sandboxRoot, "$Recycle.Bin", relativeTail));
                if (!PathNormalization.IsEqualOrDescendantOf(redirected, _sandboxRoot))
                {
                    throw new InvalidOperationException(
                        $"Redirected path '{redirected}' escapes sandbox '{_sandboxRoot}'.");
                }

                return redirected;
            }

            string fullPath = Path.GetFullPath(path);
            if (!PathNormalization.IsEqualOrDescendantOf(fullPath, _sandboxRoot))
            {
                throw new InvalidOperationException(
                    $"Test refused filesystem access outside sandbox: '{path}'.");
            }

            return fullPath;
        }
    }
}
