using System.Globalization;
using Cclean.Boundaries;
using Cclean.Drift;
using Cclean.Safety;
using Cclean.Storage;
using Microsoft.Data.Sqlite;

namespace Cclean.Portable;

public sealed record BackgroundHealthCheckResult(
    DriveSpaceSnapshot DriveSpace,
    long SnapshotId,
    long? PreviousSnapshotId,
    long TrackedTotalBytes,
    long DriftGrowthBytes,
    bool IsLowFreeSpace,
    bool IsHighDriftGrowth,
    bool NotificationTriggered,
    bool NotificationDelivered,
    string? NotificationTitle,
    string? NotificationBody,
    bool ScanTruncated = false,
    bool SkippedBecauseRecent = false);

public sealed class BackgroundHealthCheckService
{
    public const long DefaultLowFreeSpaceBytes = 15L * 1024 * 1024 * 1024;
    public const double DefaultLowFreeSpacePercent = 10.0;
    public const long DefaultDriftGrowthAlertBytes = 5L * 1024 * 1024 * 1024;
    public const int DefaultMaxVisitedEntriesPerRoot = 10_000;
    public const int DefaultMaxTotalVisitedEntries = 25_000;
    public static readonly TimeSpan DefaultScanTimeBudget = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultMinimumCheckInterval = TimeSpan.FromHours(24);

    private const int ClockCheckStride = 64;
    private static readonly TimeSpan MinimumPerRootTimeSlice = TimeSpan.FromMilliseconds(350);
    private const string SnapshotSource = "background-check";
    private const string PartialSnapshotSource = "background-check-partial";
    private const string FallbackMachineName = "UNKNOWN";

    private static readonly string[] LocalAppDataTrackedSubpaths =
    [
        "Temp",
        "CrashDumps",
        @"Microsoft\Windows\WER",
        @"Google\Chrome\User Data",
        @"Microsoft\Edge\User Data",
        @"BraveSoftware\Brave-Browser\User Data",
        "Opera Software",
        @"Vivaldi\User Data",
        @"Mozilla\Firefox\Profiles",
        "NVIDIA",
        "AMD",
        "D3DSCache",
        @"NuGet\v3-cache",
        "npm-cache",
        @"pip\cache"
    ];

    private readonly IFileSystemBoundary _fileSystem;
    private readonly ISystemEnvironmentBoundary _systemEnvironment;
    private readonly INotificationBoundary _notificationBoundary;
    private readonly TimeProvider _timeProvider;
    private readonly long _lowFreeSpaceBytes;
    private readonly double _lowFreeSpacePercent;
    private readonly long _driftGrowthAlertBytes;
    private readonly TimeSpan _scanTimeBudget;
    private readonly int _maxVisitedEntriesPerRoot;
    private readonly int _maxTotalVisitedEntries;

    public BackgroundHealthCheckService(
        IFileSystemBoundary fileSystem,
        ISystemEnvironmentBoundary systemEnvironment,
        INotificationBoundary notificationBoundary,
        TimeProvider? timeProvider = null,
        long lowFreeSpaceBytes = DefaultLowFreeSpaceBytes,
        double lowFreeSpacePercent = DefaultLowFreeSpacePercent,
        long driftGrowthAlertBytes = DefaultDriftGrowthAlertBytes,
        TimeSpan? scanTimeBudget = null,
        int maxVisitedEntriesPerRoot = DefaultMaxVisitedEntriesPerRoot,
        int maxTotalVisitedEntries = DefaultMaxTotalVisitedEntries)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(systemEnvironment);
        ArgumentNullException.ThrowIfNull(notificationBoundary);
        ArgumentOutOfRangeException.ThrowIfNegative(lowFreeSpaceBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(driftGrowthAlertBytes);
        ValidateLowFreeSpacePercent(lowFreeSpacePercent);
        TimeSpan resolvedScanBudget = scanTimeBudget ?? DefaultScanTimeBudget;
        ValidateScanBudgets(resolvedScanBudget, maxVisitedEntriesPerRoot, maxTotalVisitedEntries);

        _fileSystem = fileSystem;
        _systemEnvironment = systemEnvironment;
        _notificationBoundary = notificationBoundary;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lowFreeSpaceBytes = lowFreeSpaceBytes;
        _lowFreeSpacePercent = lowFreeSpacePercent;
        _driftGrowthAlertBytes = driftGrowthAlertBytes;
        _scanTimeBudget = resolvedScanBudget;
        _maxVisitedEntriesPerRoot = maxVisitedEntriesPerRoot;
        _maxTotalVisitedEntries = maxTotalVisitedEntries;
    }

    public BackgroundHealthCheckResult RunReadOnlyCheck(
        PortableStorageManager storageManager,
        PortableLanguage language,
        IReadOnlyList<string>? trackedRootsOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storageManager);
        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlyCheckExecutionContext context = ResolveCheckContext(storageManager, language, trackedRootsOverride);
        SnapshotRecord? recentCheck = TryFindRecentBackgroundCheck(
            context.StorageManager,
            context.MachineName,
            context.TargetDrive);

        return recentCheck is not null
            ? CreateSkippedResult(context.DriveSpace, recentCheck)
            : ExecuteReadOnlyCheckCore(context, cancellationToken);
    }

    public BackgroundHealthCheckResult RunForcedReadOnlyCheck(
        PortableStorageManager storageManager,
        PortableLanguage language,
        IReadOnlyList<string>? trackedRootsOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storageManager);
        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlyCheckExecutionContext context = ResolveCheckContext(storageManager, language, trackedRootsOverride);
        return ExecuteReadOnlyCheckCore(context, cancellationToken);
    }

    private ReadOnlyCheckExecutionContext ResolveCheckContext(
        PortableStorageManager storageManager,
        PortableLanguage language,
        IReadOnlyList<string>? trackedRootsOverride)
    {
        string targetDrive = PathNormalization.NormalizeDriveRoot(_systemEnvironment.GetSystemDriveRoot());
        DriveSpaceSnapshot driveSpace = _systemEnvironment.GetDriveSpace(targetDrive);
        string machineName = ResolveMachineName();
        return new ReadOnlyCheckExecutionContext(
            storageManager,
            language,
            targetDrive,
            driveSpace,
            machineName,
            trackedRootsOverride);
    }

    private BackgroundHealthCheckResult ExecuteReadOnlyCheckCore(
        ReadOnlyCheckExecutionContext context,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> trackedDirectories = ResolveTrackedDirectories(
            context.TargetDrive,
            context.TrackedRootsOverride);
        TrackedMeasurementSummary measurement = MeasureTrackedDirectories(trackedDirectories, cancellationToken);
        SnapshotPersistenceOutcome persistence = PersistSnapshotSafely(context, measurement);

        AlertEvaluation evaluation = EvaluateAlerts(
            context.DriveSpace,
            measurement.TotalBytes,
            measurement.ScanTruncated,
            persistence.PreviousSnapshot);
        NotificationDeliveryOutcome delivery = NotifyIfAlerted(evaluation, context.DriveSpace, context.Language);

        return new BackgroundHealthCheckResult(
            DriveSpace: context.DriveSpace,
            SnapshotId: persistence.SnapshotId,
            PreviousSnapshotId: persistence.PreviousSnapshot?.Id,
            TrackedTotalBytes: measurement.TotalBytes,
            DriftGrowthBytes: evaluation.DriftGrowthBytes,
            IsLowFreeSpace: evaluation.IsLowFreeSpace,
            IsHighDriftGrowth: evaluation.IsHighDriftGrowth,
            NotificationTriggered: delivery.Triggered,
            NotificationDelivered: delivery.Delivered,
            NotificationTitle: delivery.Title,
            NotificationBody: delivery.Body,
            ScanTruncated: measurement.ScanTruncated,
            SkippedBecauseRecent: false);
    }

    private static BackgroundHealthCheckResult CreateSkippedResult(
        DriveSpaceSnapshot driveSpace,
        SnapshotRecord recentCheck) =>
        new(
            DriveSpace: driveSpace,
            SnapshotId: 0,
            PreviousSnapshotId: recentCheck.Id,
            TrackedTotalBytes: recentCheck.TotalBytes,
            DriftGrowthBytes: 0,
            IsLowFreeSpace: false,
            IsHighDriftGrowth: false,
            NotificationTriggered: false,
            NotificationDelivered: false,
            NotificationTitle: null,
            NotificationBody: null,
            ScanTruncated: false,
            SkippedBecauseRecent: true);

    private SnapshotRecord? TryFindRecentBackgroundCheck(
        PortableStorageManager storageManager,
        string machineName,
        string targetDrive)
    {
        if (!File.Exists(storageManager.SnapshotDatabasePath))
        {
            return null;
        }

        try
        {
            SnapshotStore store = new(storageManager.SnapshotDatabasePath);
            SnapshotRecord? latestCheck = FindLatestBackgroundCheckForScope(store, machineName, targetDrive);
            if (latestCheck is null)
            {
                return null;
            }

            TimeSpan elapsed = _timeProvider.GetUtcNow() - new DateTimeOffset(latestCheck.CapturedAtUtc, TimeSpan.Zero);
            return elapsed >= TimeSpan.Zero && elapsed < DefaultMinimumCheckInterval
                ? latestCheck
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or FormatException)
        {
            // Unreadable or locked snapshot storage degrades gracefully to a normal check.
            return null;
        }
    }

    private static void ValidateScanBudgets(
        TimeSpan scanTimeBudget,
        int maxVisitedEntriesPerRoot,
        int maxTotalVisitedEntries)
    {
        if (scanTimeBudget <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(scanTimeBudget),
                scanTimeBudget,
                "Scan time budget must be greater than zero.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxVisitedEntriesPerRoot, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTotalVisitedEntries, 1);
    }

    private static void ValidateLowFreeSpacePercent(double lowFreeSpacePercent)
    {
        if (double.IsNaN(lowFreeSpacePercent) || lowFreeSpacePercent < 0.0 || lowFreeSpacePercent > 100.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lowFreeSpacePercent),
                lowFreeSpacePercent,
                "Low free space threshold percentage must be between 0 and 100.");
        }
    }

    private IReadOnlyList<string> ResolveTrackedDirectories(
        string targetDrive,
        IReadOnlyList<string>? trackedRootsOverride)
    {
        IEnumerable<string?> rawCandidates = trackedRootsOverride
            ?? EnumerateDefaultCandidatePaths(targetDrive);
        string? requiredDriveRoot = trackedRootsOverride is null ? targetDrive : null;

        HashSet<string> uniqueSafeDirectories = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? candidate in rawCandidates)
        {
            string? safeDirectory = TryResolveSafeTrackedDirectory(candidate, requiredDriveRoot);
            if (safeDirectory is not null)
            {
                uniqueSafeDirectories.Add(safeDirectory);
            }
        }

        return PruneNestedDirectories(uniqueSafeDirectories);
    }

    private string? TryResolveSafeTrackedDirectory(string? candidate, string? requiredDriveRoot)
    {
        string? normalized = TryNormalizeSubpath(candidate);
        if (normalized is null)
        {
            return null;
        }

        if (requiredDriveRoot is not null && !IsOnTargetDrive(normalized, requiredDriveRoot))
        {
            return null;
        }

        return IsExistingSafeDirectory(normalized) ? normalized : null;
    }

    private IEnumerable<string?> EnumerateDefaultCandidatePaths(string targetDrive)
    {
        string? userProfile = ReadTrimmedEnvironmentVariable("USERPROFILE");
        string? localAppData = ReadTrimmedEnvironmentVariable("LOCALAPPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Local");
        string? appData = ReadTrimmedEnvironmentVariable("APPDATA")
            ?? CombineIfBasePresent(userProfile, "AppData", "Roaming");
        string? temp = ReadTrimmedEnvironmentVariable("TEMP")
            ?? ReadTrimmedEnvironmentVariable("TMP")
            ?? CombineIfBasePresent(localAppData, "Temp");
        string winDir = ReadTrimmedEnvironmentVariable("WINDIR")
            ?? ReadTrimmedEnvironmentVariable("SystemRoot")
            ?? Path.Combine(targetDrive, "Windows");

        yield return temp;
        foreach (string relativeSubpath in LocalAppDataTrackedSubpaths)
        {
            yield return CombineIfBasePresent(localAppData, relativeSubpath);
        }

        yield return CombineIfBasePresent(appData, "Opera Software");
        yield return Path.Combine(winDir, "Temp");
    }

    private string? TryNormalizeSubpath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string trimmed = rawPath.Trim();
        if (!PathNormalization.HasValidDriveRootPrefix(trimmed))
        {
            return null;
        }

        string normalized;
        try
        {
            normalized = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                _fileSystem.NormalizeLongPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return PathNormalization.HasValidDriveRootPrefix(normalized) && !PathNormalization.IsDriveRoot(normalized)
            ? normalized
            : null;
    }

    private bool IsExistingSafeDirectory(string normalizedPath) =>
        !HasReparseOrCloudAncestor(normalizedPath)
        && _fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes)
        && IsSafeDirectoryAttributes(rawAttributes);

    private bool HasReparseOrCloudAncestor(string normalizedPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && (FileAttributeFlags.IsReparsePoint(ancestorAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes)))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> PruneNestedDirectories(HashSet<string> uniqueDirectories)
    {
        List<string> retained = [];
        foreach (string candidate in uniqueDirectories
            .OrderBy(path => path.Length)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (!retained.Any(existing => PathNormalization.IsEqualOrDescendantOf(candidate, existing)))
            {
                retained.Add(candidate);
            }
        }

        return retained;
    }

    private TrackedMeasurementSummary MeasureTrackedDirectories(
        IReadOnlyList<string> trackedDirectories,
        CancellationToken cancellationToken)
    {
        List<FolderStatRecord> folderEntries = new(trackedDirectories.Count);
        MeasurementTotals totals = new();
        DateTimeOffset totalDeadlineUtc = _timeProvider.GetUtcNow() + _scanTimeBudget;
        int remainingTotalEntries = _maxTotalVisitedEntries;

        for (int index = 0; index < trackedDirectories.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            if (nowUtc >= totalDeadlineUtc || remainingTotalEntries <= 0)
            {
                totals.MarkTruncated();
                break;
            }

            int remainingRoots = trackedDirectories.Count - index;
            DateTimeOffset rootDeadlineUtc = ComputeRootDeadlineUtc(nowUtc, totalDeadlineUtc, remainingRoots);
            int rootEntryBudget = Math.Min(_maxVisitedEntriesPerRoot, remainingTotalEntries);

            string rootDirectory = trackedDirectories[index];
            DirectoryMeasurement measurement = MeasureSingleDirectory(
                rootDirectory,
                rootEntryBudget,
                rootDeadlineUtc,
                cancellationToken);
            remainingTotalEntries = Math.Max(0, remainingTotalEntries - measurement.VisitedEntries);

            int depth = Math.Max(1, PathNormalization.GetPathSegmentsBelowDriveRoot(rootDirectory).Length);
            folderEntries.Add(new FolderStatRecord(
                rootDirectory,
                depth,
                measurement.SizeBytes,
                measurement.FileCount,
                measurement.DirCount));

            totals.Add(measurement);
        }

        return totals.ToSummary(folderEntries);
    }

    private static DateTimeOffset ComputeRootDeadlineUtc(
        DateTimeOffset nowUtc,
        DateTimeOffset totalDeadlineUtc,
        int remainingRoots)
    {
        TimeSpan remaining = totalDeadlineUtc - nowUtc;
        if (remaining <= TimeSpan.Zero || remainingRoots <= 1)
        {
            return totalDeadlineUtc;
        }

        long equalShareTicks = Math.Max(1L, remaining.Ticks / remainingRoots);
        long boundedMinTicks = Math.Min(remaining.Ticks, MinimumPerRootTimeSlice.Ticks);
        long sliceTicks = Math.Min(remaining.Ticks, Math.Max(equalShareTicks, boundedMinTicks));
        return nowUtc + TimeSpan.FromTicks(sliceTicks);
    }

    private DirectoryMeasurement MeasureSingleDirectory(
        string rootDirectory,
        int maxEntries,
        DateTimeOffset rootDeadlineUtc,
        CancellationToken cancellationToken)
    {
        DirectoryAccumulator accumulator = new();
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (accumulator.VisitedEntries >= maxEntries || _timeProvider.GetUtcNow() >= rootDeadlineUtc)
            {
                accumulator.WasTruncated = true;
                break;
            }

            string currentDirectory = pendingDirectories.Pop();
            AccumulateDirectoryEntries(
                currentDirectory,
                pendingDirectories,
                accumulator,
                maxEntries,
                rootDeadlineUtc,
                cancellationToken);

            if (accumulator.WasTruncated)
            {
                break;
            }
        }

        return accumulator.ToMeasurement();
    }

    private void AccumulateDirectoryEntries(
        string currentDirectory,
        Stack<string> pendingDirectories,
        DirectoryAccumulator accumulator,
        int maxEntries,
        DateTimeOffset rootDeadlineUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _fileSystem.EnumerateEntriesSkippingReparse(currentDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (accumulator.VisitedEntries >= maxEntries
                    || (accumulator.VisitedEntries % ClockCheckStride == 0
                        && _timeProvider.GetUtcNow() >= rootDeadlineUtc))
                {
                    accumulator.WasTruncated = true;
                    break;
                }

                accumulator.VisitedEntries++;
                RecordMeasuredEntry(entry, pendingDirectories, accumulator);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            accumulator.InaccessibleCount++;
        }
    }

    private static void RecordMeasuredEntry(
        DirectoryEntrySnapshot entry,
        Stack<string> pendingDirectories,
        DirectoryAccumulator accumulator)
    {
        if (FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
        {
            accumulator.SkippedCloudCount++;
            return;
        }

        if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes))
        {
            accumulator.SkippedReparseCount++;
            return;
        }

        if (entry.IsDirectory)
        {
            accumulator.DirCount++;
            pendingDirectories.Push(PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(entry.FullPath));
            return;
        }

        accumulator.FileCount++;
        accumulator.SizeBytes += Math.Max(0L, entry.Length);
    }

    private SnapshotPersistenceOutcome PersistSnapshotSafely(
        ReadOnlyCheckExecutionContext context,
        TrackedMeasurementSummary measurement)
    {
        SnapshotMetadata metadata = BuildSnapshotMetadata(context.MachineName, context.TargetDrive, measurement);

        long snapshotId = 0;
        SnapshotRecord? previousSnapshot = null;

        try
        {
            SnapshotStore store = new(context.StorageManager.SnapshotDatabasePath);
            previousSnapshot = FindLatestSnapshotForScope(store, context.MachineName, context.TargetDrive);
            snapshotId = store.SaveSnapshot(metadata, measurement.FolderEntries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Read-only or inaccessible storage degrades gracefully to drive space evaluation.
        }

        return new SnapshotPersistenceOutcome(snapshotId, previousSnapshot);
    }

    private SnapshotMetadata BuildSnapshotMetadata(
        string machineName,
        string targetDrive,
        TrackedMeasurementSummary measurement) =>
        new()
        {
            CapturedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = machineName,
            RootPath = targetDrive,
            Source = measurement.ScanTruncated ? PartialSnapshotSource : SnapshotSource,
            MaxDepth = 1,
            TotalBytes = measurement.TotalBytes,
            TotalFiles = measurement.TotalFiles,
            TotalDirs = measurement.TotalDirs,
            SkippedReparseCount = measurement.SkippedReparseCount,
            SkippedCloudCount = measurement.SkippedCloudCount,
            InaccessibleCount = measurement.InaccessibleCount
        };

    private static SnapshotRecord? FindLatestSnapshotForScope(
        SnapshotStore store,
        string machineName,
        string targetDrive)
    {
        foreach (SnapshotRecord snapshot in store.ListSnapshotsDescending())
        {
            if (string.Equals(snapshot.Source, SnapshotSource, StringComparison.OrdinalIgnoreCase)
                && MatchesSnapshotScope(snapshot, machineName, targetDrive))
            {
                return snapshot;
            }
        }

        return null;
    }

    private static SnapshotRecord? FindLatestBackgroundCheckForScope(
        SnapshotStore store,
        string machineName,
        string targetDrive)
    {
        foreach (SnapshotRecord snapshot in store.ListSnapshotsDescending())
        {
            if (IsBackgroundCheckSource(snapshot.Source)
                && MatchesSnapshotScope(snapshot, machineName, targetDrive))
            {
                return snapshot;
            }
        }

        return null;
    }

    private static bool IsBackgroundCheckSource(string source) =>
        string.Equals(source, SnapshotSource, StringComparison.OrdinalIgnoreCase)
        || string.Equals(source, PartialSnapshotSource, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSnapshotScope(
        SnapshotRecord snapshot,
        string machineName,
        string targetDrive) =>
        string.Equals(snapshot.MachineName, machineName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(snapshot.RootPath, targetDrive, StringComparison.OrdinalIgnoreCase);

    private AlertEvaluation EvaluateAlerts(
        DriveSpaceSnapshot driveSpace,
        long trackedTotalBytes,
        bool scanTruncated,
        SnapshotRecord? previousSnapshot)
    {
        double freePercent = driveSpace.TotalBytes > 0
            ? (double)driveSpace.FreeBytes / driveSpace.TotalBytes * 100.0
            : 100.0;

        bool isLowFreeSpace = driveSpace.TotalBytes > 0
            && (driveSpace.FreeBytes < _lowFreeSpaceBytes || freePercent < _lowFreeSpacePercent);

        // Partial scans stop on time/entry caps and must not produce false drift alarms from cold-cache jitter.
        long driftGrowthBytes = !scanTruncated && previousSnapshot is not null
            ? Math.Max(0L, trackedTotalBytes - previousSnapshot.TotalBytes)
            : 0L;

        bool isHighDriftGrowth = !scanTruncated
            && previousSnapshot is not null
            && driftGrowthBytes > 0
            && driftGrowthBytes >= _driftGrowthAlertBytes;

        return new AlertEvaluation(freePercent, driftGrowthBytes, isLowFreeSpace, isHighDriftGrowth);
    }

    private NotificationDeliveryOutcome NotifyIfAlerted(
        AlertEvaluation evaluation,
        DriveSpaceSnapshot driveSpace,
        PortableLanguage language)
    {
        if (!evaluation.ShouldNotify)
        {
            return NotificationDeliveryOutcome.None;
        }

        NotificationMessage message = BuildNotificationMessage(evaluation, driveSpace, language);
        bool delivered = TryDeliverNotification(message);
        return new NotificationDeliveryOutcome(true, delivered, message.Title, message.Body);
    }

    private static NotificationMessage BuildNotificationMessage(
        AlertEvaluation evaluation,
        DriveSpaceSnapshot driveSpace,
        PortableLanguage language)
    {
        if (evaluation.IsLowFreeSpace && evaluation.IsHighDriftGrowth)
        {
            return BuildCombinedAlertMessage(driveSpace.FreeBytes, evaluation.DriftGrowthBytes, language);
        }

        if (evaluation.IsLowFreeSpace)
        {
            return BuildLowSpaceAlertMessage(driveSpace.FreeBytes, evaluation.FreePercent, language);
        }

        return BuildDriftGrowthAlertMessage(evaluation.DriftGrowthBytes, language);
    }

    private static NotificationMessage BuildCombinedAlertMessage(
        long freeBytes,
        long driftGrowthBytes,
        PortableLanguage language) =>
        new(
            Title: LocalizationCatalog.Get(language, PortableTextKeys.NotifyLowSpaceTitle),
            Body: LocalizationCatalog.Format(
                language,
                PortableTextKeys.NotifyLowSpaceAndDriftBodyFormat,
                DriftAnalyzer.FormatBytes(freeBytes),
                DriftAnalyzer.FormatBytes(driftGrowthBytes)),
            IsWarning: true);

    private static NotificationMessage BuildLowSpaceAlertMessage(
        long freeBytes,
        double freePercent,
        PortableLanguage language)
    {
        string formattedFreePercent = string.Create(
            CultureInfo.InvariantCulture,
            $"{Math.Clamp(freePercent, 0.0, 100.0):0.0}%");

        return new NotificationMessage(
            Title: LocalizationCatalog.Get(language, PortableTextKeys.NotifyLowSpaceTitle),
            Body: LocalizationCatalog.Format(
                language,
                PortableTextKeys.NotifyLowSpaceBodyFormat,
                DriftAnalyzer.FormatBytes(freeBytes),
                formattedFreePercent),
            IsWarning: true);
    }

    private static NotificationMessage BuildDriftGrowthAlertMessage(
        long driftGrowthBytes,
        PortableLanguage language) =>
        new(
            Title: LocalizationCatalog.Get(language, PortableTextKeys.NotifyDriftGrowthTitle),
            Body: LocalizationCatalog.Format(
                language,
                PortableTextKeys.NotifyDriftGrowthBodyFormat,
                DriftAnalyzer.FormatBytes(driftGrowthBytes)),
            IsWarning: true);

    private bool TryDeliverNotification(NotificationMessage message)
    {
        try
        {
            return _notificationBoundary.TryShowNotification(message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Notification delivery is best-effort and must never crash background monitoring.
            return false;
        }
    }

    private string ResolveMachineName()
    {
        string? rawName = _systemEnvironment.GetMachineName();
        return string.IsNullOrWhiteSpace(rawName) ? FallbackMachineName : rawName.Trim();
    }

    private string? ReadTrimmedEnvironmentVariable(string variableName)
    {
        string? rawValue = _systemEnvironment.GetEnvironmentVariable(variableName);
        return string.IsNullOrWhiteSpace(rawValue) ? null : rawValue.Trim();
    }

    private static string? CombineIfBasePresent(string? basePath, params string[] segments)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return null;
        }

        string combined = basePath;
        foreach (string segment in segments)
        {
            combined = Path.Combine(combined, segment);
        }

        return combined;
    }

    private static bool IsOnTargetDrive(string normalizedPath, string targetDrive) =>
        string.Equals(
            PathNormalization.NormalizeDriveRoot(normalizedPath[..3]),
            targetDrive,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeDirectoryAttributes(int rawAttributes) =>
        FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private sealed record ReadOnlyCheckExecutionContext(
        PortableStorageManager StorageManager,
        PortableLanguage Language,
        string TargetDrive,
        DriveSpaceSnapshot DriveSpace,
        string MachineName,
        IReadOnlyList<string>? TrackedRootsOverride);

    private sealed record DirectoryMeasurement(
        int VisitedEntries,
        long SizeBytes,
        long FileCount,
        long DirCount,
        int SkippedReparseCount,
        int SkippedCloudCount,
        int InaccessibleCount,
        bool WasTruncated);

    private sealed record TrackedMeasurementSummary(
        IReadOnlyList<FolderStatRecord> FolderEntries,
        long TotalBytes,
        long TotalFiles,
        long TotalDirs,
        int SkippedReparseCount,
        int SkippedCloudCount,
        int InaccessibleCount,
        bool ScanTruncated);

    private sealed record SnapshotPersistenceOutcome(
        long SnapshotId,
        SnapshotRecord? PreviousSnapshot);

    private sealed record AlertEvaluation(
        double FreePercent,
        long DriftGrowthBytes,
        bool IsLowFreeSpace,
        bool IsHighDriftGrowth)
    {
        public bool ShouldNotify => IsLowFreeSpace || IsHighDriftGrowth;
    }

    private sealed record NotificationDeliveryOutcome(
        bool Triggered,
        bool Delivered,
        string? Title,
        string? Body)
    {
        public static NotificationDeliveryOutcome None { get; } = new(false, false, null, null);
    }

    private sealed class DirectoryAccumulator
    {
        public int VisitedEntries { get; set; }
        public long SizeBytes { get; set; }
        public long FileCount { get; set; }
        public long DirCount { get; set; }
        public int SkippedReparseCount { get; set; }
        public int SkippedCloudCount { get; set; }
        public int InaccessibleCount { get; set; }
        public bool WasTruncated { get; set; }

        public DirectoryMeasurement ToMeasurement() =>
            new(VisitedEntries, SizeBytes, FileCount, DirCount, SkippedReparseCount, SkippedCloudCount, InaccessibleCount, WasTruncated);
    }

    private sealed class MeasurementTotals
    {
        private long _totalBytes;
        private long _totalFiles;
        private long _totalDirs;
        private int _skippedReparseCount;
        private int _skippedCloudCount;
        private int _inaccessibleCount;
        private bool _scanTruncated;

        public void MarkTruncated() => _scanTruncated = true;

        public void Add(DirectoryMeasurement measurement)
        {
            _totalBytes += measurement.SizeBytes;
            _totalFiles += measurement.FileCount;
            _totalDirs += measurement.DirCount;
            _skippedReparseCount += measurement.SkippedReparseCount;
            _skippedCloudCount += measurement.SkippedCloudCount;
            _inaccessibleCount += measurement.InaccessibleCount;
            _scanTruncated |= measurement.WasTruncated;
        }

        public TrackedMeasurementSummary ToSummary(IReadOnlyList<FolderStatRecord> folderEntries) =>
            new(
                folderEntries,
                _totalBytes,
                _totalFiles,
                _totalDirs,
                _skippedReparseCount,
                _skippedCloudCount,
                _inaccessibleCount,
                _scanTruncated);
    }
}
