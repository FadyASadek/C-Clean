using System.Collections.Concurrent;
using Cclean.Safety;

namespace Cclean.Tests.TestSupport;

public sealed record BoundaryCallRecord(string MethodName, string NormalizedPath);

public sealed class CloudAttributeOverlayBoundary : IFileSystemBoundary
{
    private readonly IFileSystemBoundary _inner;
    private readonly ConcurrentDictionary<string, int> _attributeOverlays = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<BoundaryCallRecord> _handleOpenCalls = new();
    private readonly ConcurrentQueue<BoundaryCallRecord> _deleteCalls = new();

    public CloudAttributeOverlayBoundary(IFileSystemBoundary? inner = null)
    {
        _inner = inner ?? new WindowsFileSystemBoundary();
    }

    public IReadOnlyList<BoundaryCallRecord> HandleOpenCalls => _handleOpenCalls.ToArray();

    public IReadOnlyList<BoundaryCallRecord> DeleteCalls => _deleteCalls.ToArray();

    public void OverlayAttributes(string path, int attributeBitmask)
    {
        string key = NormalizeKey(path);
        _attributeOverlays.AddOrUpdate(key, attributeBitmask, (_, existing) => existing | attributeBitmask);
    }

    public void ClearRecordedCalls()
    {
        while (_handleOpenCalls.TryDequeue(out _))
        {
        }

        while (_deleteCalls.TryDequeue(out _))
        {
        }
    }

    public int CountHandleOpenCallsFor(string path)
    {
        string key = NormalizeKey(path);
        return _handleOpenCalls.Count(call => string.Equals(call.NormalizedPath, key, StringComparison.OrdinalIgnoreCase));
    }

    public int CountDeleteCallsFor(string path)
    {
        string key = NormalizeKey(path);
        return _deleteCalls.Count(call => string.Equals(call.NormalizedPath, key, StringComparison.OrdinalIgnoreCase));
    }

    public bool TryGetRawAttributes(string path, out int rawAttributes)
    {
        if (!_inner.TryGetRawAttributes(path, out rawAttributes))
        {
            return false;
        }

        if (_attributeOverlays.TryGetValue(NormalizeKey(path), out int overlayMask))
        {
            rawAttributes |= overlayMask;
        }

        return true;
    }

    public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error)
    {
        _handleOpenCalls.Enqueue(new BoundaryCallRecord(nameof(TryResolveFinalPath), NormalizeKey(path)));
        return _inner.TryResolveFinalPath(path, out finalPath, out win32Error);
    }

    public string NormalizeLongPath(string path) => _inner.NormalizeLongPath(path);

    public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath) =>
        ApplyAttributeOverlays(_inner.EnumerateEntriesSkippingReparse(directoryPath));

    public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath) =>
        ApplyAttributeOverlays(_inner.EnumerateAllEntriesForAudit(directoryPath));

    public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc)
    {
        _handleOpenCalls.Enqueue(new BoundaryCallRecord(nameof(TryGetFileMetadata), NormalizeKey(path)));
        return _inner.TryGetFileMetadata(path, out sizeBytes, out lastWriteTimeUtc);
    }

    public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc)
    {
        if (_attributeOverlays.TryGetValue(NormalizeKey(path), out int overlayMask)
            && (FileAttributeFlags.IsCloudPlaceholder(overlayMask) || FileAttributeFlags.IsReparsePoint(overlayMask)))
        {
            lastWriteTimeUtc = default;
            return false;
        }

        return _inner.TryGetDirectoryWriteTimeUtc(path, out lastWriteTimeUtc);
    }

    public bool TryReadTextFile(string path, out string content)
    {
        _handleOpenCalls.Enqueue(new BoundaryCallRecord(nameof(TryReadTextFile), NormalizeKey(path)));
        return _inner.TryReadTextFile(path, out content);
    }

    public void DeleteFile(string path)
    {
        _deleteCalls.Enqueue(new BoundaryCallRecord(nameof(DeleteFile), NormalizeKey(path)));
        _inner.DeleteFile(path);
    }

    public void DeleteEmptyDirectory(string path)
    {
        _deleteCalls.Enqueue(new BoundaryCallRecord(nameof(DeleteEmptyDirectory), NormalizeKey(path)));
        _inner.DeleteEmptyDirectory(path);
    }

    private IEnumerable<DirectoryEntrySnapshot> ApplyAttributeOverlays(
        IEnumerable<DirectoryEntrySnapshot> source)
    {
        foreach (DirectoryEntrySnapshot entry in source)
        {
            if (_attributeOverlays.TryGetValue(NormalizeKey(entry.FullPath), out int overlayMask))
            {
                yield return entry with { RawAttributes = entry.RawAttributes | overlayMask };
            }
            else
            {
                yield return entry;
            }
        }
    }

    private static string NormalizeKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        try
        {
            return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(Path.GetFullPath(path));
        }
        catch (ArgumentException)
        {
            return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(path);
        }
        catch (NotSupportedException)
        {
            return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(path);
        }
    }
}
