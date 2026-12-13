using System.Diagnostics.CodeAnalysis;
using Cclean.Safety;

namespace Cclean.Portable;

public sealed record TargetUserProfileOverride(string ProfilePath, string? UserSid)
{
    public string LocalAppDataPath => Path.Combine(ProfilePath, "AppData", "Local");
    public string AppDataPath => Path.Combine(ProfilePath, "AppData", "Roaming");
    public string TempPath => Path.Combine(ProfilePath, "AppData", "Local", "Temp");
}

public static class TargetUserProfileResolver
{
    public const string TargetProfileArgumentName = "--target-profile";
    public const string TargetSidArgumentName = "--target-sid";

    private const int MinSidLength = 6;
    private const int MaxSidLength = 128;
    private const int MinTrailingSubAuthorityCount = 4;
    private const string LocalOrDomainSidPrefix = "S-1-5-21-";
    private const string EntraIdSidPrefix = "S-1-12-1-";
    private const string DefaultUsersDirectoryName = "Users";

    private static readonly HashSet<string> BlockedProfileFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Default",
        "Default User",
        "Public",
        "All Users",
        "DefaultAppPool",
        "WDAGUtilityAccount"
    };

    public static bool TryParseCommandLineArgs(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out string? rawProfilePath,
        out string? rawUserSid)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? parsedProfilePath = null;
        string? parsedUserSid = null;

        for (int index = 0; index < args.Count; index++)
        {
            if (TryExtractOptionValue(args, ref index, TargetProfileArgumentName, out string? profileCandidate))
            {
                parsedProfilePath = string.IsNullOrWhiteSpace(profileCandidate) ? null : profileCandidate;
            }
            else if (TryExtractOptionValue(args, ref index, TargetSidArgumentName, out string? sidCandidate))
            {
                parsedUserSid = string.IsNullOrWhiteSpace(sidCandidate) ? null : sidCandidate;
            }
        }

        if (string.IsNullOrWhiteSpace(parsedProfilePath))
        {
            rawProfilePath = null;
            rawUserSid = null;
            return false;
        }

        rawProfilePath = parsedProfilePath;
        rawUserSid = parsedUserSid;
        return true;
    }

    public static bool IsValidUserSid([NotNullWhen(true)] string? rawUserSid)
    {
        if (string.IsNullOrWhiteSpace(rawUserSid) || ContainsControlCharacter(rawUserSid))
        {
            return false;
        }

        ReadOnlySpan<char> trimmed = rawUserSid.AsSpan().Trim();
        return trimmed.Length is >= MinSidLength and <= MaxSidLength
            && TryStripAllowedSidPrefix(trimmed, out ReadOnlySpan<char> trailingSubAuthorities)
            && HasValidSubAuthorities(trailingSubAuthorities, MinTrailingSubAuthorityCount);
    }

    public static bool TryValidate(
        string? rawProfilePath,
        string? rawUserSid,
        string systemDriveRoot,
        IFileSystemBoundary fileSystem,
        [NotNullWhen(true)] out TargetUserProfileOverride? validatedOverride,
        string? usersDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        validatedOverride = null;

        if (!TryNormalizeDriveRoot(systemDriveRoot, out string normalizedSystemDriveRoot)
            || !TryValidatePathSyntax(rawProfilePath, out string syntaxNormalizedProfilePath)
            || !syntaxNormalizedProfilePath.StartsWith(normalizedSystemDriveRoot, StringComparison.OrdinalIgnoreCase)
            || !TryResolveUsersRoot(normalizedSystemDriveRoot, usersDirectoryOverride, fileSystem, out string usersRoot))
        {
            return false;
        }

        string normalizedProfilePath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            fileSystem.NormalizeLongPath(syntaxNormalizedProfilePath));

        if (!IsDirectAllowedProfileChild(normalizedProfilePath, usersRoot, normalizedSystemDriveRoot)
            || !AreAncestorsAndTargetSafeDirectories(fileSystem, normalizedProfilePath)
            || !TryResolveVerifiedCanonicalProfilePath(fileSystem, usersRoot, normalizedProfilePath, out string canonicalProfilePath))
        {
            return false;
        }

        string? validatedSid = IsValidUserSid(rawUserSid)
            ? rawUserSid.Trim().ToUpperInvariant()
            : null;

        validatedOverride = new TargetUserProfileOverride(canonicalProfilePath, validatedSid);
        return true;
    }

    private static bool TryExtractOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        out string? optionValue)
    {
        optionValue = null;
        string? current = args[index];
        if (string.IsNullOrEmpty(current))
        {
            return false;
        }

        if (string.Equals(current, optionName, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Count && !IsKnownOptionToken(args[index + 1]))
            {
                index++;
                optionValue = args[index];
            }

            return true;
        }

        if (HasEqualsOptionPrefix(current, optionName))
        {
            optionValue = current[(optionName.Length + 1)..];
            return true;
        }

        return false;
    }

    private static bool IsKnownOptionToken(string? candidate) =>
        MatchesOptionToken(candidate, TargetProfileArgumentName)
        || MatchesOptionToken(candidate, TargetSidArgumentName);

    private static bool MatchesOptionToken(string? candidate, string optionName) =>
        !string.IsNullOrEmpty(candidate)
        && (string.Equals(candidate, optionName, StringComparison.OrdinalIgnoreCase)
            || HasEqualsOptionPrefix(candidate, optionName));

    private static bool HasEqualsOptionPrefix(string candidate, string optionName) =>
        candidate.Length > optionName.Length
        && candidate[optionName.Length] == '='
        && candidate.StartsWith(optionName, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsControlCharacter(string candidateSid)
    {
        foreach (char character in candidateSid)
        {
            if (char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryStripAllowedSidPrefix(
        ReadOnlySpan<char> trimmedSid,
        out ReadOnlySpan<char> trailingSubAuthorities)
    {
        if (trimmedSid.StartsWith(LocalOrDomainSidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trailingSubAuthorities = trimmedSid[LocalOrDomainSidPrefix.Length..];
            return true;
        }

        if (trimmedSid.StartsWith(EntraIdSidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trailingSubAuthorities = trimmedSid[EntraIdSidPrefix.Length..];
            return true;
        }

        trailingSubAuthorities = default;
        return false;
    }

    private static bool HasValidSubAuthorities(ReadOnlySpan<char> remainder, int minimumSegmentCount)
    {
        if (remainder.IsEmpty)
        {
            return false;
        }

        int segmentCount = 0;
        int segmentLength = 0;

        foreach (char character in remainder)
        {
            if (character == '-')
            {
                if (segmentLength == 0)
                {
                    return false;
                }

                segmentCount++;
                segmentLength = 0;
                continue;
            }

            if (!char.IsAsciiDigit(character))
            {
                return false;
            }

            segmentLength++;
        }

        return segmentLength > 0 && segmentCount + 1 >= minimumSegmentCount;
    }

    private static bool TryNormalizeDriveRoot(string? driveRoot, out string normalizedDriveRoot)
    {
        normalizedDriveRoot = string.Empty;
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return false;
        }

        try
        {
            normalizedDriveRoot = PathNormalization.NormalizeDriveRoot(driveRoot);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool TryResolveUsersRoot(
        string normalizedSystemDriveRoot,
        string? usersDirectoryOverride,
        IFileSystemBoundary fileSystem,
        out string usersRoot)
    {
        usersRoot = string.Empty;

        string candidateUsersRoot;
        if (string.IsNullOrWhiteSpace(usersDirectoryOverride))
        {
            candidateUsersRoot = Path.Combine(normalizedSystemDriveRoot, DefaultUsersDirectoryName);
        }
        else if (!TryValidatePathSyntax(usersDirectoryOverride, out candidateUsersRoot))
        {
            return false;
        }

        if (!candidateUsersRoot.StartsWith(normalizedSystemDriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string normalizedUsersRoot = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
            fileSystem.NormalizeLongPath(candidateUsersRoot));

        if (!PathNormalization.IsStrictDescendantOf(normalizedUsersRoot, normalizedSystemDriveRoot))
        {
            return false;
        }

        usersRoot = normalizedUsersRoot;
        return true;
    }

    private static bool TryValidatePathSyntax(string? candidatePath, out string normalizedPath)
    {
        normalizedPath = string.Empty;

        if (string.IsNullOrWhiteSpace(candidatePath)
            || candidatePath.Length != candidatePath.Trim().Length
            || HasForbiddenPathCharacter(candidatePath))
        {
            return false;
        }

        if (candidatePath.StartsWith(@"\\", StringComparison.Ordinal)
            || candidatePath.StartsWith("//", StringComparison.Ordinal)
            || !PathNormalization.HasValidDriveRootPrefix(candidatePath)
            || candidatePath.IndexOf(':', 2) >= 0)
        {
            return false;
        }

        if (!HasValidPathSegments(candidatePath[3..].TrimEnd('\\', '/')))
        {
            return false;
        }

        normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(candidatePath);
        return true;
    }

    private static bool HasForbiddenPathCharacter(string path)
    {
        foreach (char character in path)
        {
            if (character is '\0' or '"' or '<' or '>' or '|' or '*' or '?' || char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasValidPathSegments(string remainder)
    {
        if (remainder.Length == 0)
        {
            return false;
        }

        foreach (string segment in remainder.Split(['\\', '/']))
        {
            if (segment.Length == 0
                || segment is "." or ".."
                || segment.EndsWith('.')
                || segment.EndsWith(' '))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDirectAllowedProfileChild(
        string normalizedProfilePath,
        string usersRoot,
        string normalizedSystemDriveRoot) =>
        normalizedProfilePath.StartsWith(normalizedSystemDriveRoot, StringComparison.OrdinalIgnoreCase)
        && PathNormalization.ComputeDepthRelativeToRoot(normalizedProfilePath, usersRoot) == 1
        && HasMatchingParentDirectory(normalizedProfilePath, usersRoot)
        && IsAllowedProfileLeafName(Path.GetFileName(normalizedProfilePath));

    private static bool HasMatchingParentDirectory(string childPath, string expectedParentDirectory)
    {
        string? parentDirectory = Path.GetDirectoryName(childPath);
        return !string.IsNullOrEmpty(parentDirectory)
            && string.Equals(
                PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(parentDirectory),
                expectedParentDirectory,
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowedProfileLeafName(string leafName) =>
        !string.IsNullOrEmpty(leafName)
        && !leafName.EndsWith('.')
        && !leafName.EndsWith(' ')
        && !BlockedProfileFolderNames.Contains(leafName);

    private static bool AreAncestorsAndTargetSafeDirectories(
        IFileSystemBoundary fileSystem,
        string normalizedProfilePath)
    {
        foreach (string ancestorDirectory in PathNormalization.GetAncestorDirectoriesBelowDriveRoot(normalizedProfilePath))
        {
            if (!IsSafeExistingDirectory(fileSystem, ancestorDirectory))
            {
                return false;
            }
        }

        return IsSafeExistingDirectory(fileSystem, normalizedProfilePath);
    }

    private static bool IsSafeExistingDirectory(IFileSystemBoundary fileSystem, string directoryPath) =>
        fileSystem.TryGetRawAttributes(directoryPath, out int rawAttributes)
        && FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static bool TryResolveVerifiedCanonicalProfilePath(
        IFileSystemBoundary fileSystem,
        string usersRoot,
        string normalizedProfilePath,
        out string canonicalProfilePath)
    {
        canonicalProfilePath = string.Empty;

        if (!fileSystem.TryResolveFinalPath(usersRoot, out string rawCanonicalUsersRoot, out _)
            || !fileSystem.TryResolveFinalPath(normalizedProfilePath, out string rawCanonicalProfilePath, out _))
        {
            return false;
        }

        string canonicalUsersRoot = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rawCanonicalUsersRoot);
        string resolvedProfilePath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rawCanonicalProfilePath);

        if (!string.Equals(canonicalUsersRoot, usersRoot, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(resolvedProfilePath, normalizedProfilePath, StringComparison.OrdinalIgnoreCase)
            || !HasMatchingParentDirectory(resolvedProfilePath, canonicalUsersRoot)
            || !IsAllowedProfileLeafName(Path.GetFileName(resolvedProfilePath)))
        {
            return false;
        }

        canonicalProfilePath = resolvedProfilePath;
        return true;
    }
}
