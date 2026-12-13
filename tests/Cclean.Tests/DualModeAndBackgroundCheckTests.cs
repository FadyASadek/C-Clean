using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Portable;
using Cclean.Safety;
using Cclean.Storage;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class DualModeAndBackgroundCheckTests
{
    private const long OneGiB = 1024L * 1024 * 1024;
    private const long FiveHundredGiB = 500L * OneGiB;
    private const long LowFreeSpaceBytes = 10L * OneGiB;
    private const long HealthyFreeSpaceBytes = 100L * OneGiB;
    private const long AbundantFreeSpaceBytes = 120L * OneGiB;
    private const long FastDriftThresholdBytes = 100L * 1024;
    private const int BaselineFileBytes = 16 * 1024;
    private const int LargeGrowthFileBytes = 150 * 1024;
    private const string ExpectedBackgroundCheckSource = "background-check";

    private static readonly DateTimeOffset FixedNowUtc = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PortableStorageManager_DetectRuntimeModeAndCreateAutoDetected_ResolvesPortableMarkerVsInstalledDesktopAndExplicitDataDir()
    {
        using IsolatedSandbox sandbox = new();
        string sandboxLocalAppData = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "sandbox-localappdata"));

        string markerBaseDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "portable-marker-app"));
        sandbox.CreateFile(Path.Combine(markerBaseDir, PortableStorageManager.PortableMarkerFileName), string.Empty);

        Assert.Equal(PortableRuntimeMode.PortableUsb, PortableStorageManager.DetectRuntimeMode(markerBaseDir));
        PortableStorageManager markerStorage = PortableStorageManager.CreateAutoDetected(
            markerBaseDir,
            localAppDataOverride: sandboxLocalAppData);

        string expectedMarkerDataDir = Path.Combine(markerBaseDir, PortableStorageManager.PortableDataFolderName);
        Assert.Equal(PortableRuntimeMode.PortableUsb, markerStorage.RuntimeMode);
        Assert.False(markerStorage.IsInstalledDesktopMode);
        Assert.Equal(expectedMarkerDataDir, markerStorage.DataDirectory);
        Assert.Equal(
            Path.Combine(expectedMarkerDataDir, PortableStorageManager.SnapshotDatabaseFileName),
            markerStorage.SnapshotDatabasePath);
        AssertNotOnSystemDrive(markerStorage.DataDirectory);

        string existingDataBaseDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "portable-data-app"));
        string expectedExistingDataDir = sandbox.CreateDirectory(
            Path.Combine(existingDataBaseDir, PortableStorageManager.PortableDataFolderName));

        Assert.Equal(PortableRuntimeMode.PortableUsb, PortableStorageManager.DetectRuntimeMode(existingDataBaseDir));
        PortableStorageManager existingDataStorage = PortableStorageManager.CreateAutoDetected(
            existingDataBaseDir,
            localAppDataOverride: sandboxLocalAppData);

        Assert.Equal(PortableRuntimeMode.PortableUsb, existingDataStorage.RuntimeMode);
        Assert.False(existingDataStorage.IsInstalledDesktopMode);
        Assert.Equal(expectedExistingDataDir, existingDataStorage.DataDirectory);
        Assert.Equal(
            Path.Combine(expectedExistingDataDir, PortableStorageManager.SnapshotDatabaseFileName),
            existingDataStorage.SnapshotDatabasePath);
        AssertNotOnSystemDrive(existingDataStorage.DataDirectory);

        string cleanInstallBaseDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "installed-app"));

        Assert.Equal(PortableRuntimeMode.InstalledDesktop, PortableStorageManager.DetectRuntimeMode(cleanInstallBaseDir));
        PortableStorageManager installedStorage = PortableStorageManager.CreateAutoDetected(
            cleanInstallBaseDir,
            localAppDataOverride: sandboxLocalAppData);

        string expectedInstalledDataDir = Path.Combine(
            sandboxLocalAppData,
            PortableStorageManager.InstalledDataFolderName);
        Assert.Equal(PortableRuntimeMode.InstalledDesktop, installedStorage.RuntimeMode);
        Assert.True(installedStorage.IsInstalledDesktopMode);
        Assert.Equal(expectedInstalledDataDir, installedStorage.DataDirectory);
        Assert.Equal(
            Path.Combine(expectedInstalledDataDir, PortableStorageManager.SnapshotDatabaseFileName),
            installedStorage.SnapshotDatabasePath);
        AssertNotOnSystemDrive(installedStorage.DataDirectory);

        string explicitOverrideDir = Path.Combine(sandbox.RootPath, "explicit-data-dir");
        PortableStorageManager explicitStorage = PortableStorageManager.CreateAutoDetected(
            markerBaseDir,
            explicitDataDirectory: explicitOverrideDir,
            localAppDataOverride: sandboxLocalAppData);

        Assert.Equal(PortableRuntimeMode.InstalledDesktop, explicitStorage.RuntimeMode);
        Assert.True(explicitStorage.IsInstalledDesktopMode);
        Assert.Equal(explicitOverrideDir, explicitStorage.DataDirectory);
        Assert.Equal(
            Path.Combine(explicitOverrideDir, PortableStorageManager.SnapshotDatabaseFileName),
            explicitStorage.SnapshotDatabasePath);
        Assert.False(Directory.Exists(expectedMarkerDataDir));
        AssertNotOnSystemDrive(explicitStorage.DataDirectory);
    }

    [Theory]
    [InlineData(PortableLanguage.English)]
    [InlineData(PortableLanguage.Arabic)]
    public void BackgroundHealthCheckService_LowFreeSpace_TriggersBilingualNotificationAndDeletesZeroFiles(
        PortableLanguage language)
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "session-trace.tmp"),
            byteCount: 4_096,
            seed: 17,
            seededFiles);
        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.CrashDumpsPath, "worker.dmp"),
            byteCount: 8_192,
            seed: 53,
            seededFiles);
        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.LocalAppDataPath, "Google", "Chrome", "User Data", "Default", "Cache", "data_1"),
            byteCount: 6_144,
            seed: 91,
            seededFiles);

        long expectedTrackedBytes = seededFiles.Values.Sum(payload => (long)payload.Length);
        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(sandbox, FiveHundredGiB, LowFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, $"low-space-{language}");
        SpyNotificationBoundary spy = new(returnValue: true);

        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            new FixedTimeProvider(FixedNowUtc));

        BackgroundHealthCheckResult result = service.RunReadOnlyCheck(storage, language);

        string expectedTitle = LocalizationCatalog.Get(language, PortableTextKeys.NotifyLowSpaceTitle);
        string expectedBody = LocalizationCatalog.Format(
            language,
            PortableTextKeys.NotifyLowSpaceBodyFormat,
            DriftAnalyzer.FormatBytes(LowFreeSpaceBytes),
            "2.0%");

        Assert.Equal(environment.DriveSpace, result.DriveSpace);
        Assert.True(result.SnapshotId > 0);
        Assert.Null(result.PreviousSnapshotId);
        Assert.Equal(expectedTrackedBytes, result.TrackedTotalBytes);
        Assert.Equal(0L, result.DriftGrowthBytes);
        Assert.True(result.IsLowFreeSpace);
        Assert.False(result.IsHighDriftGrowth);
        Assert.True(result.NotificationTriggered);
        Assert.True(result.NotificationDelivered);
        Assert.Equal(expectedTitle, result.NotificationTitle);
        Assert.Equal(expectedBody, result.NotificationBody);

        NotificationMessage delivered = Assert.Single(spy.ReceivedMessages);
        Assert.Equal(expectedTitle, delivered.Title);
        Assert.Equal(expectedBody, delivered.Body);
        Assert.True(delivered.IsWarning);

        AssertNotOnSystemDrive(storage.SnapshotDatabasePath);
        Assert.True(File.Exists(storage.SnapshotDatabasePath));

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        SnapshotRecord? persisted = store.GetSnapshotById(result.SnapshotId);
        Assert.NotNull(persisted);
        Assert.Equal(ExpectedBackgroundCheckSource, persisted.Source);
        Assert.Equal(expectedTrackedBytes, persisted.TotalBytes);
        Assert.Equal(seededFiles.Count, persisted.TotalFiles);
        Assert.Equal(sandbox.DriveRoot, persisted.RootPath, ignoreCase: true);
        Assert.Equal(environment.MachineName, persisted.MachineName);
        Assert.Equal(FixedNowUtc.UtcDateTime, persisted.CapturedAtUtc);

        AssertAllFilesUnchanged(seededFiles);
    }

    [Theory]
    [InlineData(PortableLanguage.English)]
    [InlineData(PortableLanguage.Arabic)]
    public void BackgroundHealthCheckService_HighDriftGrowthBetweenSnapshots_TriggersDriftAlertAndDeletesZeroFiles(
        PortableLanguage language)
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "baseline.tmp"),
            byteCount: BaselineFileBytes,
            seed: 29,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, $"drift-growth-{language}");
        SpyNotificationBoundary spy = new(returnValue: true);

        AdjustableTimeProvider clock = new(FixedNowUtc);
        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            clock,
            driftGrowthAlertBytes: FastDriftThresholdBytes);

        BackgroundHealthCheckResult run1 = service.RunReadOnlyCheck(storage, language);

        Assert.True(run1.SnapshotId > 0);
        Assert.Null(run1.PreviousSnapshotId);
        Assert.Equal(BaselineFileBytes, run1.TrackedTotalBytes);
        Assert.Equal(0L, run1.DriftGrowthBytes);
        Assert.False(run1.IsLowFreeSpace);
        Assert.False(run1.IsHighDriftGrowth);
        Assert.False(run1.NotificationTriggered);
        Assert.False(run1.NotificationDelivered);
        Assert.Null(run1.NotificationTitle);
        Assert.Null(run1.NotificationBody);
        Assert.Empty(spy.ReceivedMessages);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "sudden-growth.tmp"),
            byteCount: LargeGrowthFileBytes,
            seed: 73,
            seededFiles);

        clock.Advance(TimeSpan.FromHours(25));
        BackgroundHealthCheckResult run2 = service.RunReadOnlyCheck(storage, language);

        string expectedTitle = LocalizationCatalog.Get(language, PortableTextKeys.NotifyDriftGrowthTitle);
        string expectedBody = LocalizationCatalog.Format(
            language,
            PortableTextKeys.NotifyDriftGrowthBodyFormat,
            DriftAnalyzer.FormatBytes(run2.DriftGrowthBytes));

        Assert.True(run2.SnapshotId > run1.SnapshotId);
        Assert.Equal(run1.SnapshotId, run2.PreviousSnapshotId);
        Assert.Equal(BaselineFileBytes + LargeGrowthFileBytes, run2.TrackedTotalBytes);
        Assert.Equal(LargeGrowthFileBytes, run2.DriftGrowthBytes);
        Assert.False(run2.IsLowFreeSpace);
        Assert.True(run2.IsHighDriftGrowth);
        Assert.True(run2.NotificationTriggered);
        Assert.True(run2.NotificationDelivered);
        Assert.Equal(expectedTitle, run2.NotificationTitle);
        Assert.Equal(expectedBody, run2.NotificationBody);

        NotificationMessage delivered = Assert.Single(spy.ReceivedMessages);
        Assert.Equal(expectedTitle, delivered.Title);
        Assert.Equal(expectedBody, delivered.Body);
        Assert.True(delivered.IsWarning);

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        Assert.Equal(2, store.ListSnapshotsDescending().Count);

        AssertAllFilesUnchanged(seededFiles);
    }

    [Theory]
    [InlineData(PortableLanguage.English)]
    [InlineData(PortableLanguage.Arabic)]
    public void BackgroundHealthCheckService_LowSpaceAndHighDriftCombined_EmitsCombinedAlertMessage(
        PortableLanguage language)
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "baseline-combined.tmp"),
            byteCount: BaselineFileBytes,
            seed: 41,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, $"combined-{language}");
        SpyNotificationBoundary spy = new(returnValue: true);

        AdjustableTimeProvider clock = new(FixedNowUtc);
        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            clock,
            driftGrowthAlertBytes: FastDriftThresholdBytes);

        BackgroundHealthCheckResult run1 = service.RunReadOnlyCheck(storage, language);
        Assert.False(run1.NotificationTriggered);
        Assert.Empty(spy.ReceivedMessages);

        environment.DriveSpace = new DriveSpaceSnapshot(sandbox.DriveRoot, FiveHundredGiB, LowFreeSpaceBytes);
        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "combined-growth.tmp"),
            byteCount: LargeGrowthFileBytes,
            seed: 83,
            seededFiles);

        clock.Advance(TimeSpan.FromHours(25));
        BackgroundHealthCheckResult run2 = service.RunReadOnlyCheck(storage, language);

        string expectedTitle = LocalizationCatalog.Get(language, PortableTextKeys.NotifyLowSpaceTitle);
        string expectedBody = LocalizationCatalog.Format(
            language,
            PortableTextKeys.NotifyLowSpaceAndDriftBodyFormat,
            DriftAnalyzer.FormatBytes(LowFreeSpaceBytes),
            DriftAnalyzer.FormatBytes(run2.DriftGrowthBytes));

        Assert.Equal(run1.SnapshotId, run2.PreviousSnapshotId);
        Assert.True(run2.IsLowFreeSpace);
        Assert.True(run2.IsHighDriftGrowth);
        Assert.Equal(LargeGrowthFileBytes, run2.DriftGrowthBytes);
        Assert.True(run2.NotificationTriggered);
        Assert.True(run2.NotificationDelivered);
        Assert.Equal(expectedTitle, run2.NotificationTitle);
        Assert.Equal(expectedBody, run2.NotificationBody);

        NotificationMessage delivered = Assert.Single(spy.ReceivedMessages);
        Assert.Equal(expectedTitle, delivered.Title);
        Assert.Equal(expectedBody, delivered.Body);
        Assert.True(delivered.IsWarning);

        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_HealthyDriveAndLowGrowth_RecordsSnapshotWithZeroNotifications()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "healthy-baseline.tmp"),
            byteCount: 8_192,
            seed: 11,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            AbundantFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, "healthy-drive");
        SpyNotificationBoundary spy = new(returnValue: true);

        AdjustableTimeProvider clock = new(FixedNowUtc);
        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            clock,
            driftGrowthAlertBytes: FastDriftThresholdBytes);

        BackgroundHealthCheckResult run1 = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "minor-growth.tmp"),
            byteCount: 4_096,
            seed: 19,
            seededFiles);

        clock.Advance(TimeSpan.FromHours(25));
        BackgroundHealthCheckResult run2 = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        Assert.True(run1.SnapshotId > 0);
        Assert.True(run2.SnapshotId > run1.SnapshotId);
        Assert.Equal(run1.SnapshotId, run2.PreviousSnapshotId);
        Assert.Equal(4_096L, run2.DriftGrowthBytes);
        Assert.False(run1.IsLowFreeSpace);
        Assert.False(run1.IsHighDriftGrowth);
        Assert.False(run1.NotificationTriggered);
        Assert.False(run2.IsLowFreeSpace);
        Assert.False(run2.IsHighDriftGrowth);
        Assert.False(run2.NotificationTriggered);
        Assert.False(run2.NotificationDelivered);
        Assert.Null(run2.NotificationTitle);
        Assert.Null(run2.NotificationBody);
        Assert.Equal(0, spy.CallCount);
        Assert.Empty(spy.ReceivedMessages);

        AssertNotOnSystemDrive(storage.SnapshotDatabasePath);
        Assert.True(File.Exists(storage.SnapshotDatabasePath));

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        IReadOnlyList<SnapshotRecord> snapshots = store.ListSnapshotsDescending();
        Assert.Equal(2, snapshots.Count);
        Assert.All(snapshots, snapshot => Assert.Equal(ExpectedBackgroundCheckSource, snapshot.Source));
        Assert.Equal(12_288L, snapshots[0].TotalBytes);

        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_WhenNotificationThrowsOrReturnsFalse_DoesNotCrashAndReturnsCleanResult()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "notify-edge.tmp"),
            byteCount: 4_096,
            seed: 61,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(sandbox, FiveHundredGiB, LowFreeSpaceBytes);
        WindowsFileSystemBoundary fileSystem = new();
        FixedTimeProvider timeProvider = new(FixedNowUtc);

        string expectedTitle = LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.NotifyLowSpaceTitle);
        string expectedBody = LocalizationCatalog.Format(
            PortableLanguage.English,
            PortableTextKeys.NotifyLowSpaceBodyFormat,
            DriftAnalyzer.FormatBytes(LowFreeSpaceBytes),
            "2.0%");

        PortableStorageManager suppressedStorage = CreateInstalledSandboxStorage(sandbox, "notify-suppressed");
        SpyNotificationBoundary suppressedSpy = new(returnValue: false);
        BackgroundHealthCheckService suppressedService = new(fileSystem, environment, suppressedSpy, timeProvider);

        BackgroundHealthCheckResult suppressedResult = suppressedService.RunReadOnlyCheck(
            suppressedStorage,
            PortableLanguage.English);

        Assert.True(suppressedResult.SnapshotId > 0);
        Assert.True(suppressedResult.IsLowFreeSpace);
        Assert.True(suppressedResult.NotificationTriggered);
        Assert.False(suppressedResult.NotificationDelivered);
        Assert.Equal(expectedTitle, suppressedResult.NotificationTitle);
        Assert.Equal(expectedBody, suppressedResult.NotificationBody);
        Assert.Equal(1, suppressedSpy.CallCount);
        NotificationMessage suppressedMessage = Assert.Single(suppressedSpy.ReceivedMessages);
        Assert.Equal(expectedTitle, suppressedMessage.Title);
        Assert.Equal(expectedBody, suppressedMessage.Body);
        Assert.True(File.Exists(suppressedStorage.SnapshotDatabasePath));

        PortableStorageManager throwingStorage = CreateInstalledSandboxStorage(sandbox, "notify-throwing");
        SpyNotificationBoundary throwingSpy = new(
            returnValue: true,
            exceptionToThrow: new InvalidOperationException("Simulated notification channel failure."));
        BackgroundHealthCheckService throwingService = new(fileSystem, environment, throwingSpy, timeProvider);

        BackgroundHealthCheckResult throwingResult = throwingService.RunReadOnlyCheck(
            throwingStorage,
            PortableLanguage.English);

        Assert.True(throwingResult.SnapshotId > 0);
        Assert.True(throwingResult.IsLowFreeSpace);
        Assert.True(throwingResult.NotificationTriggered);
        Assert.False(throwingResult.NotificationDelivered);
        Assert.Equal(expectedTitle, throwingResult.NotificationTitle);
        Assert.Equal(expectedBody, throwingResult.NotificationBody);
        Assert.Equal(1, throwingSpy.CallCount);
        NotificationMessage throwingMessage = Assert.Single(throwingSpy.ReceivedMessages);
        Assert.Equal(expectedTitle, throwingMessage.Title);
        Assert.Equal(expectedBody, throwingMessage.Body);
        Assert.True(File.Exists(throwingStorage.SnapshotDatabasePath));

        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_UnwritableDatabasePath_StillEvaluatesFreeSpaceAndNotifiesWithoutCrashing()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "unwritable-db-check.tmp"),
            byteCount: 8_192,
            seed: 103,
            seededFiles);

        string appDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "unwritable-db-app"));
        string blockingFilePath = sandbox.CreateFile(
            Path.Combine(sandbox.RootPath, "blocked-data-directory"),
            "regular-file-occupying-data-dir");
        PortableStorageManager storage = PortableStorageManager.CreateAutoDetected(
            appDir,
            explicitDataDirectory: blockingFilePath);

        AssertNotOnSystemDrive(storage.DataDirectory);
        AssertNotOnSystemDrive(storage.SnapshotDatabasePath);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(sandbox, FiveHundredGiB, LowFreeSpaceBytes);
        SpyNotificationBoundary spy = new(returnValue: true);
        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            new FixedTimeProvider(FixedNowUtc));

        BackgroundHealthCheckResult result = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        string expectedTitle = LocalizationCatalog.Get(PortableLanguage.English, PortableTextKeys.NotifyLowSpaceTitle);
        string expectedBody = LocalizationCatalog.Format(
            PortableLanguage.English,
            PortableTextKeys.NotifyLowSpaceBodyFormat,
            DriftAnalyzer.FormatBytes(LowFreeSpaceBytes),
            "2.0%");

        Assert.Equal(0L, result.SnapshotId);
        Assert.Null(result.PreviousSnapshotId);
        Assert.Equal(8_192L, result.TrackedTotalBytes);
        Assert.Equal(0L, result.DriftGrowthBytes);
        Assert.True(result.IsLowFreeSpace);
        Assert.False(result.IsHighDriftGrowth);
        Assert.True(result.NotificationTriggered);
        Assert.True(result.NotificationDelivered);
        Assert.Equal(expectedTitle, result.NotificationTitle);
        Assert.Equal(expectedBody, result.NotificationBody);

        NotificationMessage delivered = Assert.Single(spy.ReceivedMessages);
        Assert.Equal(expectedTitle, delivered.Title);
        Assert.Equal(expectedBody, delivered.Body);

        Assert.False(Directory.Exists(storage.DataDirectory));
        Assert.Equal("regular-file-occupying-data-dir", File.ReadAllText(blockingFilePath));
        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_WhenScanBudgetReached_TruncatesGracefullySuppressesFalseDriftAndStillAlertsLowSpace()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "baseline-budget.tmp"),
            byteCount: BaselineFileBytes,
            seed: 23,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, "scan-budget");
        SpyNotificationBoundary spy = new(returnValue: true);
        WindowsFileSystemBoundary fileSystem = new();

        BackgroundHealthCheckService baselineService = new(
            fileSystem,
            environment,
            spy,
            new FixedTimeProvider(FixedNowUtc),
            driftGrowthAlertBytes: FastDriftThresholdBytes);

        BackgroundHealthCheckResult baseline = baselineService.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(baseline.ScanTruncated);
        Assert.False(baseline.NotificationTriggered);

        for (int index = 0; index < 8; index++)
        {
            SeedDeterministicFile(
                sandbox,
                Path.Combine(sandbox.TempPath, $"burst-{index}.tmp"),
                byteCount: 32 * 1024,
                seed: (byte)(120 + index),
                seededFiles);
        }

        BackgroundHealthCheckService tightEntryBudgetService = new(
            fileSystem,
            environment,
            spy,
            new FixedTimeProvider(FixedNowUtc.AddHours(25)),
            driftGrowthAlertBytes: FastDriftThresholdBytes,
            maxVisitedEntriesPerRoot: 4,
            maxTotalVisitedEntries: 4);

        BackgroundHealthCheckResult truncatedHealthy = tightEntryBudgetService.RunReadOnlyCheck(
            storage,
            PortableLanguage.English);

        Assert.True(truncatedHealthy.ScanTruncated);
        Assert.False(truncatedHealthy.IsLowFreeSpace);
        Assert.False(truncatedHealthy.IsHighDriftGrowth);
        Assert.Equal(0L, truncatedHealthy.DriftGrowthBytes);
        Assert.False(truncatedHealthy.NotificationTriggered);
        Assert.Empty(spy.ReceivedMessages);

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        SnapshotRecord? partialSnapshot = store.GetSnapshotById(truncatedHealthy.SnapshotId);
        Assert.NotNull(partialSnapshot);
        Assert.Equal("background-check-partial", partialSnapshot.Source);

        environment.DriveSpace = new DriveSpaceSnapshot(sandbox.DriveRoot, FiveHundredGiB, LowFreeSpaceBytes);
        SteppingTimeProvider advancingClock = new(FixedNowUtc.AddHours(50), TimeSpan.FromSeconds(2));
        BackgroundHealthCheckService tightTimeBudgetService = new(
            fileSystem,
            environment,
            spy,
            advancingClock,
            driftGrowthAlertBytes: FastDriftThresholdBytes,
            scanTimeBudget: TimeSpan.FromSeconds(1));

        BackgroundHealthCheckResult truncatedLowSpace = tightTimeBudgetService.RunReadOnlyCheck(
            storage,
            PortableLanguage.English);

        Assert.True(truncatedLowSpace.ScanTruncated);
        Assert.True(truncatedLowSpace.IsLowFreeSpace);
        Assert.False(truncatedLowSpace.IsHighDriftGrowth);
        Assert.True(truncatedLowSpace.NotificationTriggered);
        Assert.True(truncatedLowSpace.NotificationDelivered);
        Assert.Single(spy.ReceivedMessages);
        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_RecentCheckWithin24Hours_SkipsScanAndNotificationUntilElapsedOrForced()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "cadence-baseline.tmp"),
            byteCount: BaselineFileBytes,
            seed: 31,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, "cadence-throttle");
        SpyNotificationBoundary spy = new(returnValue: true);
        CountingFileSystemBoundary countingFileSystem = new(new WindowsFileSystemBoundary());
        AdjustableTimeProvider clock = new(FixedNowUtc);

        BackgroundHealthCheckService service = new(
            countingFileSystem,
            environment,
            spy,
            clock,
            driftGrowthAlertBytes: FastDriftThresholdBytes);

        BackgroundHealthCheckResult run1 = service.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(run1.SkippedBecauseRecent);
        Assert.True(run1.SnapshotId > 0);
        Assert.Equal(BaselineFileBytes, run1.TrackedTotalBytes);
        int enumerationsAfterRun1 = countingFileSystem.EnumerationCallCount;
        Assert.True(enumerationsAfterRun1 > 0);

        environment.DriveSpace = new DriveSpaceSnapshot(sandbox.DriveRoot, FiveHundredGiB, LowFreeSpaceBytes);
        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "cadence-growth.tmp"),
            byteCount: LargeGrowthFileBytes,
            seed: 67,
            seededFiles);

        clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
        BackgroundHealthCheckResult skippedRun = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        Assert.True(skippedRun.SkippedBecauseRecent);
        Assert.Equal(0L, skippedRun.SnapshotId);
        Assert.Equal(run1.SnapshotId, skippedRun.PreviousSnapshotId);
        Assert.Equal(run1.TrackedTotalBytes, skippedRun.TrackedTotalBytes);
        Assert.Equal(0L, skippedRun.DriftGrowthBytes);
        Assert.False(skippedRun.IsLowFreeSpace);
        Assert.False(skippedRun.IsHighDriftGrowth);
        Assert.False(skippedRun.NotificationTriggered);
        Assert.False(skippedRun.NotificationDelivered);
        Assert.Null(skippedRun.NotificationTitle);
        Assert.Null(skippedRun.NotificationBody);
        Assert.False(skippedRun.ScanTruncated);
        Assert.Equal(enumerationsAfterRun1, countingFileSystem.EnumerationCallCount);
        Assert.Equal(0, spy.CallCount);

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        Assert.Single(store.ListSnapshotsDescending());

        BackgroundHealthCheckResult forcedRun = service.RunForcedReadOnlyCheck(storage, PortableLanguage.English);

        Assert.False(forcedRun.SkippedBecauseRecent);
        Assert.True(forcedRun.SnapshotId > run1.SnapshotId);
        Assert.Equal(run1.SnapshotId, forcedRun.PreviousSnapshotId);
        Assert.Equal(BaselineFileBytes + LargeGrowthFileBytes, forcedRun.TrackedTotalBytes);
        Assert.Equal(LargeGrowthFileBytes, forcedRun.DriftGrowthBytes);
        Assert.True(forcedRun.IsLowFreeSpace);
        Assert.True(forcedRun.IsHighDriftGrowth);
        Assert.True(forcedRun.NotificationTriggered);
        Assert.True(forcedRun.NotificationDelivered);
        Assert.Equal(1, spy.CallCount);
        Assert.True(countingFileSystem.EnumerationCallCount > enumerationsAfterRun1);
        Assert.Equal(2, store.ListSnapshotsDescending().Count);

        environment.DriveSpace = new DriveSpaceSnapshot(sandbox.DriveRoot, FiveHundredGiB, HealthyFreeSpaceBytes);
        clock.Advance(BackgroundHealthCheckService.DefaultMinimumCheckInterval);
        BackgroundHealthCheckResult exactBoundaryRun = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        Assert.False(exactBoundaryRun.SkippedBecauseRecent);
        Assert.True(exactBoundaryRun.SnapshotId > forcedRun.SnapshotId);
        Assert.Equal(forcedRun.SnapshotId, exactBoundaryRun.PreviousSnapshotId);
        Assert.False(exactBoundaryRun.NotificationTriggered);
        Assert.Equal(3, store.ListSnapshotsDescending().Count);

        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_ClockRollbackBeforeLastSnapshot_DoesNotThrottle()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        SeedDeterministicFile(
            sandbox,
            Path.Combine(sandbox.TempPath, "clock-rollback.tmp"),
            byteCount: BaselineFileBytes,
            seed: 43,
            seededFiles);

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, "clock-rollback");
        SpyNotificationBoundary spy = new(returnValue: true);
        AdjustableTimeProvider clock = new(FixedNowUtc);

        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            clock);

        BackgroundHealthCheckResult run1 = service.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(run1.SkippedBecauseRecent);
        Assert.True(run1.SnapshotId > 0);

        clock.Advance(TimeSpan.FromMinutes(-10));
        BackgroundHealthCheckResult run2 = service.RunReadOnlyCheck(storage, PortableLanguage.English);

        Assert.False(run2.SkippedBecauseRecent);
        Assert.True(run2.SnapshotId > run1.SnapshotId);
        Assert.Equal(run1.SnapshotId, run2.PreviousSnapshotId);

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        Assert.Equal(2, store.ListSnapshotsDescending().Count);
        AssertAllFilesUnchanged(seededFiles);
    }

    [Fact]
    public void BackgroundHealthCheckService_RecentPartialCheckWithin24Hours_ThrottlesUntil24HoursOrForced()
    {
        using IsolatedSandbox sandbox = new();
        Dictionary<string, byte[]> seededFiles = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < 6; index++)
        {
            SeedDeterministicFile(
                sandbox,
                Path.Combine(sandbox.TempPath, $"partial-{index}.tmp"),
                byteCount: 8 * 1024,
                seed: (byte)(70 + index),
                seededFiles);
        }

        StubSystemEnvironmentBoundary environment = CreateSandboxEnvironment(
            sandbox,
            FiveHundredGiB,
            HealthyFreeSpaceBytes);
        PortableStorageManager storage = CreateInstalledSandboxStorage(sandbox, "partial-throttle");
        SpyNotificationBoundary spy = new(returnValue: true);
        AdjustableTimeProvider clock = new(FixedNowUtc);

        BackgroundHealthCheckService service = new(
            new WindowsFileSystemBoundary(),
            environment,
            spy,
            clock,
            maxVisitedEntriesPerRoot: 2,
            maxTotalVisitedEntries: 2);

        BackgroundHealthCheckResult partialRun = service.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(partialRun.SkippedBecauseRecent);
        Assert.True(partialRun.ScanTruncated);
        Assert.True(partialRun.SnapshotId > 0);

        SnapshotStore store = new(storage.SnapshotDatabasePath);
        SnapshotRecord? savedPartial = store.GetSnapshotById(partialRun.SnapshotId);
        Assert.NotNull(savedPartial);
        Assert.Equal("background-check-partial", savedPartial.Source);

        clock.Advance(TimeSpan.FromHours(12));
        BackgroundHealthCheckResult throttledRun = service.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.True(throttledRun.SkippedBecauseRecent);
        Assert.Equal(0L, throttledRun.SnapshotId);
        Assert.Equal(partialRun.SnapshotId, throttledRun.PreviousSnapshotId);
        Assert.Single(store.ListSnapshotsDescending());

        BackgroundHealthCheckResult forcedRun = service.RunForcedReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(forcedRun.SkippedBecauseRecent);
        Assert.True(forcedRun.SnapshotId > partialRun.SnapshotId);
        Assert.Equal(2, store.ListSnapshotsDescending().Count);

        clock.Advance(BackgroundHealthCheckService.DefaultMinimumCheckInterval);
        BackgroundHealthCheckResult elapsedRun = service.RunReadOnlyCheck(storage, PortableLanguage.English);
        Assert.False(elapsedRun.SkippedBecauseRecent);
        Assert.True(elapsedRun.SnapshotId > forcedRun.SnapshotId);
        Assert.Equal(3, store.ListSnapshotsDescending().Count);

        AssertAllFilesUnchanged(seededFiles);
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _currentUtc = startUtc.ToUniversalTime();

        public void Advance(TimeSpan delta) => _currentUtc += delta;

        public override DateTimeOffset GetUtcNow() => _currentUtc;
    }

    private sealed class CountingFileSystemBoundary(IFileSystemBoundary inner) : IFileSystemBoundary
    {
        public int EnumerationCallCount { get; private set; }

        public bool TryGetRawAttributes(string path, out int rawAttributes) =>
            inner.TryGetRawAttributes(path, out rawAttributes);

        public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error) =>
            inner.TryResolveFinalPath(path, out finalPath, out win32Error);

        public string NormalizeLongPath(string path) => inner.NormalizeLongPath(path);

        public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath)
        {
            EnumerationCallCount++;
            return inner.EnumerateEntriesSkippingReparse(directoryPath);
        }

        public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath) =>
            inner.EnumerateAllEntriesForAudit(directoryPath);

        public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc) =>
            inner.TryGetFileMetadata(path, out sizeBytes, out lastWriteTimeUtc);

        public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc) =>
            inner.TryGetDirectoryWriteTimeUtc(path, out lastWriteTimeUtc);

        public bool TryReadTextFile(string path, out string content) =>
            inner.TryReadTextFile(path, out content);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => inner.DeleteEmptyDirectory(path);
    }

    private sealed class SteppingTimeProvider : TimeProvider
    {
        private readonly TimeSpan _step;
        private DateTimeOffset _currentUtc;

        public SteppingTimeProvider(DateTimeOffset startUtc, TimeSpan step)
        {
            _currentUtc = startUtc;
            _step = step;
        }

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset value = _currentUtc;
            _currentUtc += _step;
            return value;
        }
    }

    private static StubSystemEnvironmentBoundary CreateSandboxEnvironment(
        IsolatedSandbox sandbox,
        long totalBytes,
        long freeBytes)
    {
        StubSystemEnvironmentBoundary environment = StubSystemEnvironmentBoundary.ForSandbox(sandbox);
        environment.DriveSpace = new DriveSpaceSnapshot(sandbox.DriveRoot, totalBytes, freeBytes);
        return environment;
    }

    private static PortableStorageManager CreateInstalledSandboxStorage(IsolatedSandbox sandbox, string slotName)
    {
        string installBaseDir = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "install-root", slotName));
        string localAppDataRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "app-storage", slotName));
        return PortableStorageManager.CreateAutoDetected(installBaseDir, localAppDataOverride: localAppDataRoot);
    }

    private static void SeedDeterministicFile(
        IsolatedSandbox sandbox,
        string path,
        int byteCount,
        byte seed,
        IDictionary<string, byte[]> seededFiles)
    {
        string createdPath = sandbox.CreateFileWithSize(path, byteCount);
        byte[] payload = new byte[byteCount];
        for (int index = 0; index < payload.Length; index++)
        {
            payload[index] = unchecked((byte)(seed + (index * 31)));
        }

        File.WriteAllBytes(createdPath, payload);
        seededFiles[createdPath] = payload;
    }

    private static void AssertAllFilesUnchanged(IReadOnlyDictionary<string, byte[]> seededFiles)
    {
        foreach ((string filePath, byte[] expectedBytes) in seededFiles)
        {
            Assert.True(File.Exists(filePath), $"Read-only background check must never delete '{filePath}'.");
            Assert.Equal(expectedBytes, File.ReadAllBytes(filePath));
        }
    }

    private static void AssertNotOnSystemDrive(string path) =>
        Assert.False(
            path.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("C:/", StringComparison.OrdinalIgnoreCase),
            $"Sandbox storage path must never target C:\\: '{path}'.");

    private sealed class SpyNotificationBoundary : INotificationBoundary
    {
        private readonly bool _returnValue;
        private readonly Exception? _exceptionToThrow;
        private readonly List<NotificationMessage> _receivedMessages = [];

        public SpyNotificationBoundary(bool returnValue = true, Exception? exceptionToThrow = null)
        {
            _returnValue = returnValue;
            _exceptionToThrow = exceptionToThrow;
        }

        public int CallCount => _receivedMessages.Count;

        public IReadOnlyList<NotificationMessage> ReceivedMessages => _receivedMessages;

        public bool TryShowNotification(NotificationMessage message)
        {
            _receivedMessages.Add(message);
            if (_exceptionToThrow is not null)
            {
                throw _exceptionToThrow;
            }

            return _returnValue;
        }
    }
}
