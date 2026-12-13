using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Planning;

namespace Cclean.Portable;

public sealed class PortableSettings
{
    public int SchemaVersion { get; init; } = 1;
    public string LanguageCode { get; init; } = "en";
}

public enum PortableCategoryKind
{
    FileRules,
    RecycleBin,
    HeuristicAppCaches,
    WindowsOldCleanup,
    DismComponentCleanup,
    EmptyRootOrphans,
    RecycleBinAged
}

public enum HeuristicConfidence
{
    High,
    Medium
}

public enum SpaceInsightKind
{
    TelegramMedia,
    WhatsAppMedia,
    DownloadsLarge,
    DesktopLarge,
    AppleMobileBackup,
    HibernationFile,
    DockerWslVhdx,
    AiWorkspaceState,
    LargeAppDataOrProgramFiles
}

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Critical
}

public enum PortableCategoryBlockReason
{
    None,
    BrowserRunning,
    RequiresElevation,
    WindowsUpdateActive
}

public enum PortableCategoryCleanStatus
{
    Cleaned,
    CleanedWithLockedSkips,
    SkippedUnselected,
    SkippedBlockedByProcess,
    SkippedRequiresElevation,
    SkippedWindowsUpdateActive,
    SkippedNothingToClean,
    Failed
}

public sealed class PortableCategoryRuleGroup
{
    public required string GroupId { get; init; }
    public required IReadOnlyList<ResolvedAgeDeleteRule> Rules { get; init; }
    public required IReadOnlyList<string> RequiredClosedProcesses { get; init; }
}

public sealed class PortableCategoryDefinition
{
    public required string Id { get; init; }
    public required PortableCategoryKind Kind { get; init; }
    public required string TitleKey { get; init; }
    public required string DescriptionKey { get; init; }
    public required bool CheckedByDefault { get; init; }
    public required bool RequiresElevation { get; init; }
    public required bool RequiresWindowsUpdateIdle { get; init; }
    public required bool HideWhenAbsent { get; init; }
    public required IReadOnlyList<string> BlockingProcessNames { get; init; }
    public required IReadOnlyList<PortableCategoryRuleGroup> RuleGroups { get; init; }
    public required bool DetectedOnMachine { get; init; }
}

public sealed class PortableCategoryScanItem
{
    public required string Id { get; init; }
    public required PortableCategoryKind Kind { get; init; }
    public required string TitleKey { get; init; }
    public required string DescriptionKey { get; init; }
    public required bool CheckedByDefault { get; init; }
    public required bool IsVisible { get; init; }
    public required bool IsSelectable { get; init; }
    public required PortableCategoryBlockReason BlockReason { get; init; }
    public required IReadOnlyList<string> ActiveBlockingProcesses { get; init; }
    public required IReadOnlyList<string> RequiredClosedProcesses { get; init; }
    public required long ReclaimableBytes { get; init; }
    public required long ItemCount { get; init; }
    public required int LockedSkippedDuringScan { get; init; }
    public CleanupPlan? Plan { get; init; }
    public ResolvedConfig? TrustedConfig { get; init; }
    public IReadOnlyList<PortableDiscoveredSubItem> SubItems { get; init; } = [];
    public IReadOnlyList<string> TargetPaths { get; init; } = [];
    public string? WarningNoteKey { get; init; }
    public bool IsSmartCleanSafe { get; init; }
}

public sealed class PortableDiscoveredSubItem
{
    public required string Id { get; init; }
    public required string AppName { get; init; }
    public required string RelativeLeafLabel { get; init; }
    public required string FullPath { get; init; }
    public required long ReclaimableBytes { get; init; }
    public required long ItemCount { get; init; }
    public required HeuristicConfidence Confidence { get; init; }
    public required bool IsSelectable { get; init; }
    public required bool CheckedByDefault { get; init; }
    public required IReadOnlyList<string> BlockingProcesses { get; init; }
    public required IReadOnlyList<string> RequiredClosedProcesses { get; init; }
    public CleanupPlan? Plan { get; init; }
    public ResolvedConfig? TrustedConfig { get; init; }
}

public sealed class SpaceInsightItem
{
    public required string Id { get; init; }
    public required SpaceInsightKind Kind { get; init; }
    public required string TitleKey { get; init; }
    public required string DescriptionKey { get; init; }
    public required string DisplayName { get; init; }
    public required string FolderPath { get; init; }
    public required long SizeBytes { get; init; }
    public required bool CanOpenFolder { get; init; }
    public required bool CanDisableHibernation { get; init; }
    public IReadOnlyList<string> TopSubItems { get; init; } = [];
}

public sealed class HealthDiagnosticItem
{
    public required string Id { get; init; }
    public required DiagnosticSeverity Severity { get; init; }
    public required string TitleKey { get; init; }
    public required string SummaryKey { get; init; }
    public required string RecommendationKey { get; init; }
    public IReadOnlyList<string> FormatArgs { get; init; } = [];
    public string? AffectedPath { get; init; }
}

public sealed class InternalDriveCandidate
{
    public required string DriveRoot { get; init; }
    public required StorageBusKind BusKind { get; init; }
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }
    public required string SuggestedDevCacheRoot { get; init; }
}

public sealed class DevRelocationOpportunity
{
    public required long CurrentSystemDriveCacheBytes { get; init; }
    public required IReadOnlyList<string> DetectedCacheRoots { get; init; }
    public required IReadOnlyList<InternalDriveCandidate> EligibleInternalDrives { get; init; }
    public required IReadOnlyList<string> ActiveBlockingProcesses { get; init; }
    public bool IsAvailable => EligibleInternalDrives.Count > 0 && DetectedCacheRoots.Count > 0;
}

public sealed class DevRelocationResult
{
    public required bool Succeeded { get; init; }
    public required string TargetDevCacheRoot { get; init; }
    public required long BytesClearedFromSystemDrive { get; init; }
    public required IReadOnlyDictionary<string, string> AppliedEnvironmentVariables { get; init; }
    public required IReadOnlyList<string> BlockingProcesses { get; init; }
    public required string Details { get; init; }
}

public sealed class HibernationDisableResult
{
    public required bool Succeeded { get; init; }
    public required long EstimatedBytesFreed { get; init; }
    public required DriveSpaceSnapshot UpdatedDriveSpace { get; init; }
    public required string Details { get; init; }
}

public sealed class RecycleBinDetailsSnapshot
{
    public required long TotalSizeBytes { get; init; }
    public required long TotalItemCount { get; init; }
    public required long AgedSizeBytes { get; init; }
    public required long AgedItemCount { get; init; }
    public IReadOnlyList<string> RecentOriginalFileNames { get; init; } = [];
}

public sealed record PortableScanProgress(
    int CompletedCategories,
    int TotalCategories,
    string CurrentCategoryTitleKey,
    long DiscoveredBytesSoFar);

public sealed class PortableScanResult
{
    public required DateTime ScannedAtUtc { get; init; }
    public required string MachineName { get; init; }
    public required string TargetDrive { get; init; }
    public required bool IsElevated { get; init; }
    public required bool IsWindowsUpdateActive { get; init; }
    public required DriveSpaceSnapshot DriveSpace { get; init; }
    public required IReadOnlyList<PortableCategoryScanItem> Categories { get; init; }
    public required long TotalReclaimableBytes { get; init; }
    public required long SafeDefaultReclaimableBytes { get; init; }
    public IReadOnlyList<SpaceInsightItem> SpaceInsights { get; init; } = [];
    public IReadOnlyList<HealthDiagnosticItem> HealthDiagnostics { get; init; } = [];
    public DevRelocationOpportunity? DevRelocation { get; init; }
    public RecycleBinDetailsSnapshot? RecycleBinDetails { get; init; }
    public bool IsHibernationEnabled { get; init; }
    public long HibernationFileBytes { get; init; }
}

public sealed record PortableCleanProgress(
    int CompletedCategories,
    int TotalCategories,
    string CurrentCategoryTitleKey,
    long BytesFreedSoFar);

public sealed class PortableCategoryAuditEntry
{
    public required string CategoryId { get; init; }
    public required PortableCategoryCleanStatus Status { get; init; }
    public required long BytesFreed { get; init; }
    public required int DeletedCount { get; init; }
    public required int LockedSkippedCount { get; init; }
    public required int GuardrailRejectedCount { get; init; }
    public required string Details { get; init; }
}

public sealed class PortableCleanAuditReport
{
    public required int SchemaVersion { get; init; }
    public required DateTime CleanedAtUtc { get; init; }
    public required string MachineName { get; init; }
    public required string TargetDrive { get; init; }
    public required bool WasElevated { get; init; }
    public required long TotalBytesFreed { get; init; }
    public required long FreeSpaceBeforeBytes { get; init; }
    public required long FreeSpaceAfterBytes { get; init; }
    public required int TotalDeletedCount { get; init; }
    public required int TotalLockedSkippedCount { get; init; }
    public required int TotalGuardrailRejectedCount { get; init; }
    public required IReadOnlyList<PortableCategoryAuditEntry> CategoryOutcomes { get; init; }
}

public sealed class PortableCleanResult
{
    public required PortableCleanAuditReport AuditReport { get; init; }
    public required DriveSpaceSnapshot UpdatedDriveSpace { get; init; }
    public string? AuditLogPath { get; init; }
    public required bool SavedAuditToUsb { get; init; }
    public required bool IsReadOnlyFallback { get; init; }
}
