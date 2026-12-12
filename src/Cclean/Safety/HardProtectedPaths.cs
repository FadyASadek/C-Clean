namespace Cclean.Safety;

public static class HardProtectedPaths
{
    private static readonly HashSet<string> ProtectedWindowsSubdirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinSxS",
        "Installer",
        "System32",
        "SysWOW64",
        "Boot",
        "servicing"
    };

    private static readonly HashSet<string> ProtectedRootDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Files",
        "Program Files (x86)"
    };

    private static readonly HashSet<string> StandardWindowsRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin",
        "Config.Msi",
        "Documents and Settings",
        "OneDriveTemp",
        "PerfLogs",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Recovery",
        "System Volume Information",
        "Users",
        "Windows"
    };

    public static IReadOnlySet<string> StandardWindowsRootDirectoryNames => StandardWindowsRoots;

    public static bool IsHardProtected(string normalizedPath, SafetyPolicy policy)
    {
        string trimmedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(normalizedPath);
        if (!PathNormalization.HasValidDriveRootPrefix(trimmedPath) || PathNormalization.IsDriveRoot(trimmedPath))
        {
            return true;
        }

        string[] segments = PathNormalization.GetPathSegmentsBelowDriveRoot(trimmedPath)
            .Select(NormalizeWin32Segment)
            .ToArray();
        if (segments.Length == 0)
        {
            return true;
        }

        if (IsProtectedWindowsOrProgramFilesPath(segments)
            || ContainsProtectedApplicationSegment(segments)
            || ContainsUserOneDrivePath(segments))
        {
            return true;
        }

        return IsUnallowlistedTargetDriveRootPath(trimmedPath, segments, policy);
    }

    private static bool IsProtectedWindowsOrProgramFilesPath(string[] segments)
    {
        if (ProtectedRootDirectories.Contains(segments[0]))
        {
            return true;
        }

        return string.Equals(segments[0], "Windows", StringComparison.OrdinalIgnoreCase)
            && segments.Length >= 2
            && ProtectedWindowsSubdirectories.Contains(segments[1]);
    }

    private static bool ContainsProtectedApplicationSegment(string[] segments)
    {
        for (int index = 0; index < segments.Length; index++)
        {
            if (string.Equals(segments[index], "Claude-Data", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(segments[index], ".gemini", StringComparison.OrdinalIgnoreCase)
                && index + 1 < segments.Length
                && string.Equals(segments[index + 1], "antigravity-cli", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsUserOneDrivePath(string[] segments)
    {
        for (int index = 0; index + 2 < segments.Length; index++)
        {
            if (string.Equals(segments[index], "Users", StringComparison.OrdinalIgnoreCase)
                && segments[index + 1].Length > 0
                && segments[index + 2].StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnallowlistedTargetDriveRootPath(
        string trimmedPath,
        string[] segments,
        SafetyPolicy policy)
    {
        int depth = PathNormalization.ComputeDepthRelativeToRoot(trimmedPath, policy.TargetDrive);
        if (depth == 1 && !policy.IsStrictlyInsideAllowedRoot(trimmedPath))
        {
            return true;
        }

        // Any subtree under an unknown C:\ top-level directory (e.g. C:\00_Arabic\...) is hard-protected.
        return depth >= 1
            && string.Equals(policy.TargetDrive, @"C:\", StringComparison.OrdinalIgnoreCase)
            && !StandardWindowsRoots.Contains(segments[0])
            && !policy.IsStrictlyInsideAllowedRoot(trimmedPath);
    }

    // Win32 strips trailing dots and spaces from path segments during lookup.
    private static string NormalizeWin32Segment(string segment) =>
        segment.TrimEnd('.', ' ');
}
