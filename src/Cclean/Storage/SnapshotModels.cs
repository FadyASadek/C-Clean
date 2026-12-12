namespace Cclean.Storage;

public sealed class SnapshotMetadata
{
    public required DateTime CapturedAtUtc { get; init; }
    public required string MachineName { get; init; }
    public required string RootPath { get; init; }
    public required string Source { get; init; }
    public required int MaxDepth { get; init; }
    public required long TotalBytes { get; init; }
    public required long TotalFiles { get; init; }
    public required long TotalDirs { get; init; }
    public required int SkippedReparseCount { get; init; }
    public required int SkippedCloudCount { get; init; }
    public required int InaccessibleCount { get; init; }
}

public sealed class SnapshotRecord
{
    public required long Id { get; init; }
    public required DateTime CapturedAtUtc { get; init; }
    public required string MachineName { get; init; }
    public required string RootPath { get; init; }
    public required string Source { get; init; }
    public required int MaxDepth { get; init; }
    public required long TotalBytes { get; init; }
    public required long TotalFiles { get; init; }
    public required long TotalDirs { get; init; }
    public required int SkippedReparseCount { get; init; }
    public required int SkippedCloudCount { get; init; }
    public required int InaccessibleCount { get; init; }
}

public sealed record FolderStatRecord(
    string Path,
    int Depth,
    long SizeBytes,
    long FileCount,
    long DirCount);

public sealed record ScanOutcome(
    SnapshotMetadata Metadata,
    IReadOnlyList<FolderStatRecord> Entries);
