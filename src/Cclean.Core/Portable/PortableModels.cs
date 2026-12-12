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
    RecycleBin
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
