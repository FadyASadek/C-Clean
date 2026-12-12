using System.Collections.Concurrent;
using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class ConsumerProtectionAndRecycleBinTests
{
    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime StaleTimestampUtc = FixedNowUtc.AddHours(-72).UtcDateTime;

    [Theory]
    [InlineData(@"C:\Users\Alice\Downloads")]
    [InlineData(@"C:\Users\Alice\Downloads\tax-return.pdf")]
    [InlineData(@"C:\Users\Alice\Desktop\notes.txt")]
    [InlineData(@"C:\Users\Alice\Documents\contract.docx")]
    [InlineData(@"C:\Users\Alice\Pictures\family.jpg")]
    [InlineData(@"C:\Users\Alice\Videos\clip.mp4")]
    [InlineData(@"C:\Users\Alice\Music\track.mp3")]
    [InlineData(@"C:\Users\Alice\Saved Games\save.sav")]
    [InlineData(@"C:\Users\Alice\Favorites\bookmarks.url")]
    [InlineData(@"C:\Users\Alice\Contacts\friend.contact")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\Telegram Desktop\tdata\key_datas")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Packages\5319275A.WhatsAppDesktop_cv1g1gvanyjgm\LocalState\messages.db")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\WhatsApp\databases\msgstore.db")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Cookies")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Login Data")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Profile 1\History")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Local Storage\leveldb\000001.ldb")]
    [InlineData(@"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Local State")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default\logins.json")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default\cookies.sqlite")]
    [InlineData(@"C:\Users\Alice\AppData\Roaming\discord\settings.json")]
    public void PathGuard_PersonalFoldersMessagingAndBrowserCredentials_HardRejectsWithoutTouchingDisk(
        string protectedPath)
    {
        CloudAttributeOverlayBoundary boundary = new(new SystemDriveForbiddenFileSystemBoundary());
        SafetyPolicy permissivePolicy = new(@"C:\", [@"C:\Users\Alice"]);
        PathGuard pathGuard = new(boundary, permissivePolicy);

        PathValidationOutcome outcome = pathGuard.ValidatePath(protectedPath);

        Assert.False(outcome.IsAllowed);
        Assert.Equal(PathGuardStatus.RejectedProtectedPath, outcome.Status);
        Assert.True(PathValidationOutcome.IsHardRejection(outcome.Status));
        Assert.Empty(boundary.HandleOpenCalls);
        Assert.Empty(boundary.DeleteCalls);
    }

    [Fact]
    public void PlanExecutor_TamperedPlanWithMaliciousAllowlistTargetingProtectedConsumerFiles_HardRejectsAllAndPreservesContent()
    {
        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary boundary = new(new SystemDriveForbiddenFileSystemBoundary());

        (string RelativePath, string Content)[] targetSpecs =
        [
            (@"Users\Guest\Downloads\precious.pdf", "PRECIOUS-DOWNLOAD-PDF"),
            (@"Users\Guest\Desktop\work.docx", "DESKTOP-WORK-DOCX"),
            (@"Users\Guest\Documents\thesis.pdf", "GRADUATION-THESIS-PDF"),
            (@"Users\Guest\Pictures\photo.jpg", "FAMILY-PHOTO-JPG"),
            (@"Users\Guest\AppData\Roaming\Telegram Desktop\tdata\session", "TELEGRAM-AUTH-SESSION"),
            (@"Users\Guest\AppData\Local\Google\Chrome\User Data\Default\Login Data", "CHROME-SAVED-LOGINS"),
            (@"Users\Guest\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\Cookies", "SMUGGLED-COOKIES-DB")
        ];

        List<(string FullPath, string ExpectedContent)> createdFiles = new(targetSpecs.Length);
        List<ResolvedAgeDeleteRule> maliciousRules = new(targetSpecs.Length);
        List<AgeDeleteItem> tamperedItems = new(targetSpecs.Length);

        for (int index = 0; index < targetSpecs.Length; index++)
        {
            (string relativePath, string content) = targetSpecs[index];
            string fullPath = sandbox.CreateFile(
                Path.Combine(sandbox.RootPath, relativePath),
                content,
                StaleTimestampUtc);
            FileInfo fileInfo = new(fullPath);

            createdFiles.Add((fullPath, content));
            maliciousRules.Add(new ResolvedAgeDeleteRule
            {
                Id = $"malicious-allowlist-{index}",
                Tier = RuleTier.Safe,
                ResolvedRoot = Path.GetDirectoryName(fullPath)!,
                TargetKind = TargetEntryKind.File,
                EmptyOnly = false,
                GlobPatterns = [],
                MinAgeHours = 0
            });
            tamperedItems.Add(new AgeDeleteItem
            {
                RuleId = $"malicious-allowlist-{index}",
                Path = fullPath,
                EntryKind = TargetEntryKind.File,
                SizeBytes = fileInfo.Length,
                FileCount = 1,
                LastWriteTimeUtc = fileInfo.LastWriteTimeUtc,
                MaxDescendantWriteTimeUtc = fileInfo.LastWriteTimeUtc,
                NestedReparsePointsVerified = 0
            });
        }

        ResolvedConfig maliciousConfig = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            TargetDrive = sandbox.DriveRoot,
            ScanDepth = 4,
            Machine = new ResolvedMachineProfile("GUEST-PC", "MaliciousConfig", sandbox.DevCachePath),
            DefaultDatabasePath = sandbox.DatabasePath,
            UserProfilePath = Path.Combine(sandbox.RootPath, "Users", "Guest"),
            LocalAppDataPath = Path.Combine(sandbox.RootPath, "Users", "Guest", "AppData", "Local"),
            KnownScanRoots = [],
            ActiveDevProcesses = [],
            AgeDeleteRules = maliciousRules,
            ToolCommandRules = [],
            ReportOnlyRules = []
        };

        CleanupPlan tamperedPlan = new()
        {
            SchemaVersion = PlanGenerator.SupportedPlanSchemaVersion,
            GeneratedAtUtc = FixedNowUtc.UtcDateTime,
            MachineName = maliciousConfig.Machine.MachineName,
            ProfileName = maliciousConfig.Machine.ProfileName,
            DevCacheRoot = maliciousConfig.Machine.DevCacheRoot,
            TargetDrive = maliciousConfig.TargetDrive,
            Tier = PlanTier.Safe,
            AgeDeleteItems = tamperedItems,
            ToolCommandItems = [],
            ReportOnlyItems = [],
            WslManualSteps = [],
            SkippedCandidates = []
        };

        PlanExecutor executor = new(
            boundary,
            new StubProcessInspector(),
            new StubToolCommandRunner(),
            new FixedTimeProvider(FixedNowUtc));

        ApplyAuditReport report = executor.Execute(
            tamperedPlan,
            maliciousConfig,
            Path.Combine(sandbox.StatePath, "tampered-consumer-plan.json"));

        Assert.True(report.HasHardRejections);
        Assert.Equal(0, report.DeletedCount);
        Assert.Equal(7, report.RejectedCount);
        Assert.Equal(7, report.AgeDeleteOutcomes.Count);
        Assert.All(report.AgeDeleteOutcomes, outcome =>
            Assert.Equal(AuditActionStatus.RejectedByGuardrail, outcome.Status));
        Assert.Empty(boundary.HandleOpenCalls);
        Assert.Empty(boundary.DeleteCalls);

        foreach ((string fullPath, string expectedContent) in createdFiles)
        {
            Assert.True(File.Exists(fullPath), $"Protected file was unexpectedly deleted: {fullPath}");
            Assert.Equal(expectedContent, File.ReadAllText(fullPath));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"D:\")]
    [InlineData(@"E:\")]
    [InlineData(@"F:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Temp")]
    [InlineData(@"\\server\share")]
    [InlineData(@"relative\path")]
    public void RecycleBin_InvalidOrNonSystemDriveRoot_ThrowsArgumentExceptionBeforeInvokingShell(
        string? badRoot)
    {
        InlineRecycleBinStub stubBoundary = new(new RecycleBinInfo(SizeBytes: 8_192, ItemCount: 4));
        ScopedRecycleBinCleaner cleaner = new(stubBoundary);
        WindowsRecycleBinBoundary win32Boundary = new();

        Assert.Throws<ArgumentException>(() => cleaner.QuerySystemDrive(badRoot));
        Assert.Throws<ArgumentException>(() => cleaner.EmptySystemDrive(badRoot));
        Assert.Empty(stubBoundary.QueryCalls);
        Assert.Empty(stubBoundary.EmptyCalls);

        // Non-C:\ and malformed roots fail ValidateSystemDriveRoot before any shell32.dll P/Invoke.
        Assert.Throws<ArgumentException>(() => win32Boundary.Query(badRoot!));
        Assert.Throws<ArgumentException>(() => win32Boundary.Empty(badRoot!));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"c:\")]
    [InlineData("C:/")]
    [InlineData("c:")]
    public void ScopedRecycleBinCleaner_ValidSystemDriveSpellings_PassesCanonicalSystemDriveRoot(
        string validRootSpelling)
    {
        RecycleBinInfo expectedStats = new(SizeBytes: 4_096, ItemCount: 3);
        InlineRecycleBinStub stubBoundary = new(expectedStats);
        ScopedRecycleBinCleaner cleaner = new(stubBoundary);

        RecycleBinInfo queried = cleaner.QuerySystemDrive(validRootSpelling);
        RecycleBinInfo emptied = cleaner.EmptySystemDrive(validRootSpelling);

        Assert.Equal(expectedStats, queried);
        Assert.Equal(expectedStats, emptied);
        Assert.Equal(2, stubBoundary.QueryCalls.Count);
        Assert.All(stubBoundary.QueryCalls, root => Assert.Equal(@"C:\", root));

        string emptiedRoot = Assert.Single(stubBoundary.EmptyCalls);
        Assert.Equal(@"C:\", emptiedRoot);
    }

    [Fact]
    public void ScopedRecycleBinCleaner_AlreadyEmptySystemDrive_DoesNotInvokeEmptyBoundary()
    {
        InlineRecycleBinStub stubBoundary = new(new RecycleBinInfo(SizeBytes: 0, ItemCount: 0));
        ScopedRecycleBinCleaner cleaner = new(stubBoundary);

        RecycleBinInfo result = cleaner.EmptySystemDrive(@"C:\");

        Assert.Equal(new RecycleBinInfo(0, 0), result);
        Assert.Equal(@"C:\", Assert.Single(stubBoundary.QueryCalls));
        Assert.Empty(stubBoundary.EmptyCalls);
    }

    [Fact]
    public async Task PortableCleanupEngine_RecycleBinOptIn_EmptiesSystemDriveOnlyWhenExplicitlySelected()
    {
        const long ExpectedBinBytes = 12_345_678L;
        const long ExpectedBinItems = 42L;

        using IsolatedSandbox sandbox = new();
        CloudAttributeOverlayBoundary fileSystem = new(new SystemDriveForbiddenFileSystemBoundary());
        InlineRecycleBinStub recycleBin = new(new RecycleBinInfo(ExpectedBinBytes, ExpectedBinItems));
        InlineSystemEnvironmentStub systemEnvironment = new(
            systemDriveRoot: @"C:\",
            sandboxRoot: sandbox.RootPath);
        PortableStorageManager storageManager = new(Path.Combine(sandbox.RootPath, "usb-drive"));

        PortableCleanupEngine engine = new(
            new PortableEngineBoundaries(fileSystem, new StubProcessInspector(), recycleBin, systemEnvironment),
            storageManager,
            new FixedTimeProvider(FixedNowUtc));

        PortableScanResult scanResult = await engine.ScanAsync();

        PortableCategoryScanItem recycleBinCategory = Assert.Single(
            scanResult.Categories,
            category => string.Equals(category.Id, PortableCategoryIds.RecycleBin, StringComparison.Ordinal));
        Assert.Equal(ExpectedBinBytes, recycleBinCategory.ReclaimableBytes);
        Assert.Equal(ExpectedBinItems, recycleBinCategory.ItemCount);
        Assert.False(recycleBinCategory.CheckedByDefault);
        Assert.True(recycleBinCategory.IsSelectable);
        Assert.Equal(0, scanResult.SafeDefaultReclaimableBytes);
        Assert.Empty(recycleBin.EmptyCalls);

        PortableCleanResult unselectedClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Empty(recycleBin.EmptyCalls);
        Assert.Equal(0, unselectedClean.AuditReport.TotalBytesFreed);
        Assert.Equal(0, unselectedClean.AuditReport.TotalDeletedCount);
        PortableCategoryAuditEntry skippedOutcome = Assert.Single(
            unselectedClean.AuditReport.CategoryOutcomes,
            entry => string.Equals(entry.CategoryId, PortableCategoryIds.RecycleBin, StringComparison.Ordinal));
        Assert.Equal(PortableCategoryCleanStatus.SkippedUnselected, skippedOutcome.Status);

        PortableCleanResult selectedClean = await engine.CleanAsync(
            scanResult,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PortableCategoryIds.RecycleBin });

        string emptiedRoot = Assert.Single(recycleBin.EmptyCalls);
        Assert.Equal(@"C:\", emptiedRoot);
        Assert.Equal(ExpectedBinBytes, selectedClean.AuditReport.TotalBytesFreed);
        Assert.Equal((int)ExpectedBinItems, selectedClean.AuditReport.TotalDeletedCount);
        PortableCategoryAuditEntry cleanedOutcome = Assert.Single(
            selectedClean.AuditReport.CategoryOutcomes,
            entry => string.Equals(entry.CategoryId, PortableCategoryIds.RecycleBin, StringComparison.Ordinal));
        Assert.Equal(PortableCategoryCleanStatus.Cleaned, cleanedOutcome.Status);
        Assert.Equal(ExpectedBinBytes, cleanedOutcome.BytesFreed);
        Assert.Equal((int)ExpectedBinItems, cleanedOutcome.DeletedCount);
        Assert.True(selectedClean.SavedAuditToUsb);
        Assert.NotNull(selectedClean.AuditLogPath);
        Assert.False(selectedClean.AuditLogPath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(fileSystem.HandleOpenCalls);
        Assert.Empty(fileSystem.DeleteCalls);
    }

    private sealed class InlineRecycleBinStub : IRecycleBinBoundary
    {
        private readonly ConcurrentQueue<string> _queryCalls = new();
        private readonly ConcurrentQueue<string> _emptyCalls = new();
        private RecycleBinInfo _current;

        public InlineRecycleBinStub(RecycleBinInfo initialInfo)
        {
            _current = initialInfo;
        }

        public IReadOnlyList<string> QueryCalls => _queryCalls.ToArray();

        public IReadOnlyList<string> EmptyCalls => _emptyCalls.ToArray();

        public RecycleBinInfo Query(string rootPath)
        {
            _queryCalls.Enqueue(rootPath);
            return _current;
        }

        public void Empty(string rootPath)
        {
            _emptyCalls.Enqueue(rootPath);
            _current = new RecycleBinInfo(0, 0);
        }
    }

    private sealed class InlineSystemEnvironmentStub : ISystemEnvironmentBoundary
    {
        private readonly string _systemDriveRoot;
        private readonly Dictionary<string, string> _environmentVariables;

        public InlineSystemEnvironmentStub(string systemDriveRoot, string sandboxRoot)
        {
            _systemDriveRoot = systemDriveRoot;
            // Redirect fallback Windows/ProgramData roots into the E:\ sandbox so catalog building never probes C:\.
            _environmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["WINDIR"] = Path.Combine(sandboxRoot, "Windows"),
                ["SystemRoot"] = Path.Combine(sandboxRoot, "Windows"),
                ["ProgramData"] = Path.Combine(sandboxRoot, "ProgramData"),
                ["ALLUSERSPROFILE"] = Path.Combine(sandboxRoot, "ProgramData")
            };
        }

        public string GetSystemDriveRoot() => _systemDriveRoot;

        public DriveSpaceSnapshot GetDriveSpace(string driveRoot) =>
            new(driveRoot, TotalBytes: 500_000_000_000L, FreeBytes: 120_000_000_000L);

        public bool IsElevated() => false;

        public string GetMachineName() => "GUEST-PC";

        public string? GetEnvironmentVariable(string variableName) =>
            _environmentVariables.TryGetValue(variableName, out string? value) ? value : null;

        public string GetCurrentUiLanguageCode() => "en-US";

        public bool IsWindowsUpdateActive() => false;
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
