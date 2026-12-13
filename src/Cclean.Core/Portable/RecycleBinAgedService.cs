using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Cclean.Boundaries;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed class RecycleBinAgedService : IRecycleBinAgedInspector
{
    private const string RecycleBinDirectoryName = "$Recycle.Bin";
    private const string MetadataFilePrefix = "$I";
    private const string PayloadFilePrefix = "$R";
    private const int MinimumMetadataBytes = 28;
    private const int Version1PathOffset = 24;
    private const int Version2PathOffset = 28;
    private const int MaxVersion2PathChars = 32_768;
    private const int MaxMetadataFileBytes = 65_536;
    private const int MaxRecentPreviewCount = 5;
    private const int MaxMeasuredDirectoryEntries = 500_000;
    private const uint TokenQueryAccess = 0x0008u;
    private const int TokenUserInformationClass = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const uint MaxTokenUserBufferBytes = 65_536u;

    private static readonly char[] InvalidSidCharacters = ['\\', '/', ':', '\0'];
    private static readonly RecycleBinAgedScanSnapshot EmptySnapshot = new(0L, 0L, [], []);
    private static readonly RecycleBinAgedCleanOutcome EmptyCleanOutcome = new(0L, 0, 0, 0);

    private readonly IFileSystemBoundary _fileSystem;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, string?> _userRecycleBinFolderResolver;

    public RecycleBinAgedService(
        IFileSystemBoundary fileSystem,
        TimeProvider? timeProvider = null,
        Func<string, string?>? userRecycleBinFolderResolver = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _userRecycleBinFolderResolver = userRecycleBinFolderResolver ?? ResolveCurrentUserRecycleBinFolder;
    }

    public static string? TryGetCurrentUserSid() =>
        OperatingSystem.IsWindows() ? TryResolveCurrentUserSid() : null;

    public static RecycleBinAgedService CreateForTargetUserSid(
        IFileSystemBoundary fileSystem,
        string? targetUserSid,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (!TargetUserProfileResolver.IsValidUserSid(targetUserSid))
        {
            return new RecycleBinAgedService(fileSystem, timeProvider);
        }

        string normalizedSid = targetUserSid.Trim().ToUpperInvariant();
        return new RecycleBinAgedService(
            fileSystem,
            timeProvider,
            validatedRoot => Path.Combine(validatedRoot, RecycleBinDirectoryName, normalizedSid));
    }

    public static bool TryParseRecycleBinMetadataFile(
        ReadOnlySpan<byte> bytes,
        out long originalSizeBytes,
        out DateTime deletedAtUtc,
        out string originalPath)
    {
        originalSizeBytes = 0;
        deletedAtUtc = default;
        originalPath = string.Empty;

        if (bytes.Length < MinimumMetadataBytes)
        {
            return false;
        }

        long version = BinaryPrimitives.ReadInt64LittleEndian(bytes[..8]);
        long parsedSizeBytes = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(8, 8));
        long rawFileTime = BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(16, 8));

        if (parsedSizeBytes < 0 || !TryConvertFileTimeUtc(rawFileTime, out DateTime parsedDeletedAtUtc))
        {
            return false;
        }

        bool pathParsed = version switch
        {
            1L => TryDecodeVersion1Path(bytes[Version1PathOffset..], out originalPath),
            2L => TryDecodeVersion2Path(bytes, out originalPath),
            _ => false
        };

        if (!pathParsed)
        {
            return false;
        }

        originalSizeBytes = parsedSizeBytes;
        deletedAtUtc = parsedDeletedAtUtc;
        return true;
    }

    public RecycleBinAgedScanSnapshot InspectSystemDrive(string rootPath, TimeSpan minAge)
    {
        string validatedRoot = WindowsRecycleBinBoundary.ValidateSystemDriveRoot(rootPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(minAge, TimeSpan.Zero);

        if (!TryResolveCandidateSidFolder(validatedRoot, out string sidFolder)
            || !IsSafeExistingDirectory(sidFolder))
        {
            return EmptySnapshot;
        }

        return InspectFolder(sidFolder, minAge).Snapshot;
    }

    public RecycleBinAgedCleanOutcome CleanAgedSystemDrive(
        string rootPath,
        TimeSpan minAge,
        CancellationToken cancellationToken = default)
    {
        string validatedRoot = WindowsRecycleBinBoundary.ValidateSystemDriveRoot(rootPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(minAge, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryResolveCandidateSidFolder(validatedRoot, out string sidFolder))
        {
            return EmptyCleanOutcome;
        }

        CanonicalResolution sidFolderResolution = ResolveCanonicalSidFolder(sidFolder);
        if (sidFolderResolution.Status == CanonicalResolutionStatus.GuardrailRejected)
        {
            return new RecycleBinAgedCleanOutcome(0L, 0, 0, GuardrailRejectedCount: 1);
        }

        if (sidFolderResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            return EmptyCleanOutcome;
        }

        InternalScanResult freshScan = InspectFolder(sidFolderResolution.CanonicalPath, minAge);
        CleanExecutionContext context = new(sidFolderResolution.CanonicalPath, minAge, cancellationToken);
        CleanProgressCounters counters = new(freshScan.UnsafeAgedPayloadCount);

        foreach (RecycleBinMetadataEntry entry in freshScan.Snapshot.AgedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CleanSingleAgedEntry(entry, context, counters);
        }

        return new RecycleBinAgedCleanOutcome(
            counters.BytesFreed,
            counters.DeletedCount,
            counters.LockedSkippedCount,
            counters.GuardrailRejectedCount);
    }

    private InternalScanResult InspectFolder(string sidFolder, TimeSpan minAge)
    {
        if (!TryEnumerateDirectEntries(sidFolder, out IReadOnlyList<DirectoryEntrySnapshot> directEntries))
        {
            return new InternalScanResult(EmptySnapshot, UnsafeAgedPayloadCount: 0);
        }

        ScanContext scanContext = new(sidFolder, _timeProvider.GetUtcNow().UtcDateTime, minAge);
        ScanAccumulator accumulator = new();

        foreach (DirectoryEntrySnapshot entry in directEntries)
        {
            EvaluateScannedEntry(entry, scanContext, accumulator);
        }

        return accumulator.ToResult();
    }

    private void EvaluateScannedEntry(
        DirectoryEntrySnapshot entry,
        ScanContext scanContext,
        ScanAccumulator accumulator)
    {
        if (!IsEligibleMetadataFileEntry(entry)
            || !TryReadAndParseMetadata(entry.FullPath, out ParsedMetadata metadata))
        {
            return;
        }

        string payloadPath = BuildPayloadPath(scanContext.SidFolder, entry.Name);
        if (!_fileSystem.TryGetRawAttributes(payloadPath, out int payloadAttributes))
        {
            return;
        }

        if (IsReparseOrCloudAttributes(payloadAttributes))
        {
            if (IsAgedEnough(scanContext.NowUtc, metadata.DeletedAtUtc, scanContext.MinAge))
            {
                accumulator.UnsafeAgedPayloadCount++;
            }

            return;
        }

        string displayName = ExtractDisplayFileName(metadata.OriginalPath);
        accumulator.RecentCandidates.Add(new RecentEntryCandidate(displayName, metadata.DeletedAtUtc));

        if (!IsAgedEnough(scanContext.NowUtc, metadata.DeletedAtUtc, scanContext.MinAge))
        {
            return;
        }

        long effectiveSize = ResolveEffectivePayloadSize(payloadPath, payloadAttributes, metadata.OriginalSizeBytes);
        accumulator.AgedBytes += effectiveSize;
        accumulator.AgedEntries.Add(new RecycleBinMetadataEntry(
            entry.FullPath,
            payloadPath,
            displayName,
            effectiveSize,
            metadata.DeletedAtUtc));
    }

    private bool TryReadAndParseMetadata(string metadataPath, out ParsedMetadata metadata)
    {
        metadata = default;
        MetadataReadResult readResult = ReadSafeMetadataBytes(metadataPath);
        if (readResult.Status != MetadataReadStatus.Success
            || !TryParseRecycleBinMetadataFile(
                readResult.Bytes,
                out long originalSizeBytes,
                out DateTime deletedAtUtc,
                out string originalPath))
        {
            return false;
        }

        metadata = new ParsedMetadata(originalSizeBytes, deletedAtUtc, originalPath);
        return true;
    }

    private void CleanSingleAgedEntry(
        RecycleBinMetadataEntry entry,
        CleanExecutionContext context,
        CleanProgressCounters counters)
    {
        PrecheckStatus metadataPrecheck = ReverifyMetadataBeforeDelete(entry.MetadataFilePath, context.MinAge);
        if (metadataPrecheck != PrecheckStatus.Ready)
        {
            RecordPrecheckFailure(metadataPrecheck, counters);
            return;
        }

        CanonicalResolution metadataResolution = ResolveCanonicalDirectChild(
            entry.MetadataFilePath,
            context.CanonicalSidFolder);
        if (metadataResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            RecordCanonicalFailure(metadataResolution.Status, counters);
            return;
        }

        PayloadDeleteStatus payloadStatus = DeletePayloadIfPresent(entry.PayloadPath, context);
        if (payloadStatus == PayloadDeleteStatus.GuardrailRejected)
        {
            counters.GuardrailRejectedCount++;
            return;
        }

        if (payloadStatus == PayloadDeleteStatus.Locked)
        {
            counters.LockedSkippedCount++;
            return;
        }

        DeleteMetadataAfterPayloadRemoved(metadataResolution.CanonicalPath, entry.OriginalSizeBytes, counters);
    }

    private PrecheckStatus ReverifyMetadataBeforeDelete(string metadataPath, TimeSpan minAge)
    {
        MetadataReadResult readResult = ReadSafeMetadataBytes(metadataPath);
        if (readResult.Status == MetadataReadStatus.GuardrailRejected)
        {
            return PrecheckStatus.GuardrailRejected;
        }

        if (readResult.Status == MetadataReadStatus.Locked)
        {
            return PrecheckStatus.Locked;
        }

        if (readResult.Status != MetadataReadStatus.Success
            || !TryParseRecycleBinMetadataFile(readResult.Bytes, out _, out DateTime liveDeletedAtUtc, out _))
        {
            return PrecheckStatus.VanishedOrNotEligible;
        }

        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        return IsAgedEnough(nowUtc, liveDeletedAtUtc, minAge)
            ? PrecheckStatus.Ready
            : PrecheckStatus.VanishedOrNotEligible;
    }

    private PayloadDeleteStatus DeletePayloadIfPresent(string payloadPath, CleanExecutionContext context)
    {
        CanonicalResolution payloadResolution = ResolveCanonicalDirectChild(payloadPath, context.CanonicalSidFolder);
        if (payloadResolution.Status == CanonicalResolutionStatus.NotFound)
        {
            return PayloadDeleteStatus.Deleted;
        }

        if (payloadResolution.Status == CanonicalResolutionStatus.GuardrailRejected)
        {
            return PayloadDeleteStatus.GuardrailRejected;
        }

        if (payloadResolution.Status == CanonicalResolutionStatus.Locked)
        {
            return PayloadDeleteStatus.Locked;
        }

        return FileAttributeFlags.IsDirectory(payloadResolution.RawAttributes)
            ? DeleteDirectoryPayloadSafely(payloadResolution.CanonicalPath, context)
            : DeleteFilePayloadSafely(payloadResolution.CanonicalPath);
    }

    private PayloadDeleteStatus DeleteFilePayloadSafely(string canonicalPayloadPath)
    {
        try
        {
            _fileSystem.DeleteFile(canonicalPayloadPath);
            return PayloadDeleteStatus.Deleted;
        }
        catch (FileNotFoundException)
        {
            return PayloadDeleteStatus.Deleted;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PayloadDeleteStatus.Locked;
        }
    }

    private PayloadDeleteStatus DeleteDirectoryPayloadSafely(
        string canonicalPayloadDirectory,
        CleanExecutionContext context)
    {
        PayloadDeleteStatus auditStatus = AuditDirectorySubtreeForSafety(canonicalPayloadDirectory, context);
        if (auditStatus != PayloadDeleteStatus.Deleted)
        {
            return auditStatus;
        }

        return ExecuteBottomUpDirectoryDelete(canonicalPayloadDirectory, context);
    }

    private PayloadDeleteStatus AuditDirectorySubtreeForSafety(
        string canonicalPayloadDirectory,
        CleanExecutionContext context)
    {
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(canonicalPayloadDirectory);

        while (pendingDirectories.Count > 0)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            AuditEnumerationResult enumeration = EnumerateDirectoryForAudit(pendingDirectories.Pop());
            if (enumeration.Status == AuditEnumerationStatus.Vanished)
            {
                continue;
            }

            if (enumeration.Status == AuditEnumerationStatus.Locked)
            {
                return PayloadDeleteStatus.Locked;
            }

            if (!TryQueueSafeAuditChildren(enumeration.Entries, canonicalPayloadDirectory, pendingDirectories))
            {
                return PayloadDeleteStatus.GuardrailRejected;
            }
        }

        return PayloadDeleteStatus.Deleted;
    }

    private static bool TryQueueSafeAuditChildren(
        IReadOnlyList<DirectoryEntrySnapshot> children,
        string canonicalPayloadDirectory,
        Stack<string> pendingDirectories)
    {
        foreach (DirectoryEntrySnapshot child in children)
        {
            if (IsReparseOrCloudAttributes(child.RawAttributes)
                || !PathNormalization.IsStrictDescendantOf(child.FullPath, canonicalPayloadDirectory))
            {
                return false;
            }

            if (child.IsDirectory)
            {
                pendingDirectories.Push(child.FullPath);
            }
        }

        return true;
    }

    private PayloadDeleteStatus ExecuteBottomUpDirectoryDelete(
        string canonicalPayloadDirectory,
        CleanExecutionContext context)
    {
        DirectoryDeleteSession session = new(canonicalPayloadDirectory, context);
        session.Frames.Push(new DirectoryDeleteFrame(canonicalPayloadDirectory, parent: null));
        bool hadLockedEntry = false;

        while (session.Frames.Count > 0)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            DirectoryDeleteFrame currentFrame = session.Frames.Peek();
            PayloadDeleteStatus stepStatus = currentFrame.ChildrenEnumerated
                ? RemoveCompletedDirectoryFrame(session.Frames.Pop(), session)
                : ExpandDirectoryFrame(currentFrame, session);

            if (stepStatus == PayloadDeleteStatus.GuardrailRejected)
            {
                return PayloadDeleteStatus.GuardrailRejected;
            }

            if (stepStatus == PayloadDeleteStatus.Locked)
            {
                hadLockedEntry = true;
            }
        }

        return hadLockedEntry ? PayloadDeleteStatus.Locked : PayloadDeleteStatus.Deleted;
    }

    private PayloadDeleteStatus ExpandDirectoryFrame(
        DirectoryDeleteFrame frame,
        DirectoryDeleteSession session)
    {
        frame.ChildrenEnumerated = true;

        CanonicalResolution dirResolution = ResolveCanonicalPathWithin(
            frame.Path,
            session.CanonicalPayloadDirectory,
            session.Context.CanonicalSidFolder);
        if (dirResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            return MapUnresolvedFrameStatus(dirResolution.Status, frame);
        }

        AuditEnumerationResult enumeration = EnumerateDirectoryForAudit(dirResolution.CanonicalPath);
        if (enumeration.Status == AuditEnumerationStatus.Vanished)
        {
            return PayloadDeleteStatus.Deleted;
        }

        if (enumeration.Status == AuditEnumerationStatus.Locked)
        {
            frame.MarkLocked();
            return PayloadDeleteStatus.Locked;
        }

        return DeleteOrQueueFrameChildren(frame, enumeration.Entries, session);
    }

    private PayloadDeleteStatus DeleteOrQueueFrameChildren(
        DirectoryDeleteFrame frame,
        IReadOnlyList<DirectoryEntrySnapshot> children,
        DirectoryDeleteSession session)
    {
        bool hadLockedChild = false;

        foreach (DirectoryEntrySnapshot child in children)
        {
            session.Context.CancellationToken.ThrowIfCancellationRequested();

            if (IsReparseOrCloudAttributes(child.RawAttributes))
            {
                return PayloadDeleteStatus.GuardrailRejected;
            }

            if (child.IsDirectory)
            {
                session.Frames.Push(new DirectoryDeleteFrame(child.FullPath, frame));
                continue;
            }

            PayloadDeleteStatus fileStatus = DeleteNestedFileSafely(child.FullPath, session);
            if (fileStatus == PayloadDeleteStatus.GuardrailRejected)
            {
                return PayloadDeleteStatus.GuardrailRejected;
            }

            if (fileStatus == PayloadDeleteStatus.Locked)
            {
                frame.MarkLocked();
                hadLockedChild = true;
            }
        }

        return hadLockedChild ? PayloadDeleteStatus.Locked : PayloadDeleteStatus.Deleted;
    }

    private PayloadDeleteStatus DeleteNestedFileSafely(string filePath, DirectoryDeleteSession session)
    {
        CanonicalResolution fileResolution = ResolveCanonicalPathWithin(
            filePath,
            session.CanonicalPayloadDirectory,
            session.Context.CanonicalSidFolder);
        if (fileResolution.Status == CanonicalResolutionStatus.NotFound)
        {
            return PayloadDeleteStatus.Deleted;
        }

        if (fileResolution.Status == CanonicalResolutionStatus.GuardrailRejected)
        {
            return PayloadDeleteStatus.GuardrailRejected;
        }

        if (fileResolution.Status == CanonicalResolutionStatus.Locked)
        {
            return PayloadDeleteStatus.Locked;
        }

        return DeleteFilePayloadSafely(fileResolution.CanonicalPath);
    }

    private PayloadDeleteStatus RemoveCompletedDirectoryFrame(
        DirectoryDeleteFrame frame,
        DirectoryDeleteSession session)
    {
        if (frame.HadLockedChild)
        {
            frame.Parent?.MarkLocked();
            return PayloadDeleteStatus.Locked;
        }

        CanonicalResolution dirResolution = ResolveCanonicalPathWithin(
            frame.Path,
            session.CanonicalPayloadDirectory,
            session.Context.CanonicalSidFolder);
        if (dirResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            return MapUnresolvedFrameStatus(dirResolution.Status, frame.Parent);
        }

        try
        {
            _fileSystem.DeleteEmptyDirectory(dirResolution.CanonicalPath);
            return PayloadDeleteStatus.Deleted;
        }
        catch (DirectoryNotFoundException)
        {
            return PayloadDeleteStatus.Deleted;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            frame.Parent?.MarkLocked();
            return PayloadDeleteStatus.Locked;
        }
    }

    private static PayloadDeleteStatus MapUnresolvedFrameStatus(
        CanonicalResolutionStatus status,
        DirectoryDeleteFrame? lockTarget)
    {
        if (status == CanonicalResolutionStatus.NotFound)
        {
            return PayloadDeleteStatus.Deleted;
        }

        if (status == CanonicalResolutionStatus.GuardrailRejected)
        {
            return PayloadDeleteStatus.GuardrailRejected;
        }

        lockTarget?.MarkLocked();
        return PayloadDeleteStatus.Locked;
    }

    private void DeleteMetadataAfterPayloadRemoved(
        string canonicalMetadataPath,
        long originalSizeBytes,
        CleanProgressCounters counters)
    {
        try
        {
            _fileSystem.DeleteFile(canonicalMetadataPath);
            counters.DeletedCount++;
            counters.BytesFreed += originalSizeBytes;
        }
        catch (FileNotFoundException)
        {
            // Metadata vanished concurrently after payload removal; not a locked-file failure.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            counters.LockedSkippedCount++;
        }
    }

    private bool TryResolveCandidateSidFolder(string validatedRoot, out string normalizedSidFolder)
    {
        normalizedSidFolder = string.Empty;
        string? resolvedFolder = _userRecycleBinFolderResolver(validatedRoot);
        if (string.IsNullOrWhiteSpace(resolvedFolder) || resolvedFolder.Contains('\0'))
        {
            return false;
        }

        string candidate = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(resolvedFolder.Trim());
        if (!PathNormalization.HasValidDriveRootPrefix(candidate)
            || PathNormalization.IsDriveRoot(candidate))
        {
            return false;
        }

        normalizedSidFolder = candidate;
        return true;
    }

    private bool IsSafeExistingDirectory(string directoryPath) =>
        _fileSystem.TryGetRawAttributes(directoryPath, out int rawAttributes)
        && FileAttributeFlags.IsDirectory(rawAttributes)
        && !IsReparseOrCloudAttributes(rawAttributes);

    private CanonicalResolution ResolveCanonicalSidFolder(string sidFolder)
    {
        if (!_fileSystem.TryGetRawAttributes(sidFolder, out int rawAttributes))
        {
            return new CanonicalResolution(CanonicalResolutionStatus.NotFound, string.Empty, 0);
        }

        if (!FileAttributeFlags.IsDirectory(rawAttributes) || IsReparseOrCloudAttributes(rawAttributes))
        {
            return new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, rawAttributes);
        }

        return ResolveCanonicalUnredirectedPath(sidFolder);
    }

    private CanonicalResolution ResolveCanonicalDirectChild(string candidatePath, string canonicalSidFolder)
    {
        CanonicalResolution baseResolution = ResolveCanonicalUnredirectedPath(candidatePath);
        if (baseResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            return baseResolution;
        }

        return PathNormalization.IsStrictDescendantOf(baseResolution.CanonicalPath, canonicalSidFolder)
            ? baseResolution
            : new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, baseResolution.RawAttributes);
    }

    private CanonicalResolution ResolveCanonicalPathWithin(
        string candidatePath,
        string canonicalPayloadRoot,
        string canonicalSidFolder)
    {
        CanonicalResolution baseResolution = ResolveCanonicalUnredirectedPath(candidatePath);
        if (baseResolution.Status != CanonicalResolutionStatus.Resolved)
        {
            return baseResolution;
        }

        bool strictlyContained = PathNormalization.IsEqualOrDescendantOf(baseResolution.CanonicalPath, canonicalPayloadRoot)
            && PathNormalization.IsStrictDescendantOf(baseResolution.CanonicalPath, canonicalSidFolder);

        return strictlyContained
            ? baseResolution
            : new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, baseResolution.RawAttributes);
    }

    private CanonicalResolution ResolveCanonicalUnredirectedPath(string candidatePath)
    {
        if (!_fileSystem.TryGetRawAttributes(candidatePath, out int rawAttributes))
        {
            return new CanonicalResolution(CanonicalResolutionStatus.NotFound, string.Empty, 0);
        }

        if (IsReparseOrCloudAttributes(rawAttributes))
        {
            return new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, rawAttributes);
        }

        if (!_fileSystem.TryResolveFinalPath(candidatePath, out string finalPath, out int win32Error))
        {
            return ClassifyFinalPathFailure(candidatePath, win32Error);
        }

        string canonicalFinal = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(finalPath);
        string expectedLong = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(candidatePath));

        return string.Equals(canonicalFinal, expectedLong, StringComparison.OrdinalIgnoreCase)
            ? new CanonicalResolution(CanonicalResolutionStatus.Resolved, canonicalFinal, rawAttributes)
            : new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, rawAttributes);
    }

    private CanonicalResolution ClassifyFinalPathFailure(string candidatePath, int win32Error)
    {
        if (win32Error is NativePathMethods.ErrorFileNotFound or NativePathMethods.ErrorPathNotFound)
        {
            return new CanonicalResolution(CanonicalResolutionStatus.NotFound, string.Empty, 0);
        }

        if (_fileSystem.TryGetRawAttributes(candidatePath, out int refreshedAttributes)
            && IsReparseOrCloudAttributes(refreshedAttributes))
        {
            return new CanonicalResolution(CanonicalResolutionStatus.GuardrailRejected, string.Empty, refreshedAttributes);
        }

        return new CanonicalResolution(CanonicalResolutionStatus.Locked, string.Empty, 0);
    }

    private bool TryEnumerateDirectEntries(string directoryPath, out IReadOnlyList<DirectoryEntrySnapshot> entries)
    {
        try
        {
            entries = _fileSystem.EnumerateEntriesSkippingReparse(directoryPath).ToList();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            entries = [];
            return false;
        }
    }

    private AuditEnumerationResult EnumerateDirectoryForAudit(string directoryPath)
    {
        try
        {
            return new AuditEnumerationResult(
                AuditEnumerationStatus.Success,
                _fileSystem.EnumerateAllEntriesForAudit(directoryPath).ToList());
        }
        catch (DirectoryNotFoundException)
        {
            return new AuditEnumerationResult(AuditEnumerationStatus.Vanished, []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new AuditEnumerationResult(AuditEnumerationStatus.Locked, []);
        }
    }

    private MetadataReadResult ReadSafeMetadataBytes(string metadataPath)
    {
        if (!_fileSystem.TryGetRawAttributes(metadataPath, out int rawAttributes))
        {
            return new MetadataReadResult(MetadataReadStatus.NotFoundOrInvalid, []);
        }

        if (FileAttributeFlags.IsDirectory(rawAttributes) || IsReparseOrCloudAttributes(rawAttributes))
        {
            return new MetadataReadResult(MetadataReadStatus.GuardrailRejected, []);
        }

        try
        {
            return ReadBoundedMetadataStream(metadataPath);
        }
        catch (FileNotFoundException)
        {
            return new MetadataReadResult(MetadataReadStatus.NotFoundOrInvalid, []);
        }
        catch (DirectoryNotFoundException)
        {
            return new MetadataReadResult(MetadataReadStatus.NotFoundOrInvalid, []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new MetadataReadResult(MetadataReadStatus.Locked, []);
        }
    }

    private static MetadataReadResult ReadBoundedMetadataStream(string metadataPath)
    {
        using FileStream stream = new(
            metadataPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        if (stream.Length < MinimumMetadataBytes || stream.Length > MaxMetadataFileBytes)
        {
            return new MetadataReadResult(MetadataReadStatus.NotFoundOrInvalid, []);
        }

        byte[] buffer = new byte[(int)stream.Length];
        int totalRead = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (totalRead < MinimumMetadataBytes)
        {
            return new MetadataReadResult(MetadataReadStatus.NotFoundOrInvalid, []);
        }

        byte[] payload = totalRead == buffer.Length ? buffer : buffer[..totalRead];
        return new MetadataReadResult(MetadataReadStatus.Success, payload);
    }

    private long ResolveEffectivePayloadSize(string payloadPath, int payloadAttributes, long originalSizeBytes)
    {
        if (originalSizeBytes > 0)
        {
            return originalSizeBytes;
        }

        if (!FileAttributeFlags.IsDirectory(payloadAttributes))
        {
            return _fileSystem.TryGetFileMetadata(payloadPath, out long liveFileSize, out _)
                ? Math.Max(0L, liveFileSize)
                : 0L;
        }

        return MeasureDirectorySizeSafely(payloadPath);
    }

    private long MeasureDirectorySizeSafely(string directoryPath)
    {
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(directoryPath);
        long totalBytes = 0;
        int visitedEntries = 0;

        while (pendingDirectories.Count > 0 && visitedEntries < MaxMeasuredDirectoryEntries)
        {
            if (!TryEnumerateDirectEntries(pendingDirectories.Pop(), out IReadOnlyList<DirectoryEntrySnapshot> entries))
            {
                continue;
            }

            AccumulateSafeEntryBytes(entries, pendingDirectories, ref totalBytes, ref visitedEntries);
        }

        return totalBytes;
    }

    private static void AccumulateSafeEntryBytes(
        IReadOnlyList<DirectoryEntrySnapshot> entries,
        Stack<string> pendingDirectories,
        ref long totalBytes,
        ref int visitedEntries)
    {
        foreach (DirectoryEntrySnapshot entry in entries)
        {
            visitedEntries++;
            if (visitedEntries > MaxMeasuredDirectoryEntries)
            {
                break;
            }

            if (IsReparseOrCloudAttributes(entry.RawAttributes))
            {
                continue;
            }

            if (entry.IsDirectory)
            {
                pendingDirectories.Push(entry.FullPath);
            }
            else
            {
                totalBytes += Math.Max(0L, entry.Length);
            }
        }
    }

    private static bool TryConvertFileTimeUtc(long rawFileTime, out DateTime deletedAtUtc)
    {
        deletedAtUtc = default;
        if (rawFileTime <= 0)
        {
            return false;
        }

        try
        {
            deletedAtUtc = DateTime.FromFileTimeUtc(rawFileTime);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryDecodeVersion1Path(ReadOnlySpan<byte> pathBytes, out string originalPath)
    {
        originalPath = string.Empty;
        if (pathBytes.Length < 2 || (pathBytes.Length & 1) != 0)
        {
            return false;
        }

        int nullTerminatorOffset = FindFirstUtf16NullOffset(pathBytes);
        if (nullTerminatorOffset == 0)
        {
            return false;
        }

        string decoded = Encoding.Unicode.GetString(pathBytes[..nullTerminatorOffset]);
        if (!IsValidOriginalPath(decoded))
        {
            return false;
        }

        originalPath = decoded;
        return true;
    }

    private static bool TryDecodeVersion2Path(ReadOnlySpan<byte> bytes, out string originalPath)
    {
        originalPath = string.Empty;
        int charCount = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(24, 4));
        if (charCount <= 0 || charCount > MaxVersion2PathChars)
        {
            return false;
        }

        int availableBytes = bytes.Length - Version2PathOffset;
        int declaredBytes = charCount * 2;
        if (!TryComputeVersion2DecodeLength(charCount, availableBytes, declaredBytes, out int bytesToDecode))
        {
            return false;
        }

        string decoded = Encoding.Unicode.GetString(bytes.Slice(Version2PathOffset, bytesToDecode)).TrimEnd('\0');
        if (!IsValidOriginalPath(decoded))
        {
            return false;
        }

        originalPath = decoded;
        return true;
    }

    private static bool TryComputeVersion2DecodeLength(
        int charCount,
        int availableBytes,
        int declaredBytes,
        out int bytesToDecode)
    {
        if (availableBytes < 2)
        {
            bytesToDecode = 0;
            return false;
        }

        if (availableBytes >= declaredBytes)
        {
            bytesToDecode = declaredBytes;
            return true;
        }

        // Some Windows 10/11 $I version-2 files count the trailing UTF-16 NUL in charCount while omitting its 2 bytes.
        if (charCount >= 2 && availableBytes == declaredBytes - 2)
        {
            bytesToDecode = availableBytes;
            return true;
        }

        bytesToDecode = 0;
        return false;
    }

    private static int FindFirstUtf16NullOffset(ReadOnlySpan<byte> utf16Bytes)
    {
        for (int offset = 0; offset + 1 < utf16Bytes.Length; offset += 2)
        {
            if (utf16Bytes[offset] == 0 && utf16Bytes[offset + 1] == 0)
            {
                return offset;
            }
        }

        return utf16Bytes.Length;
    }

    private static bool IsValidOriginalPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Contains('\0');

    private static bool IsEligibleMetadataFileEntry(DirectoryEntrySnapshot entry) =>
        !entry.IsDirectory
        && !FileAttributeFlags.IsDirectory(entry.RawAttributes)
        && !IsReparseOrCloudAttributes(entry.RawAttributes)
        && entry.Length <= MaxMetadataFileBytes
        && entry.Name.Length > MetadataFilePrefix.Length
        && entry.Name.StartsWith(MetadataFilePrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsReparseOrCloudAttributes(int rawAttributes) =>
        FileAttributeFlags.IsReparsePoint(rawAttributes)
        || FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool IsAgedEnough(DateTime nowUtc, DateTime deletedAtUtc, TimeSpan minAge) =>
        (nowUtc - deletedAtUtc) > minAge;

    private static string BuildPayloadPath(string sidFolder, string metadataFileName) =>
        Path.Combine(sidFolder, PayloadFilePrefix + metadataFileName[MetadataFilePrefix.Length..]);

    private static string ExtractDisplayFileName(string originalPath)
    {
        string trimmed = originalPath.TrimEnd('\\', '/');
        string fileName = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(fileName) ? originalPath : fileName;
    }

    private static void RecordPrecheckFailure(PrecheckStatus status, CleanProgressCounters counters)
    {
        if (status == PrecheckStatus.GuardrailRejected)
        {
            counters.GuardrailRejectedCount++;
        }
        else if (status == PrecheckStatus.Locked)
        {
            counters.LockedSkippedCount++;
        }
    }

    private static void RecordCanonicalFailure(CanonicalResolutionStatus status, CleanProgressCounters counters)
    {
        if (status == CanonicalResolutionStatus.GuardrailRejected)
        {
            counters.GuardrailRejectedCount++;
        }
        else if (status == CanonicalResolutionStatus.Locked)
        {
            counters.LockedSkippedCount++;
        }
    }

    private static string? ResolveCurrentUserRecycleBinFolder(string validatedRoot)
    {
        string? userSid = TryGetCurrentUserSid();
        if (string.IsNullOrWhiteSpace(userSid)
            || !userSid.StartsWith("S-", StringComparison.OrdinalIgnoreCase)
            || userSid.IndexOfAny(InvalidSidCharacters) >= 0)
        {
            return null;
        }

        return Path.Combine(validatedRoot, RecycleBinDirectoryName, userSid);
    }

    private static string? TryResolveCurrentUserSid()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQueryAccess, out IntPtr tokenHandle)
            || tokenHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return TryReadTokenUserSidString(tokenHandle);
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    private static string? TryReadTokenUserSidString(IntPtr tokenHandle)
    {
        _ = GetTokenInformation(
            tokenHandle,
            TokenUserInformationClass,
            IntPtr.Zero,
            0u,
            out uint requiredLength);

        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer
            || requiredLength < (uint)IntPtr.Size
            || requiredLength > MaxTokenUserBufferBytes)
        {
            return null;
        }

        // Immovable native buffer is required because TOKEN_USER.User.Sid points back into the same allocation.
        IntPtr buffer = Marshal.AllocHGlobal((int)requiredLength);
        try
        {
            if (!GetTokenInformation(tokenHandle, TokenUserInformationClass, buffer, requiredLength, out _))
            {
                return null;
            }

            IntPtr sidPointer = Marshal.ReadIntPtr(buffer);
            return sidPointer == IntPtr.Zero ? null : TryConvertSidToString(sidPointer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? TryConvertSidToString(IntPtr sidPointer)
    {
        if (!ConvertSidToStringSidW(sidPointer, out IntPtr stringSidPointer)
            || stringSidPointer == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(stringSidPointer);
        }
        finally
        {
            LocalFree(stringSidPointer);
        }
    }

    private enum MetadataReadStatus
    {
        Success,
        NotFoundOrInvalid,
        Locked,
        GuardrailRejected
    }

    private enum PrecheckStatus
    {
        Ready,
        VanishedOrNotEligible,
        Locked,
        GuardrailRejected
    }

    private enum CanonicalResolutionStatus
    {
        Resolved,
        NotFound,
        Locked,
        GuardrailRejected
    }

    private enum AuditEnumerationStatus
    {
        Success,
        Vanished,
        Locked
    }

    private enum PayloadDeleteStatus
    {
        Deleted,
        Locked,
        GuardrailRejected
    }

    private readonly record struct MetadataReadResult(MetadataReadStatus Status, byte[] Bytes);

    private readonly record struct ParsedMetadata(long OriginalSizeBytes, DateTime DeletedAtUtc, string OriginalPath);

    private readonly record struct CanonicalResolution(
        CanonicalResolutionStatus Status,
        string CanonicalPath,
        int RawAttributes);

    private readonly record struct AuditEnumerationResult(
        AuditEnumerationStatus Status,
        IReadOnlyList<DirectoryEntrySnapshot> Entries);

    private readonly record struct RecentEntryCandidate(string DisplayName, DateTime DeletedAtUtc);

    private readonly record struct InternalScanResult(
        RecycleBinAgedScanSnapshot Snapshot,
        int UnsafeAgedPayloadCount);

    private readonly record struct ScanContext(string SidFolder, DateTime NowUtc, TimeSpan MinAge);

    private readonly record struct CleanExecutionContext(
        string CanonicalSidFolder,
        TimeSpan MinAge,
        CancellationToken CancellationToken);

    private sealed class DirectoryDeleteSession(
        string canonicalPayloadDirectory,
        CleanExecutionContext context)
    {
        public string CanonicalPayloadDirectory { get; } = canonicalPayloadDirectory;
        public CleanExecutionContext Context { get; } = context;
        public Stack<DirectoryDeleteFrame> Frames { get; } = new();
    }

    private sealed class ScanAccumulator
    {
        public List<RecentEntryCandidate> RecentCandidates { get; } = [];
        public List<RecycleBinMetadataEntry> AgedEntries { get; } = [];
        public long AgedBytes { get; set; }
        public int UnsafeAgedPayloadCount { get; set; }

        public InternalScanResult ToResult()
        {
            IReadOnlyList<string> recentTopNames = RecentCandidates
                .OrderByDescending(candidate => candidate.DeletedAtUtc)
                .ThenBy(candidate => candidate.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Take(MaxRecentPreviewCount)
                .Select(candidate => candidate.DisplayName)
                .ToList();

            List<RecycleBinMetadataEntry> orderedAged = AgedEntries
                .OrderBy(aged => aged.DeletedAtUtc)
                .ThenBy(aged => aged.MetadataFilePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new InternalScanResult(
                new RecycleBinAgedScanSnapshot(AgedBytes, orderedAged.Count, recentTopNames, orderedAged),
                UnsafeAgedPayloadCount);
        }
    }

    private sealed class CleanProgressCounters(int initialGuardrailRejectedCount)
    {
        public long BytesFreed { get; set; }
        public int DeletedCount { get; set; }
        public int LockedSkippedCount { get; set; }
        public int GuardrailRejectedCount { get; set; } = initialGuardrailRejectedCount;
    }

    private sealed class DirectoryDeleteFrame(string path, DirectoryDeleteFrame? parent)
    {
        public string Path { get; } = path;
        public DirectoryDeleteFrame? Parent { get; } = parent;
        public bool ChildrenEnumerated { get; set; }
        public bool HadLockedChild { get; private set; }

        public void MarkLocked()
        {
            HadLockedChild = true;
            Parent?.MarkLocked();
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(
        IntPtr sid,
        out IntPtr stringSid);
}
