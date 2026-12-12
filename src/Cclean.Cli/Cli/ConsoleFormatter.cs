using System.Text;
using Cclean.Drift;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Storage;

namespace Cclean.Cli;

public static class ConsoleFormatter
{
    public static string BuildHelpText() =>
        """
        cclean - Safe Windows disk-hygiene and drift-detection CLI

        Usage:
          cclean scan  [--wiztree-csv <path>] [--root <path>] [--depth <n>] [--db <path>] [--config <path>] [--machine <name>]
          cclean drift [--since <days|snapshot-id>] [--out <drift.md>] [--db <path>] [--config <path>] [--machine <name>]
          cclean plan  --tier safe|dev|wsl [--out <plan.json>] [--config <path>] [--machine <name>]
          cclean apply <plan.json> [--audit-out <path>] [--config <path>] [--machine <name>]
          cclean --help

        Exit codes:
          0  Success (including locked, modified, or process-blocked skips)
          1  Runtime storage or I/O failure
          2  Invalid usage, configuration, or input schema
          3  One or more planned items hard-rejected by safety guardrails
        """;

    public static string FormatScanSummary(long snapshotId, ScanOutcome outcome, string databasePath)
    {
        SnapshotMetadata meta = outcome.Metadata;
        StringBuilder summary = new();
        summary.AppendLine($"Snapshot #{snapshotId} saved to {databasePath}");
        summary.AppendLine($"  Machine: {meta.MachineName} | Source: {meta.Source} | Root: {meta.RootPath}");
        summary.AppendLine(
            $"  Totals:  {DriftAnalyzer.FormatBytes(meta.TotalBytes)} | {meta.TotalFiles:N0} files | {meta.TotalDirs:N0} dirs | {outcome.Entries.Count:N0} tracked folders");
        summary.AppendLine(
            $"  Skipped: {meta.SkippedReparseCount:N0} reparse | {meta.SkippedCloudCount:N0} cloud | {meta.InaccessibleCount:N0} inaccessible");
        return summary.ToString();
    }

    public static string FormatPlanSummary(CleanupPlan plan, string? outputPath)
    {
        long reclaimableBytes = plan.AgeDeleteItems.Sum(candidate => candidate.SizeBytes);
        StringBuilder summary = new();
        summary.AppendLine($"cclean plan ({plan.Tier.ToString().ToLowerInvariant()}) — Machine: {plan.MachineName} ({plan.ProfileName})");
        summary.AppendLine($"  Target drive: {plan.TargetDrive} | DevCacheRoot: {plan.DevCacheRoot}");

        if (plan.Tier == PlanTier.Wsl)
        {
            AppendWslPlanSummary(summary, plan);
        }
        else
        {
            AppendStandardPlanSummary(summary, plan, reclaimableBytes);
        }

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            summary.AppendLine($"  Plan written: {Path.GetFullPath(outputPath)}");
        }

        return summary.ToString();
    }

    public static string FormatAuditSummary(ApplyAuditReport report, string auditOutputPath)
    {
        StringBuilder summary = new();
        summary.AppendLine($"cclean apply complete ({report.Tier.ToString().ToLowerInvariant()}) — Machine: {report.MachineName}");
        summary.AppendLine(
            $"  Deleted: {report.DeletedCount:N0} ({DriftAnalyzer.FormatBytes(report.BytesFreed)}) | Locked: {report.LockedEntriesCount:N0} | Skipped: {report.SkippedCount:N0} | Rejected: {report.RejectedCount:N0}");
        summary.AppendLine(
            $"  Commands: {report.CommandsExecutedCount:N0} executed, {report.CommandsFailedCount:N0} failed | Report-only untouched: {report.ReportOnlySkippedCount:N0} | WSL manual untouched: {report.WslManualStepsSkippedCount:N0}");
        summary.AppendLine($"  Audit written: {Path.GetFullPath(auditOutputPath)}");
        return summary.ToString();
    }

    private static void AppendStandardPlanSummary(StringBuilder summary, CleanupPlan plan, long reclaimableBytes)
    {
        summary.AppendLine(
            $"  Age-delete candidates: {plan.AgeDeleteItems.Count:N0} ({DriftAnalyzer.FormatBytes(reclaimableBytes)})");

        if (plan.ToolCommandItems.Count > 0)
        {
            int readyCount = plan.ToolCommandItems.Count(cmd => cmd.Status == ToolCommandStatus.Ready);
            int blockedCount = plan.ToolCommandItems.Count - readyCount;
            summary.AppendLine($"  Tool commands:         {readyCount:N0} ready, {blockedCount:N0} blocked");
            foreach (ToolCommandItem command in plan.ToolCommandItems)
            {
                string blockers = command.BlockingProcesses.Count > 0
                    ? $" (blocked by: {string.Join(", ", command.BlockingProcesses)})"
                    : string.Empty;
                summary.AppendLine($"    - [{command.Status}] {command.RuleId}: {command.Executable} {command.Arguments}{blockers}");
            }
        }

        summary.AppendLine(
            $"  Report-only items:     {plan.ReportOnlyItems.Count:N0} | Skipped unsafe: {plan.SkippedCandidates.Count:N0}");
    }

    private static void AppendWslPlanSummary(StringBuilder summary, CleanupPlan plan)
    {
        summary.AppendLine($"  Manual-gated WSL steps: {plan.WslManualSteps.Count:N0} (no automated deletions or shutdowns)");
        foreach (WslManualStep manualStep in plan.WslManualSteps)
        {
            summary.AppendLine($"  - [{manualStep.Mode}] {manualStep.Title}");
            summary.AppendLine($"    {manualStep.Guidance}");
            foreach (string warning in manualStep.Warnings)
            {
                summary.AppendLine($"    WARNING: {warning}");
            }
        }
    }
}
