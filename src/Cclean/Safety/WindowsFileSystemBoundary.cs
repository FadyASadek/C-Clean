using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cclean.Safety;

public sealed class WindowsFileSystemBoundary : IFileSystemBoundary
{
    private const int InitialPathBufferLength = 512;
    private const int ExtendedPathThreshold = 248;

    public bool TryGetRawAttributes(string path, out int rawAttributes)
    {
        uint nativeAttributes = NativePathMethods.GetFileAttributesW(ToNativeWin32Path(path));
        if (nativeAttributes == NativePathMethods.InvalidFileAttributes)
        {
            rawAttributes = 0;
            return false;
        }

        rawAttributes = unchecked((int)nativeAttributes);
        return true;
    }

    public bool TryResolveFinalPath(string path, out string finalPath, out int win32Error)
    {
        finalPath = string.Empty;
        if (!TryGetRawAttributes(path, out int rawAttributes))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        // Refuse to open any handle on cloud placeholders or reparse points before CreateFileW.
        if (FileAttributeFlags.IsCloudPlaceholder(rawAttributes)
            || FileAttributeFlags.IsReparsePoint(rawAttributes))
        {
            win32Error = NativePathMethods.ErrorAccessDenied;
            return false;
        }

        // Omitting FILE_FLAG_OPEN_REPARSE_POINT is deliberate: if a TOCTOU race swapped a
        // reparse point after GetFileAttributesW, GetFinalPathNameByHandleW exposes the
        // redirected target so PathGuard catches canonical divergence, while OPEN_NO_RECALL
        // blocks silent OneDrive hydration if a cloud placeholder raced in.
        using SafeFileHandle queryHandle = NativePathMethods.CreateFileW(
            ToNativeWin32Path(path),
            dwDesiredAccess: 0,
            NativePathMethods.FileShareRead | NativePathMethods.FileShareWrite | NativePathMethods.FileShareDelete,
            IntPtr.Zero,
            NativePathMethods.OpenExisting,
            NativePathMethods.FileFlagBackupSemantics | NativePathMethods.FileFlagOpenNoRecall,
            IntPtr.Zero);

        if (queryHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        return TryReadFinalPathFromHandle(queryHandle, out finalPath, out win32Error);
    }

    public string NormalizeLongPath(string path)
    {
        string fullPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(Path.GetFullPath(path));
        if (TryQueryExistingLongPath(fullPath, out string directLongPath))
        {
            return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(directLongPath);
        }

        return NormalizeLongPathViaDeepestExistingAncestor(fullPath);
    }

    public IEnumerable<DirectoryEntrySnapshot> EnumerateEntriesSkippingReparse(string directoryPath)
    {
        EnumerationOptions options = new()
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        return CreateSnapshotEnumerable(directoryPath, options);
    }

    public IEnumerable<DirectoryEntrySnapshot> EnumerateAllEntriesForAudit(string directoryPath)
    {
        EnumerationOptions options = new()
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        return CreateSnapshotEnumerable(directoryPath, options);
    }

    public bool TryGetFileMetadata(string path, out long sizeBytes, out DateTime lastWriteTimeUtc)
    {
        sizeBytes = 0;
        lastWriteTimeUtc = default;

        if (!NativePathMethods.GetFileAttributesExW(
                ToNativeWin32Path(path),
                NativePathMethods.GetFileExInfoStandard,
                out NativePathMethods.Win32FileAttributeData attributeData))
        {
            return false;
        }

        int rawAttributes = unchecked((int)attributeData.FileAttributes);
        if (FileAttributeFlags.IsDirectory(rawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(rawAttributes)
            || FileAttributeFlags.IsReparsePoint(rawAttributes))
        {
            return false;
        }

        sizeBytes = attributeData.FileSize;
        lastWriteTimeUtc = attributeData.LastWriteTimeUtc;
        return true;
    }

    public bool TryGetDirectoryWriteTimeUtc(string path, out DateTime lastWriteTimeUtc)
    {
        lastWriteTimeUtc = default;

        // Atomic GetFileAttributesExW avoids Directory.GetLastWriteTimeUtc returning 1601-01-01 on failure.
        if (!NativePathMethods.GetFileAttributesExW(
                ToNativeWin32Path(path),
                NativePathMethods.GetFileExInfoStandard,
                out NativePathMethods.Win32FileAttributeData attributeData))
        {
            return false;
        }

        int rawAttributes = unchecked((int)attributeData.FileAttributes);
        if (!FileAttributeFlags.IsDirectory(rawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(rawAttributes)
            || FileAttributeFlags.IsReparsePoint(rawAttributes))
        {
            return false;
        }

        lastWriteTimeUtc = attributeData.LastWriteTimeUtc;
        return true;
    }

    public bool TryReadTextFile(string path, out string content)
    {
        content = string.Empty;
        if (!TryGetRawAttributes(path, out int rawAttributes)
            || FileAttributeFlags.IsDirectory(rawAttributes)
            || FileAttributeFlags.IsReparsePoint(rawAttributes)
            || FileAttributeFlags.IsCloudPlaceholder(rawAttributes))
        {
            return false;
        }

        try
        {
            content = File.ReadAllText(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteEmptyDirectory(string path) => Directory.Delete(path, recursive: false);

    private static bool TryReadFinalPathFromHandle(
        SafeFileHandle queryHandle,
        out string finalPath,
        out int win32Error)
    {
        char[] pathBuffer = new char[InitialPathBufferLength];
        uint requiredLength = NativePathMethods.GetFinalPathNameByHandleW(
            queryHandle,
            pathBuffer,
            (uint)pathBuffer.Length,
            NativePathMethods.VolumeNameDos);

        if (requiredLength >= pathBuffer.Length)
        {
            pathBuffer = new char[requiredLength + 1];
            requiredLength = NativePathMethods.GetFinalPathNameByHandleW(
                queryHandle,
                pathBuffer,
                (uint)pathBuffer.Length,
                NativePathMethods.VolumeNameDos);
        }

        if (requiredLength == 0 || requiredLength >= pathBuffer.Length)
        {
            finalPath = string.Empty;
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        finalPath = StripExtendedPathPrefix(new string(pathBuffer, 0, (int)requiredLength));
        win32Error = 0;
        return true;
    }

    private static string StripExtendedPathPrefix(string rawFinalPath)
    {
        const string uncExtendedPrefix = @"\\?\UNC\";
        const string localExtendedPrefix = @"\\?\";

        if (rawFinalPath.StartsWith(uncExtendedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + rawFinalPath[uncExtendedPrefix.Length..];
        }

        string stripped = rawFinalPath.StartsWith(localExtendedPrefix, StringComparison.Ordinal)
            ? rawFinalPath[localExtendedPrefix.Length..]
            : rawFinalPath;

        return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(stripped);
    }

    private static bool TryQueryExistingLongPath(string path, out string longPath)
    {
        string nativePath = ToNativeWin32Path(path);
        char[] pathBuffer = new char[InitialPathBufferLength];
        uint requiredLength = NativePathMethods.GetLongPathNameW(nativePath, pathBuffer, (uint)pathBuffer.Length);

        if (requiredLength >= pathBuffer.Length)
        {
            pathBuffer = new char[requiredLength + 1];
            requiredLength = NativePathMethods.GetLongPathNameW(nativePath, pathBuffer, (uint)pathBuffer.Length);
        }

        if (requiredLength == 0 || requiredLength >= pathBuffer.Length)
        {
            longPath = string.Empty;
            return false;
        }

        longPath = StripExtendedPathPrefix(new string(pathBuffer, 0, (int)requiredLength));
        return true;
    }

    private static string ToNativeWin32Path(string path)
    {
        if (path.Length >= ExtendedPathThreshold
            && PathNormalization.HasValidDriveRootPrefix(path)
            && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return @"\\?\" + path.Replace('/', '\\');
        }

        return path;
    }

    private static string NormalizeLongPathViaDeepestExistingAncestor(string fullPath)
    {
        Stack<string> missingSegments = new();
        string? probePath = fullPath;

        while (!string.IsNullOrEmpty(probePath) && !PathNormalization.IsDriveRoot(probePath))
        {
            string? parentPath = Path.GetDirectoryName(probePath);
            string segmentName = Path.GetFileName(probePath);
            if (string.IsNullOrEmpty(parentPath) || string.IsNullOrEmpty(segmentName))
            {
                break;
            }

            missingSegments.Push(segmentName);
            probePath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(parentPath);

            if (TryQueryExistingLongPath(probePath, out string resolvedAncestor))
            {
                string rebuilt = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(resolvedAncestor);
                while (missingSegments.Count > 0)
                {
                    rebuilt = Path.Combine(rebuilt, missingSegments.Pop());
                }

                return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rebuilt);
            }
        }

        return fullPath;
    }

    private static FileSystemEnumerable<DirectoryEntrySnapshot> CreateSnapshotEnumerable(
        string directoryPath,
        EnumerationOptions options)
    {
        return new FileSystemEnumerable<DirectoryEntrySnapshot>(
            directoryPath,
            static (ref FileSystemEntry entry) => new DirectoryEntrySnapshot(
                PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(entry.ToFullPath()),
                entry.FileName.ToString(),
                entry.IsDirectory,
                unchecked((int)entry.Attributes),
                entry.IsDirectory ? 0L : entry.Length,
                entry.LastWriteTimeUtc.UtcDateTime),
            options);
    }
}
