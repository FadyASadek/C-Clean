namespace Cclean.Safety;

public enum PathGuardStatus
{
    Allowed,
    RejectedInvalidPath,
    RejectedProtectedPath,
    RejectedOutsideTargetDrive,
    RejectedOutsideAllowedRoots,
    RejectedReparsePoint,
    RejectedCloudPlaceholder,
    RejectedUnsafeDirectoryContents,
    SkippedNotFound,
    SkippedLocked
}

public sealed record PathValidationOutcome(
    PathGuardStatus Status,
    string CanonicalPath,
    int RawAttributes,
    string Reason)
{
    public bool IsAllowed => Status == PathGuardStatus.Allowed;

    public static bool IsHardRejection(PathGuardStatus status) => status is
        PathGuardStatus.RejectedInvalidPath
        or PathGuardStatus.RejectedProtectedPath
        or PathGuardStatus.RejectedOutsideTargetDrive
        or PathGuardStatus.RejectedOutsideAllowedRoots
        or PathGuardStatus.RejectedReparsePoint
        or PathGuardStatus.RejectedCloudPlaceholder
        or PathGuardStatus.RejectedUnsafeDirectoryContents;
}

public sealed class DirectoryTreeInspection
{
    public required bool IsSafe { get; init; }
    public required PathGuardStatus UnsafeStatus { get; init; }
    public string? UnsafeReason { get; init; }
    public required long TotalBytes { get; init; }
    public required int FileCount { get; init; }
    public required int DirectoryCount { get; init; }
    public required DateTime MaxDescendantWriteTimeUtc { get; init; }
}

public sealed class PathGuard
{
    private readonly IFileSystemBoundary _fileSystem;
    private readonly SafetyPolicy _policy;

    public PathGuard(IFileSystemBoundary fileSystem, SafetyPolicy policy)
    {
        _fileSystem = fileSystem;
        _policy = policy;
    }

    public PathValidationOutcome ValidatePath(string candidatePath)
    {
        if (!TryValidateSyntax(candidatePath, out string normalizedPath, out string syntaxError))
        {
            return new PathValidationOutcome(PathGuardStatus.RejectedInvalidPath, candidatePath, 0, syntaxError);
        }

        PathValidationOutcome? staticRejection = CheckStaticPolicy(normalizedPath);
        if (staticRejection is not null)
        {
            return staticRejection;
        }

        PathValidationOutcome liveAttributeCheck = CheckLiveAttributesAndAncestors(normalizedPath);
        if (!liveAttributeCheck.IsAllowed)
        {
            return liveAttributeCheck;
        }

        return CheckCanonicalFinalPath(normalizedPath, liveAttributeCheck.RawAttributes);
    }

    public DirectoryTreeInspection InspectDirectoryTree(string directoryPath)
    {
        if (!_fileSystem.TryGetRawAttributes(directoryPath, out int rootAttributes))
        {
            return CreateUnsafeInspection(
                PathGuardStatus.SkippedNotFound,
                $"Directory no longer exists: {directoryPath}");
        }

        if (FileAttributeFlags.IsCloudPlaceholder(rootAttributes))
        {
            return CreateUnsafeInspection(
                PathGuardStatus.RejectedCloudPlaceholder,
                $"Directory has cloud placeholder attributes: {directoryPath}");
        }

        if (FileAttributeFlags.IsReparsePoint(rootAttributes))
        {
            return CreateUnsafeInspection(
                PathGuardStatus.RejectedReparsePoint,
                $"Directory is a reparse point: {directoryPath}");
        }

        _fileSystem.TryGetDirectoryWriteTimeUtc(directoryPath, out DateTime rootWriteTimeUtc);
        return WalkDirectoryTreeForSafety(directoryPath, rootWriteTimeUtc);
    }

    private static bool TryValidateSyntax(string candidatePath, out string normalizedPath, out string errorMessage)
    {
        normalizedPath = string.Empty;

        if (string.IsNullOrWhiteSpace(candidatePath) || candidatePath.Contains('\0'))
        {
            errorMessage = "Path is empty or contains null characters.";
            return false;
        }

        if (candidatePath.Length != candidatePath.Trim().Length)
        {
            errorMessage = "Leading or trailing whitespace in paths is forbidden.";
            return false;
        }

        if (candidatePath.StartsWith(@"\\", StringComparison.Ordinal) || candidatePath.StartsWith("//", StringComparison.Ordinal))
        {
            errorMessage = "Device prefixes and UNC paths are forbidden.";
            return false;
        }

        if (!PathNormalization.HasValidDriveRootPrefix(candidatePath))
        {
            errorMessage = "Path must start with an explicit local drive root.";
            return false;
        }

        if (candidatePath.IndexOf(':', 2) >= 0)
        {
            errorMessage = "NTFS alternate data streams are forbidden.";
            return false;
        }

        string remainder = candidatePath[3..].TrimEnd('\\', '/');
        if (remainder.Length > 0)
        {
            string[] segments = remainder.Split(['\\', '/']);
            foreach (string segment in segments)
            {
                if (segment.Length == 0
                    || segment is "." or ".."
                    || segment.EndsWith('.')
                    || segment.EndsWith(' '))
                {
                    errorMessage = "Empty, relative, or trailing dot/space path segments are forbidden.";
                    return false;
                }
            }
        }

        normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(candidatePath);
        errorMessage = string.Empty;
        return true;
    }

    private PathValidationOutcome? CheckStaticPolicy(string normalizedPath)
    {
        if (HardProtectedPaths.IsHardProtected(normalizedPath, _policy))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedProtectedPath,
                normalizedPath,
                0,
                $"Path is protected by immutable denylist: {normalizedPath}");
        }

        if (!_policy.IsOnTargetDrive(normalizedPath))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedOutsideTargetDrive,
                normalizedPath,
                0,
                $"Path is outside target drive {_policy.TargetDrive}: {normalizedPath}");
        }

        if (!_policy.IsStrictlyInsideAllowedRoot(normalizedPath))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedOutsideAllowedRoots,
                normalizedPath,
                0,
                $"Path is outside allowlisted cleanable roots: {normalizedPath}");
        }

        return null;
    }

    private PathValidationOutcome CheckLiveAttributesAndAncestors(string normalizedPath)
    {
        if (!_fileSystem.TryGetRawAttributes(normalizedPath, out int rawAttributes))
        {
            return new PathValidationOutcome(
                PathGuardStatus.SkippedNotFound,
                normalizedPath,
                0,
                $"Target not found: {normalizedPath}");
        }

        if (FileAttributeFlags.IsCloudPlaceholder(rawAttributes))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedCloudPlaceholder,
                normalizedPath,
                rawAttributes,
                $"Target is a cloud placeholder: {normalizedPath}");
        }

        if (FileAttributeFlags.IsReparsePoint(rawAttributes))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedReparsePoint,
                normalizedPath,
                rawAttributes,
                $"Target is a reparse point: {normalizedPath}");
        }

        return CheckAncestorAttributes(normalizedPath, rawAttributes);
    }

    private PathValidationOutcome CheckAncestorAttributes(string normalizedPath, int rawAttributes)
    {
        foreach (string ancestorDirectory in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedPath))
        {
            if (!_fileSystem.TryGetRawAttributes(ancestorDirectory, out int ancestorAttributes))
            {
                return new PathValidationOutcome(
                    PathGuardStatus.RejectedReparsePoint,
                    normalizedPath,
                    rawAttributes,
                    $"Ancestor directory attributes could not be inspected: {ancestorDirectory}");
            }

            if (FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes))
            {
                return new PathValidationOutcome(
                    PathGuardStatus.RejectedCloudPlaceholder,
                    normalizedPath,
                    rawAttributes,
                    $"Ancestor directory is a cloud placeholder: {ancestorDirectory}");
            }

            if (FileAttributeFlags.IsReparsePoint(ancestorAttributes))
            {
                return new PathValidationOutcome(
                    PathGuardStatus.RejectedReparsePoint,
                    normalizedPath,
                    rawAttributes,
                    $"Ancestor directory is a reparse point: {ancestorDirectory}");
            }
        }

        return new PathValidationOutcome(PathGuardStatus.Allowed, normalizedPath, rawAttributes, string.Empty);
    }

    private PathValidationOutcome CheckCanonicalFinalPath(string normalizedPath, int rawAttributes)
    {
        if (!_fileSystem.TryResolveFinalPath(normalizedPath, out string finalPath, out int win32Error))
        {
            return MapFinalPathWin32Failure(normalizedPath, rawAttributes, win32Error);
        }

        string canonicalFinalPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(finalPath);
        string expectedLongPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(normalizedPath));

        if (!string.Equals(canonicalFinalPath, expectedLongPath, StringComparison.OrdinalIgnoreCase))
        {
            return new PathValidationOutcome(
                PathGuardStatus.RejectedReparsePoint,
                canonicalFinalPath,
                rawAttributes,
                $"Canonical path diverged from expected path: '{expectedLongPath}' -> '{canonicalFinalPath}'.");
        }

        PathValidationOutcome? finalPolicyRejection = CheckStaticPolicy(canonicalFinalPath);
        if (finalPolicyRejection is not null)
        {
            return finalPolicyRejection;
        }

        return new PathValidationOutcome(PathGuardStatus.Allowed, canonicalFinalPath, rawAttributes, string.Empty);
    }

    private static PathValidationOutcome MapFinalPathWin32Failure(
        string normalizedPath,
        int rawAttributes,
        int win32Error)
    {
        if (win32Error is NativePathMethods.ErrorFileNotFound or NativePathMethods.ErrorPathNotFound)
        {
            return new PathValidationOutcome(
                PathGuardStatus.SkippedNotFound,
                normalizedPath,
                rawAttributes,
                $"Target vanished before canonical verification: {normalizedPath}");
        }

        return new PathValidationOutcome(
            PathGuardStatus.SkippedLocked,
            normalizedPath,
            rawAttributes,
            $"Target is locked or inaccessible (Win32 error {win32Error}): {normalizedPath}");
    }

    private DirectoryTreeInspection WalkDirectoryTreeForSafety(string rootDirectory, DateTime initialWriteTimeUtc)
    {
        DirectoryInspectionAccumulator accumulator = new(initialWriteTimeUtc);
        Stack<string> pendingDirectories = new();
        pendingDirectories.Push(rootDirectory);

        while (pendingDirectories.Count > 0)
        {
            string currentDirectory = pendingDirectories.Pop();
            if (!TryReadAuditEntries(currentDirectory, out IReadOnlyList<DirectoryEntrySnapshot> entries, out DirectoryTreeInspection? accessFailure))
            {
                return accessFailure!;
            }

            DirectoryTreeInspection? unsafeEntry = AccumulateAuditEntries(entries, pendingDirectories, accumulator);
            if (unsafeEntry is not null)
            {
                return unsafeEntry;
            }
        }

        return accumulator.ToSafeInspection();
    }

    private bool TryReadAuditEntries(
        string directoryPath,
        out IReadOnlyList<DirectoryEntrySnapshot> entries,
        out DirectoryTreeInspection? failureInspection)
    {
        try
        {
            entries = _fileSystem.EnumerateAllEntriesForAudit(directoryPath).ToList();
            failureInspection = null;
            return true;
        }
        catch (UnauthorizedAccessException exception)
        {
            entries = [];
            failureInspection = CreateUnsafeInspection(
                PathGuardStatus.RejectedUnsafeDirectoryContents,
                $"Inaccessible subdirectory during safety inspection: {directoryPath} ({exception.Message})");
            return false;
        }
        catch (IOException exception)
        {
            entries = [];
            failureInspection = CreateUnsafeInspection(
                PathGuardStatus.RejectedUnsafeDirectoryContents,
                $"I/O failure during safety inspection: {directoryPath} ({exception.Message})");
            return false;
        }
    }

    private DirectoryTreeInspection? AccumulateAuditEntries(
        IReadOnlyList<DirectoryEntrySnapshot> entries,
        Stack<string> pendingDirectories,
        DirectoryInspectionAccumulator accumulator)
    {
        foreach (DirectoryEntrySnapshot entry in entries)
        {
            if (HardProtectedPaths.IsHardProtected(entry.FullPath, _policy))
            {
                return CreateUnsafeInspection(
                    PathGuardStatus.RejectedProtectedPath,
                    $"Nested hard-protected path detected: {entry.FullPath}");
            }

            if (FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
            {
                return CreateUnsafeInspection(
                    PathGuardStatus.RejectedCloudPlaceholder,
                    $"Nested cloud placeholder detected: {entry.FullPath}");
            }

            if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes))
            {
                return CreateUnsafeInspection(
                    PathGuardStatus.RejectedReparsePoint,
                    $"Nested reparse point detected: {entry.FullPath}");
            }

            accumulator.RecordEntry(entry, pendingDirectories);
        }

        return null;
    }

    private sealed class DirectoryInspectionAccumulator(DateTime initialWriteTimeUtc)
    {
        private long _totalBytes;
        private int _fileCount;
        private int _directoryCount;
        private DateTime _maxWriteTimeUtc = initialWriteTimeUtc;

        public void RecordEntry(DirectoryEntrySnapshot entry, Stack<string> pendingDirectories)
        {
            if (entry.LastWriteTimeUtc > _maxWriteTimeUtc)
            {
                _maxWriteTimeUtc = entry.LastWriteTimeUtc;
            }

            if (entry.IsDirectory)
            {
                _directoryCount++;
                pendingDirectories.Push(entry.FullPath);
            }
            else
            {
                _fileCount++;
                _totalBytes += entry.Length;
            }
        }

        public DirectoryTreeInspection ToSafeInspection() =>
            new()
            {
                IsSafe = true,
                UnsafeStatus = PathGuardStatus.Allowed,
                TotalBytes = _totalBytes,
                FileCount = _fileCount,
                DirectoryCount = _directoryCount,
                MaxDescendantWriteTimeUtc = _maxWriteTimeUtc
            };
    }

    private static DirectoryTreeInspection CreateUnsafeInspection(PathGuardStatus status, string reason) =>
        new()
        {
            IsSafe = false,
            UnsafeStatus = status,
            UnsafeReason = reason,
            TotalBytes = 0,
            FileCount = 0,
            DirectoryCount = 0,
            MaxDescendantWriteTimeUtc = DateTime.MinValue
        };
}
