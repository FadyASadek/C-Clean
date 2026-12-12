using Cclean.Config;
using Cclean.Planning;

namespace Cclean.Execution;

public enum AuditActionStatus
{
    Deleted,
    Executed,
    SkippedNotFound,
    SkippedLocked,
    SkippedModified,
    SkippedBlockedInPlan,
    SkippedBlockedByProcess,
    RejectedByGuardrail,
    RejectedTamperedCommand,
    CommandFailed
}

public sealed class AgeDeleteAuditOutcome
{
    public required string RuleId { get; init; }
    public required string Path { get; init; }
    public required TargetEntryKind EntryKind { get; init; }
    public required AuditActionStatus Status { get; init; }
    public required long BytesFreed { get; init; }
    public required int LockedEntriesCount { get; init; }
    public required string Details { get; init; }
}

public sealed class ToolCommandAuditOutcome
{
    public required string RuleId { get; init; }
    public required string Executable { get; init; }
    public required string Arguments { get; init; }
    public required AuditActionStatus Status { get; init; }
    public int? ExitCode { get; init; }
    public required string Details { get; init; }
}

public sealed class ApplyAuditReport
{
    public required int SchemaVersion { get; init; }
    public required DateTime AppliedAtUtc { get; init; }
    public required string PlanPath { get; init; }
    public required string MachineName { get; init; }
    public required PlanTier Tier { get; init; }
    public required bool HasHardRejections { get; init; }
    public required int DeletedCount { get; init; }
    public required long BytesFreed { get; init; }
    public required int LockedEntriesCount { get; init; }
    public required int SkippedCount { get; init; }
    public required int RejectedCount { get; init; }
    public required int CommandsExecutedCount { get; init; }
    public required int CommandsFailedCount { get; init; }
    public required int ReportOnlySkippedCount { get; init; }
    public required int WslManualStepsSkippedCount { get; init; }
    public required IReadOnlyList<AgeDeleteAuditOutcome> AgeDeleteOutcomes { get; init; }
    public required IReadOnlyList<ToolCommandAuditOutcome> ToolCommandOutcomes { get; init; }
}
