namespace Cclean.Boundaries;

public sealed record RecycleBinMetadataEntry(
    string MetadataFilePath,
    string PayloadPath,
    string OriginalFileName,
    long OriginalSizeBytes,
    DateTime DeletedAtUtc);

public sealed record RecycleBinAgedScanSnapshot(
    long AgedSizeBytes,
    long AgedItemCount,
    IReadOnlyList<string> RecentOriginalFileNames,
    IReadOnlyList<RecycleBinMetadataEntry> AgedEntries);

public sealed record RecycleBinAgedCleanOutcome(
    long BytesFreed,
    int DeletedCount,
    int LockedSkippedCount,
    int GuardrailRejectedCount);

public interface IRecycleBinAgedInspector
{
    RecycleBinAgedScanSnapshot InspectSystemDrive(string rootPath, TimeSpan minAge);

    RecycleBinAgedCleanOutcome CleanAgedSystemDrive(string rootPath, TimeSpan minAge, CancellationToken cancellationToken = default);
}
