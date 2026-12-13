namespace Cclean.Safety;

public static class HardProtectedPaths
{
    private const string WhatsAppPackageSegmentPrefix = "5319275A.WhatsAppDesktop";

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

    private static readonly HashSet<string> ProtectedUserFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Downloads",
        "Desktop",
        "Documents",
        "Pictures",
        "Videos",
        "Music",
        "Saved Games",
        "Favorites",
        "Contacts"
    };

    private static readonly HashSet<string> ProtectedApplicationSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claude-Data",
        "Telegram Desktop",
        "WhatsApp"
    };

    private static readonly HashSet<string> ProtectedBrowserDataSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies",
        "Cookies-journal",
        "Login Data",
        "Login Data For Account",
        "Login Data-journal",
        "Web Data",
        "Web Data-journal",
        "History",
        "History-journal",
        "Bookmarks",
        "Bookmarks.bak",
        "Favicons",
        "Favicons-journal",
        "Local Storage",
        "Session Storage",
        "IndexedDB",
        "Preferences",
        "Secure Preferences",
        "Extensions",
        "Extension State",
        "Local Extension Settings",
        "Sync Extension Settings",
        "Sessions",
        "key4.db",
        "logins.json",
        "cookies.sqlite",
        "cookies.sqlite-wal",
        "cookies.sqlite-shm",
        "places.sqlite",
        "places.sqlite-wal",
        "places.sqlite-shm",
        "formhistory.sqlite",
        "cert9.db"
    };

    private static readonly HashSet<string> ChromiumBrowserSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chrome",
        "Edge",
        "Brave-Browser",
        "Vivaldi"
    };

    private static readonly HashSet<string> ChromiumDisposableCacheSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code Cache",
        "GPUCache",
        "DawnCache",
        "DawnGraphiteCache",
        "DawnWebGPUCache",
        "GrShaderCache",
        "ShaderCache"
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
        if (segments.Length == 0 || MatchesImmutableProtectionRule(segments))
        {
            return true;
        }

        return IsUnallowlistedTargetDriveRootPath(trimmedPath, segments, policy);
    }

    private static bool MatchesImmutableProtectionRule(string[] segments) =>
        IsProtectedWindowsOrProgramFilesPath(segments)
        || ContainsProtectedApplicationSegment(segments)
        || ContainsProtectedUserProfileSubtree(segments)
        || ContainsProtectedBrowserOrDiscordPath(segments)
        || ContainsProtectedCapCutProjectPath(segments);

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
            if (IsProtectedApplicationSegment(segments[index])
                || IsAntigravityCliPair(segments, index)
                || IsMobileSyncBackupPair(segments, index))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedApplicationSegment(string segment) =>
        ProtectedApplicationSegments.Contains(segment)
        || segment.StartsWith(WhatsAppPackageSegmentPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsAntigravityCliPair(string[] segments, int index) =>
        index + 1 < segments.Length
        && string.Equals(segments[index], ".gemini", StringComparison.OrdinalIgnoreCase)
        && string.Equals(segments[index + 1], "antigravity-cli", StringComparison.OrdinalIgnoreCase);

    private static bool IsMobileSyncBackupPair(string[] segments, int index) =>
        index + 1 < segments.Length
        && string.Equals(segments[index], "MobileSync", StringComparison.OrdinalIgnoreCase)
        && string.Equals(segments[index + 1], "Backup", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsProtectedCapCutProjectPath(string[] segments)
    {
        bool insideCapCut = false;
        foreach (string segment in segments)
        {
            if (string.Equals(segment, "com.lveditor.draft", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (insideCapCut && string.Equals(segment, "Projects", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            insideCapCut = insideCapCut || string.Equals(segment, "CapCut", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool ContainsProtectedUserProfileSubtree(string[] segments)
    {
        for (int index = 0; index + 2 < segments.Length; index++)
        {
            if (!string.Equals(segments[index], "Users", StringComparison.OrdinalIgnoreCase)
                || segments[index + 1].Length == 0)
            {
                continue;
            }

            string userSubfolder = segments[index + 2];
            if (userSubfolder.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)
                || ProtectedUserFolders.Contains(userSubfolder))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsProtectedBrowserOrDiscordPath(string[] segments) =>
        ContainsProtectedBrowserDataSegment(segments)
        || IsProtectedChromiumUserDataPath(segments)
        || IsProtectedOperaProfilePath(segments)
        || IsProtectedFirefoxProfilePath(segments)
        || ContainsProtectedDiscordSettings(segments);

    private static bool ContainsProtectedBrowserDataSegment(string[] segments)
    {
        foreach (string segment in segments)
        {
            if (ProtectedBrowserDataSegments.Contains(segment))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedChromiumUserDataPath(string[] segments)
    {
        for (int index = 0; index + 1 < segments.Length; index++)
        {
            if (ChromiumBrowserSegments.Contains(segments[index])
                && string.Equals(segments[index + 1], "User Data", StringComparison.OrdinalIgnoreCase)
                && !IsStrictDescendantOfChromiumCache(segments, index + 2))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedOperaProfilePath(string[] segments)
    {
        for (int index = 0; index < segments.Length; index++)
        {
            if (string.Equals(segments[index], "Opera Software", StringComparison.OrdinalIgnoreCase)
                && !IsStrictDescendantOfChromiumCache(segments, index + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStrictDescendantOfChromiumCache(string[] segments, int searchStart)
    {
        for (int index = searchStart; index < segments.Length; index++)
        {
            if (ChromiumDisposableCacheSegments.Contains(segments[index])
                && HasNonEmptyDescendant(segments, index + 1))
            {
                return true;
            }

            if (MatchesTwoSegmentChromiumCache(segments, index)
                && HasNonEmptyDescendant(segments, index + 2))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesTwoSegmentChromiumCache(string[] segments, int startIndex)
    {
        if (startIndex + 1 >= segments.Length)
        {
            return false;
        }

        bool isCacheDataLeaf = string.Equals(segments[startIndex + 1], "Cache_Data", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(segments[startIndex], "Cache", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[startIndex], "System Cache", StringComparison.OrdinalIgnoreCase));

        return isCacheDataLeaf
            || (string.Equals(segments[startIndex], "Service Worker", StringComparison.OrdinalIgnoreCase)
                && string.Equals(segments[startIndex + 1], "CacheStorage", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsProtectedFirefoxProfilePath(string[] segments)
    {
        for (int index = 0; index + 2 < segments.Length; index++)
        {
            if (string.Equals(segments[index], "Mozilla", StringComparison.OrdinalIgnoreCase)
                && string.Equals(segments[index + 1], "Firefox", StringComparison.OrdinalIgnoreCase)
                && string.Equals(segments[index + 2], "Profiles", StringComparison.OrdinalIgnoreCase)
                && !IsStrictDescendantOfSegment(segments, index + 3, "cache2"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStrictDescendantOfSegment(string[] segments, int searchStart, string allowedFolder)
    {
        for (int index = searchStart; index < segments.Length; index++)
        {
            if (string.Equals(segments[index], allowedFolder, StringComparison.OrdinalIgnoreCase)
                && HasNonEmptyDescendant(segments, index + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsProtectedDiscordSettings(string[] segments)
    {
        bool insideDiscord = false;
        foreach (string segment in segments)
        {
            if (!insideDiscord)
            {
                insideDiscord = string.Equals(segment, "discord", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (string.Equals(segment, "settings.json", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasNonEmptyDescendant(string[] segments, int startIndex)
    {
        for (int index = startIndex; index < segments.Length; index++)
        {
            if (segments[index].Length > 0)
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
