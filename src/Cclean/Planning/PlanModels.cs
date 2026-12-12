using Cclean.Config;

namespace Cclean.Planning;

public enum PlanTier
{
    Safe,
    Dev,
    Wsl
}

public enum ToolCommandStatus
{
    Ready,
    Blocked
}

public sealed class CleanupPlan
{
    public required int SchemaVersion { get; init; }
    public required DateTime GeneratedAtUtc { get; init; }
    public required string MachineName { get; init; }
    public required string ProfileName { get; init; }
    public required string DevCacheRoot { get; init; }
    public required string TargetDrive { get; init; }
    public required PlanTier Tier { get; init; }
    public required IReadOnlyList<AgeDeleteItem> AgeDeleteItems { get; init; }
    public required IReadOnlyList<ToolCommandItem> ToolCommandItems { get; init; }
    public required IReadOnlyList<ReportOnlyItem> ReportOnlyItems { get; init; }
    public required IReadOnlyList<WslManualStep> WslManualSteps { get; init; }
    public required IReadOnlyList<SkippedCandidateItem> SkippedCandidates { get; init; }
}

public sealed class AgeDeleteItem
{
    public required string RuleId { get; init; }
    public required string Path { get; init; }
    public required TargetEntryKind EntryKind { get; init; }
    public required long SizeBytes { get; init; }
    public required int FileCount { get; init; }
    public required DateTime LastWriteTimeUtc { get; init; }
    public required DateTime MaxDescendantWriteTimeUtc { get; init; }
    public required int NestedReparsePointsVerified { get; init; }
}

public sealed class ToolCommandItem
{
    public required string RuleId { get; init; }
    public required string Executable { get; init; }
    public required string Arguments { get; init; }
    public required ToolCommandStatus Status { get; init; }
    public required IReadOnlyList<string> BlockingProcesses { get; init; }
    public required IReadOnlyList<string> CoveredPaths { get; init; }
}

public sealed class ReportOnlyItem
{
    public required string RuleId { get; init; }
    public required string Path { get; init; }
    public required string Reason { get; init; }
    public required bool Exists { get; init; }
}

public sealed class WslManualStep
{
    public required string StepId { get; init; }
    public required string Mode { get; init; }
    public required string Title { get; init; }
    public required string Guidance { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public long? EstimatedBytes { get; init; }
    public string? SuggestedCommand { get; init; }
}

public sealed class SkippedCandidateItem
{
    public required string RuleId { get; init; }
    public required string Path { get; init; }
    public required string ReasonCode { get; init; }
    public required string Details { get; init; }
}
