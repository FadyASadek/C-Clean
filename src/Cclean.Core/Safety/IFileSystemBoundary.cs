namespace Cclean.Safety;

public readonly record struct DirectoryEntrySnapshot(
    string FullPath,
    string Name,
    bool IsDirectory,
    int RawAttributes,
    long Length,
    DateTime LastWriteTimeUtc);

public interface IFileSystemBoundary
{
    bool TryGetRawAttributes(string path, out int rawAttributes);

    bool TryResolveFinalPath(string path, out string finalPath, out int win32Error);

    string NormalizeLongPath(string path);

    IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath);

    IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath);

    bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc);

    bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc);

    bool TryReadTextFile(string path, out string content);

    void DeleteFile(string path);

    void DeleteEmptyDirectory(string path);
}
