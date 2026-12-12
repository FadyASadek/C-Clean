using Cclean.Safety;
using Cclean.Storage;

namespace Cclean.Scanning;

public sealed record FilesystemScanRequest(
    string RootPath,
    int MaxDepth,
    IReadOnlyList<string> KnownScanRoots,
    string MachineName);

public sealed class FilesystemScanner
{
    public const string NativeScanSource = "filesystem";

    private readonly IFileSystemBoundary _fileSystem;
    private readonly TimeProvider _timeProvider;

    public FilesystemScanner(IFileSystemBoundary fileSystem, TimeProvider? timeProvider = null)
    {
        _fileSystem = fileSystem;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ScanOutcome Scan(FilesystemScanRequest request)
    {
        string canonicalRoot = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            _fileSystem.NormalizeLongPath(request.RootPath));

        DateTime capturedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        ScanOutcome? blockedOutcome = ValidateRootBeforeTraversal(canonicalRoot, request, capturedAtUtc);
        if (blockedOutcome is not null)
        {
            return blockedOutcome;
        }

        HashSet<string> alwaysTrackPaths = BuildTrackedKnownRootAncestors(canonicalRoot, request.KnownScanRoots);
        ScanTraversalContext traversal = new(request.MaxDepth, alwaysTrackPaths);

        DirectoryScanFrame rootFrame = TraversePostOrder(canonicalRoot, traversal);

        SnapshotMetadata metadata = new()
        {
            CapturedAtUtc = capturedAtUtc,
            MachineName = request.MachineName,
            RootPath = canonicalRoot,
            Source = NativeScanSource,
            MaxDepth = request.MaxDepth,
            TotalBytes = rootFrame.SizeBytes,
            TotalFiles = rootFrame.FileCount,
            TotalDirs = rootFrame.DirCount,
            SkippedReparseCount = traversal.Counters.SkippedReparseCount,
            SkippedCloudCount = traversal.Counters.SkippedCloudCount,
            InaccessibleCount = traversal.Counters.InaccessibleCount
        };

        return new ScanOutcome(metadata, traversal.RecordedFolders);
    }

    private ScanOutcome? ValidateRootBeforeTraversal(
        string canonicalRoot,
        FilesystemScanRequest request,
        DateTime capturedAtUtc)
    {
        if (!_fileSystem.TryGetRawAttributes(canonicalRoot, out int rootAttributes))
        {
            throw new DirectoryNotFoundException($"Scan root does not exist: {canonicalRoot}");
        }

        if (!FileAttributeFlags.IsDirectory(rootAttributes))
        {
            throw new DirectoryNotFoundException($"Scan root is not a directory: {canonicalRoot}");
        }

        if (FileAttributeFlags.IsCloudPlaceholder(rootAttributes) || HasCloudAncestor(canonicalRoot))
        {
            TraversalCounters cloudCounters = new() { SkippedCloudCount = 1 };
            return CreateEmptyOutcome(canonicalRoot, request, capturedAtUtc, cloudCounters);
        }

        if (FileAttributeFlags.IsReparsePoint(rootAttributes) || HasReparseOrUnreadableAncestor(canonicalRoot))
        {
            TraversalCounters reparseCounters = new() { SkippedReparseCount = 1 };
            return CreateEmptyOutcome(canonicalRoot, request, capturedAtUtc, reparseCounters);
        }

        return null;
    }

    private bool HasCloudAncestor(string canonicalPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(canonicalPath))
        {
            if (_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                && FileAttributeFlags.IsCloudPlaceholder(ancestorAttributes))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasReparseOrUnreadableAncestor(string canonicalPath)
    {
        foreach (string ancestor in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(canonicalPath))
        {
            if (!_fileSystem.TryGetRawAttributes(ancestor, out int ancestorAttributes)
                || FileAttributeFlags.IsReparsePoint(ancestorAttributes))
            {
                return true;
            }
        }

        return false;
    }

    private static ScanOutcome CreateEmptyOutcome(
        string canonicalRoot,
        FilesystemScanRequest request,
        DateTime capturedAtUtc,
        TraversalCounters counters)
    {
        SnapshotMetadata metadata = new()
        {
            CapturedAtUtc = capturedAtUtc,
            MachineName = request.MachineName,
            RootPath = canonicalRoot,
            Source = NativeScanSource,
            MaxDepth = request.MaxDepth,
            TotalBytes = 0,
            TotalFiles = 0,
            TotalDirs = 0,
            SkippedReparseCount = counters.SkippedReparseCount,
            SkippedCloudCount = counters.SkippedCloudCount,
            InaccessibleCount = counters.InaccessibleCount
        };

        return new ScanOutcome(metadata, []);
    }

    internal static HashSet<string> BuildTrackedKnownRootAncestors(
        string canonicalRoot,
        IReadOnlyList<string> knownScanRoots)
    {
        HashSet<string> trackedPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (string knownRoot in knownScanRoots)
        {
            if (!PathNormalization.HasValidDriveRootPrefix(knownRoot))
            {
                continue;
            }

            string normalizedKnown = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(knownRoot);
            if (!PathNormalization.IsEqualOrDescendantOf(normalizedKnown, canonicalRoot))
            {
                continue;
            }

            string? cursor = normalizedKnown;
            while (!string.IsNullOrEmpty(cursor))
            {
                trackedPaths.Add(cursor);
                if (string.Equals(cursor, canonicalRoot, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                string? parent = Path.GetDirectoryName(cursor);
                cursor = string.IsNullOrEmpty(parent)
                    ? null
                    : PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(parent);
            }
        }

        return trackedPaths;
    }

    private DirectoryScanFrame TraversePostOrder(string canonicalRoot, ScanTraversalContext traversal)
    {
        DirectoryScanFrame rootFrame = new(canonicalRoot, depth: 0, parent: null);
        Stack<DirectoryScanFrame> traversalStack = new();
        traversalStack.Push(rootFrame);

        while (traversalStack.Count > 0)
        {
            DirectoryScanFrame currentFrame = traversalStack.Peek();
            if (!currentFrame.ChildrenExpanded)
            {
                currentFrame.ChildrenExpanded = true;
                ExpandDirectoryChildren(currentFrame, traversalStack, traversal.Counters);
            }
            else
            {
                traversalStack.Pop();
                FoldFrameIntoParentAndRecord(currentFrame, traversal);
            }
        }

        return rootFrame;
    }

    private void ExpandDirectoryChildren(
        DirectoryScanFrame currentFrame,
        Stack<DirectoryScanFrame> traversalStack,
        TraversalCounters counters)
    {
        try
        {
            foreach (DirectoryEntrySnapshot entry in _fileSystem.EnumerateEntriesSkippingReparse(currentFrame.Path))
            {
                RecordScannedEntry(currentFrame, entry, traversalStack, counters);
            }
        }
        catch (UnauthorizedAccessException)
        {
            counters.InaccessibleCount++;
        }
        catch (IOException)
        {
            counters.InaccessibleCount++;
        }
    }

    private static void RecordScannedEntry(
        DirectoryScanFrame currentFrame,
        DirectoryEntrySnapshot entry,
        Stack<DirectoryScanFrame> traversalStack,
        TraversalCounters counters)
    {
        if (FileAttributeFlags.IsCloudPlaceholder(entry.RawAttributes))
        {
            counters.SkippedCloudCount++;
            return;
        }

        if (FileAttributeFlags.IsReparsePoint(entry.RawAttributes))
        {
            counters.SkippedReparseCount++;
            return;
        }

        if (entry.IsDirectory)
        {
            currentFrame.DirCount++;
            traversalStack.Push(new DirectoryScanFrame(entry.FullPath, currentFrame.Depth + 1, currentFrame));
            return;
        }

        currentFrame.FileCount++;
        currentFrame.SizeBytes += entry.Length;
    }

    private static void FoldFrameIntoParentAndRecord(
        DirectoryScanFrame completedFrame,
        ScanTraversalContext traversal)
    {
        if (completedFrame.Parent is not null)
        {
            completedFrame.Parent.SizeBytes += completedFrame.SizeBytes;
            completedFrame.Parent.FileCount += completedFrame.FileCount;
            completedFrame.Parent.DirCount += completedFrame.DirCount;
        }

        if (completedFrame.Depth <= traversal.MaxDepth || traversal.AlwaysTrackPaths.Contains(completedFrame.Path))
        {
            traversal.RecordedFolders.Add(new FolderStatRecord(
                completedFrame.Path,
                completedFrame.Depth,
                completedFrame.SizeBytes,
                completedFrame.FileCount,
                completedFrame.DirCount));
        }
    }

    private sealed class ScanTraversalContext(int maxDepth, HashSet<string> alwaysTrackPaths)
    {
        public int MaxDepth { get; } = maxDepth;
        public HashSet<string> AlwaysTrackPaths { get; } = alwaysTrackPaths;
        public TraversalCounters Counters { get; } = new();
        public List<FolderStatRecord> RecordedFolders { get; } = [];
    }

    private sealed class DirectoryScanFrame(string path, int depth, DirectoryScanFrame? parent)
    {
        public string Path { get; } = path;
        public int Depth { get; } = depth;
        public DirectoryScanFrame? Parent { get; } = parent;
        public bool ChildrenExpanded { get; set; }
        public long SizeBytes { get; set; }
        public long FileCount { get; set; }
        public long DirCount { get; set; }
    }

    private sealed class TraversalCounters
    {
        public int SkippedReparseCount { get; set; }
        public int SkippedCloudCount { get; set; }
        public int InaccessibleCount { get; set; }
    }
}
