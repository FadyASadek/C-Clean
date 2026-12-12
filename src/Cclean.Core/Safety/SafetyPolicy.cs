using Cclean.Config;

namespace Cclean.Safety;

public sealed class SafetyPolicy
{
    public SafetyPolicy(
        string targetDrive,
        IReadOnlyList<string> allowedDeleteRoots)
    {
        TargetDrive = PathNormalization.NormalizeDriveRoot(targetDrive);
        AllowedDeleteRoots = DeduplicateCanonicalRoots(allowedDeleteRoots);
    }

    public string TargetDrive { get; }

    public IReadOnlyList<string> AllowedDeleteRoots { get; }

    public static SafetyPolicy FromConfig(ResolvedConfig config)
    {
        List<string> deleteRoots = [];
        foreach (ResolvedAgeDeleteRule deleteRule in config.AgeDeleteRules)
        {
            if (PathNormalization.HasValidDriveRootPrefix(deleteRule.ResolvedRoot))
            {
                deleteRoots.Add(deleteRule.ResolvedRoot);
            }
        }

        return new SafetyPolicy(config.TargetDrive, deleteRoots);
    }

    public bool IsOnTargetDrive(string normalizedPath)
    {
        if (!PathNormalization.HasValidDriveRootPrefix(normalizedPath))
        {
            return false;
        }

        string candidateDrive = PathNormalization.NormalizeDriveRoot(normalizedPath[..3]);
        return string.Equals(candidateDrive, TargetDrive, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsStrictlyInsideAllowedRoot(string normalizedPath)
    {
        foreach (string allowedRoot in AllowedDeleteRoots)
        {
            if (PathNormalization.IsStrictDescendantOf(normalizedPath, allowedRoot))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> DeduplicateCanonicalRoots(IReadOnlyList<string> candidateRoots)
    {
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<string> normalizedRoots = [];

        foreach (string candidateRoot in candidateRoots)
        {
            if (!PathNormalization.HasValidDriveRootPrefix(candidateRoot))
            {
                continue;
            }

            string trimmedRoot = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(candidateRoot);
            if (!PathNormalization.IsDriveRoot(trimmedRoot) && seenRoots.Add(trimmedRoot))
            {
                normalizedRoots.Add(trimmedRoot);
            }
        }

        return normalizedRoots;
    }
}
