using System.Diagnostics;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsFileVersionInspector : IFileVersionInspector
{
    private readonly IFileSystemBoundary _fileSystem;

    public WindowsFileVersionInspector(IFileSystemBoundary? fileSystem = null)
    {
        _fileSystem = fileSystem ?? new WindowsFileSystemBoundary();
    }

    public Version? TryGetFileVersion(string filePath)
    {
        if (!IsInspectableLocalFile(filePath))
        {
            return null;
        }

        try
        {
            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(filePath);
            return ExtractVersion(versionInfo);
        }
        catch (Exception exception) when (exception is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private bool IsInspectableLocalFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || filePath.Contains('\0'))
        {
            return false;
        }

        // Check raw Win32 attributes before reading version metadata so OneDrive placeholders never hydrate.
        if (!_fileSystem.TryGetRawAttributes(filePath, out int rawAttributes))
        {
            return false;
        }

        return !FileAttributeFlags.IsDirectory(rawAttributes)
            && !FileAttributeFlags.IsReparsePoint(rawAttributes)
            && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);
    }

    private static Version? ExtractVersion(FileVersionInfo versionInfo)
    {
        int major = versionInfo.FileMajorPart;
        int minor = versionInfo.FileMinorPart;
        int build = versionInfo.FileBuildPart;
        int revision = versionInfo.FilePrivatePart;

        if (major < 0 || minor < 0 || build < 0 || revision < 0)
        {
            return null;
        }

        bool hasNumericVersion = major > 0 || minor > 0 || build > 0 || revision > 0;
        if (!hasNumericVersion && string.IsNullOrWhiteSpace(versionInfo.FileVersion))
        {
            return null;
        }

        return new Version(major, minor, build, revision);
    }
}
