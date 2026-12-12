using Cclean.Storage;

namespace Cclean.Drift;

public sealed class FolderDeltaEntry
{
    public required string Path { get; init; }
    public required int Depth { get; init; }
    public required long BaselineBytes { get; init; }
    public required long LatestBytes { get; init; }
    public required long DeltaBytes { get; init; }
    public required long BaselineFiles { get; init; }
    public required long LatestFiles { get; init; }
    public required long DeltaFiles { get; init; }
    public required long BaselineDirs { get; init; }
    public required long LatestDirs { get; init; }
    public required long DeltaDirs { get; init; }
    public string? MatchedRuleLabel { get; init; }

    public long DeltaEntryCount => DeltaFiles + DeltaDirs;

    public bool IsCovered => !string.IsNullOrEmpty(MatchedRuleLabel);
}

public sealed class DriftReport
{
    public required SnapshotRecord LatestSnapshot { get; init; }
    public SnapshotRecord? BaselineSnapshot { get; init; }
    public required long TotalDeltaBytes { get; init; }
    public required long TotalDeltaFiles { get; init; }
    public required long TotalDeltaDirs { get; init; }
    public required IReadOnlyList<FolderDeltaEntry> UncoveredByBytes { get; init; }
    public required IReadOnlyList<FolderDeltaEntry> UncoveredByCount { get; init; }
    public required IReadOnlyList<FolderDeltaEntry> CoveredDeltas { get; init; }
    public required IReadOnlyList<FolderDeltaEntry> SingleSnapshotUncovered { get; init; }
    public required IReadOnlyList<FolderDeltaEntry> SingleSnapshotCovered { get; init; }

    public bool IsSingleSnapshotSummary => BaselineSnapshot is null;
}
