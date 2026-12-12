namespace Cclean.Safety;

public static class PathNormalization
{
    public static string TrimTrailingSeparatorUnlessDriveRoot(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        string normalized = path.Replace('/', '\\').TrimEnd('\\');
        if (normalized.Length == 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        {
            return $"{char.ToUpperInvariant(normalized[0])}:\\";
        }

        return normalized;
    }

    public static string NormalizeDriveRoot(string driveSpecification)
    {
        string trimmed = driveSpecification.Trim().Replace('/', '\\');
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        if (trimmed.Length == 3
            && char.IsAsciiLetter(trimmed[0])
            && trimmed[1] == ':'
            && trimmed[2] == '\\')
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        throw new InvalidDataException($"Invalid target drive specification: '{driveSpecification}'.");
    }

    public static bool IsDriveRoot(string path) =>
        path.Length == 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && (path[2] == '\\' || path[2] == '/');

    public static bool HasValidDriveRootPrefix(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && (path[2] == '\\' || path[2] == '/');

    public static bool IsStrictDescendantOf(string candidatePath, string ancestorDirectory)
    {
        string normalizedCandidate = TrimTrailingSeparatorUnlessDriveRoot(candidatePath);
        string normalizedAncestor = TrimTrailingSeparatorUnlessDriveRoot(ancestorDirectory);

        if (IsDriveRoot(normalizedAncestor))
        {
            return normalizedCandidate.Length > normalizedAncestor.Length
                && normalizedCandidate.StartsWith(normalizedAncestor, StringComparison.OrdinalIgnoreCase);
        }

        return normalizedCandidate.Length > normalizedAncestor.Length + 1
            && normalizedCandidate.StartsWith(normalizedAncestor, StringComparison.OrdinalIgnoreCase)
            && normalizedCandidate[normalizedAncestor.Length] == '\\';
    }

    public static bool IsEqualOrDescendantOf(string candidatePath, string ancestorDirectory)
    {
        string normalizedCandidate = TrimTrailingSeparatorUnlessDriveRoot(candidatePath);
        string normalizedAncestor = TrimTrailingSeparatorUnlessDriveRoot(ancestorDirectory);

        return string.Equals(normalizedCandidate, normalizedAncestor, StringComparison.OrdinalIgnoreCase)
            || IsStrictDescendantOf(normalizedCandidate, normalizedAncestor);
    }

    public static IReadOnlyList<string> GetAncestorDirectoriesBelowDriveRoot(string normalizedPath)
    {
        string trimmed = TrimTrailingSeparatorUnlessDriveRoot(normalizedPath);
        if (!HasValidDriveRootPrefix(trimmed) || IsDriveRoot(trimmed))
        {
            return [];
        }

        string relativeRemainder = trimmed[3..];
        string[] segments = relativeRemainder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length <= 1)
        {
            return [];
        }

        string drivePrefix = trimmed[..3];
        List<string> ancestors = new(segments.Length - 1);
        string current = drivePrefix;

        for (int index = 0; index < segments.Length - 1; index++)
        {
            current = index == 0 ? current + segments[index] : $"{current}\\{segments[index]}";
            ancestors.Add(current);
        }

        return ancestors;
    }

    public static int ComputeDepthRelativeToRoot(string candidatePath, string rootPath)
    {
        string normalizedCandidate = TrimTrailingSeparatorUnlessDriveRoot(candidatePath);
        string normalizedRoot = TrimTrailingSeparatorUnlessDriveRoot(rootPath);

        if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (!IsStrictDescendantOf(normalizedCandidate, normalizedRoot))
        {
            return -1;
        }

        int tailStart = IsDriveRoot(normalizedRoot) ? normalizedRoot.Length : normalizedRoot.Length + 1;
        string relativeTail = normalizedCandidate[tailStart..];
        return relativeTail.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public static string[] GetPathSegmentsBelowDriveRoot(string normalizedPath)
    {
        string trimmed = TrimTrailingSeparatorUnlessDriveRoot(normalizedPath);
        if (!HasValidDriveRootPrefix(trimmed) || trimmed.Length <= 3)
        {
            return [];
        }

        return trimmed[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }
}
