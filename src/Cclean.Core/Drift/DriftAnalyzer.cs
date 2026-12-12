using System.Globalization;
using System.Text;
using Cclean.Config;
using Cclean.Safety;
using Cclean.Storage;

namespace Cclean.Drift;

public sealed class DriftAnalyzer
{
    private const int TopUncoveredLimit = 5;
    private const int TopCoveredLimit = 8;

    public DriftReport Analyze(SnapshotStore store, ResolvedConfig config, string? sinceExpression = null)
    {
        IReadOnlyList<SnapshotRecord> snapshots = store.ListSnapshotsDescending();
        if (snapshots.Count == 0)
        {
            throw new InvalidOperationException("No snapshots found in database. Run 'cclean scan' first.");
        }

        SnapshotRecord latest = snapshots[0];
        List<SnapshotRecord> scopeSnapshots = snapshots
            .Where(snapshot =>
                string.Equals(snapshot.MachineName, latest.MachineName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(snapshot.RootPath, latest.RootPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        SnapshotRecord? baseline = SelectBaselineSnapshot(scopeSnapshots, sinceExpression);
        IReadOnlyList<FolderStatRecord> latestEntries = store.GetFolderEntries(latest.Id);

        if (baseline is null)
        {
            return BuildSingleSnapshotReport(latest, latestEntries, config);
        }

        IReadOnlyList<FolderStatRecord> baselineEntries = store.GetFolderEntries(baseline.Id);
        SnapshotComparisonPair comparison = new(latest, baseline, latestEntries, baselineEntries);
        return BuildComparativeReport(comparison, config);
    }

    public static SnapshotRecord? SelectBaselineSnapshot(
        IReadOnlyList<SnapshotRecord> snapshotsDescending,
        string? sinceExpression)
    {
        SnapshotRecord latest = snapshotsDescending[0];
        if (string.IsNullOrWhiteSpace(sinceExpression))
        {
            return snapshotsDescending.Count > 1 ? snapshotsDescending[1] : null;
        }

        string trimmed = sinceExpression.Trim();
        if (TryParseExplicitSnapshotId(trimmed, out long explicitId))
        {
            return FindRequiredBaselineById(snapshotsDescending, explicitId, latest.Id);
        }

        if (TryParseDaysLookback(trimmed, out int lookbackDays))
        {
            return FindBaselineByDays(snapshotsDescending, lookbackDays);
        }

        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long bareNumber) && bareNumber > 0)
        {
            SnapshotRecord? byId = snapshotsDescending.FirstOrDefault(
                snapshot => snapshot.Id == bareNumber && snapshot.Id != latest.Id);

            return byId ?? FindBaselineByDays(snapshotsDescending, (int)Math.Min(bareNumber, 36500));
        }

        throw new ArgumentException(
            $"Invalid --since selector '{sinceExpression}'. Expected '<days>d', 'id:<n>', '#<n>', or positive integer.");
    }

    public static IReadOnlyList<FolderDeltaEntry> SuppressPassThroughParents(
        IReadOnlyList<FolderDeltaEntry> positiveGrowthEntries,
        Func<FolderDeltaEntry, long> metricSelector)
    {
        List<FolderDeltaEntry> retained = [];

        foreach (FolderDeltaEntry candidate in positiveGrowthEntries)
        {
            long parentMetric = metricSelector(candidate);
            if (parentMetric <= 0)
            {
                continue;
            }

            bool explainedBySingleDescendant = false;
            foreach (FolderDeltaEntry other in positiveGrowthEntries)
            {
                if (!PathNormalization.IsStrictDescendantOf(other.Path, candidate.Path))
                {
                    continue;
                }

                long childMetric = metricSelector(other);
                if (childMetric > 0 && (decimal)childMetric * 10m >= (decimal)parentMetric * 9m)
                {
                    explainedBySingleDescendant = true;
                    break;
                }
            }

            if (!explainedBySingleDescendant)
            {
                retained.Add(candidate);
            }
        }

        return retained;
    }

    public static string? ClassifyRuleCoverage(string folderPath, ResolvedConfig config)
    {
        foreach (ResolvedAgeDeleteRule deleteRule in config.AgeDeleteRules)
        {
            if (PathNormalization.HasValidDriveRootPrefix(deleteRule.ResolvedRoot)
                && PathNormalization.IsEqualOrDescendantOf(folderPath, deleteRule.ResolvedRoot))
            {
                return $"age-delete:{deleteRule.Id}";
            }
        }

        foreach (ResolvedToolCommandRule commandRule in config.ToolCommandRules)
        {
            foreach (string coveredPath in commandRule.ResolvedCoveredPaths)
            {
                if (PathNormalization.HasValidDriveRootPrefix(coveredPath)
                    && PathNormalization.IsEqualOrDescendantOf(folderPath, coveredPath))
                {
                    return $"tool:{commandRule.Id}";
                }
            }
        }

        foreach (ResolvedReportOnlyRule reportRule in config.ReportOnlyRules)
        {
            if (PathNormalization.HasValidDriveRootPrefix(reportRule.ResolvedPath)
                && PathNormalization.IsEqualOrDescendantOf(folderPath, reportRule.ResolvedPath))
            {
                return $"report-only:{reportRule.Id}";
            }
        }

        return null;
    }

    public string FormatMarkdown(DriftReport report)
    {
        StringBuilder markdown = new();
        markdown.AppendLine("# cclean Drift Report");

        if (report.IsSingleSnapshotSummary)
        {
            AppendSingleSnapshotMarkdown(markdown, report);
            return markdown.ToString();
        }

        AppendComparativeMarkdown(markdown, report);
        return markdown.ToString();
    }

    private static bool TryParseExplicitSnapshotId(string expression, out long snapshotId)
    {
        string? numberPart = null;
        if (expression.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
        {
            numberPart = expression[3..];
        }
        else if (expression.StartsWith('#'))
        {
            numberPart = expression[1..];
        }

        return long.TryParse(numberPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out snapshotId)
            && snapshotId > 0;
    }

    private static bool TryParseDaysLookback(string expression, out int days)
    {
        if (!expression.EndsWith('d') && !expression.EndsWith('D'))
        {
            days = 0;
            return false;
        }

        return int.TryParse(expression[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out days)
            && days > 0;
    }

    private static SnapshotRecord FindRequiredBaselineById(
        IReadOnlyList<SnapshotRecord> snapshotsDescending,
        long targetId,
        long latestId)
    {
        if (targetId == latestId)
        {
            throw new ArgumentException($"Baseline snapshot #{targetId} is the same as the latest snapshot.");
        }

        SnapshotRecord? found = snapshotsDescending.FirstOrDefault(snapshot => snapshot.Id == targetId);
        return found ?? throw new ArgumentException($"Snapshot #{targetId} was not found.");
    }

    private static SnapshotRecord? FindBaselineByDays(IReadOnlyList<SnapshotRecord> snapshotsDescending, int days)
    {
        if (snapshotsDescending.Count <= 1)
        {
            return null;
        }

        int clampedDays = Math.Clamp(days, 1, 36500);
        SnapshotRecord latest = snapshotsDescending[0];
        DateTime cutoffUtc = latest.CapturedAtUtc.AddDays(-clampedDays);

        List<SnapshotRecord> candidatesByTime = snapshotsDescending
            .Skip(1)
            .OrderByDescending(snapshot => snapshot.CapturedAtUtc)
            .ThenByDescending(snapshot => snapshot.Id)
            .ToList();

        foreach (SnapshotRecord candidate in candidatesByTime)
        {
            if (candidate.CapturedAtUtc <= cutoffUtc)
            {
                return candidate;
            }
        }

        return candidatesByTime[^1];
    }

    private static DriftReport BuildSingleSnapshotReport(
        SnapshotRecord latest,
        IReadOnlyList<FolderStatRecord> latestEntries,
        ResolvedConfig config)
    {
        List<FolderDeltaEntry> nonRootEntries = latestEntries
            .Where(entry => entry.Depth > 0)
            .Select(entry => new FolderDeltaEntry
            {
                Path = entry.Path,
                Depth = entry.Depth,
                BaselineBytes = 0,
                LatestBytes = entry.SizeBytes,
                DeltaBytes = entry.SizeBytes,
                BaselineFiles = 0,
                LatestFiles = entry.FileCount,
                DeltaFiles = entry.FileCount,
                BaselineDirs = 0,
                LatestDirs = entry.DirCount,
                DeltaDirs = entry.DirCount,
                MatchedRuleLabel = ClassifyRuleCoverage(entry.Path, config)
            })
            .ToList();

        IReadOnlyList<FolderDeltaEntry> deduplicated = SuppressPassThroughParents(nonRootEntries, entry => entry.LatestBytes);

        return new DriftReport
        {
            LatestSnapshot = latest,
            BaselineSnapshot = null,
            TotalDeltaBytes = 0,
            TotalDeltaFiles = 0,
            TotalDeltaDirs = 0,
            UncoveredByBytes = [],
            UncoveredByCount = [],
            CoveredDeltas = [],
            SingleSnapshotUncovered = deduplicated
                .Where(entry => !entry.IsCovered)
                .OrderByDescending(entry => entry.LatestBytes)
                .Take(TopUncoveredLimit)
                .ToList(),
            SingleSnapshotCovered = deduplicated
                .Where(entry => entry.IsCovered)
                .OrderByDescending(entry => entry.LatestBytes)
                .Take(TopCoveredLimit)
                .ToList()
        };
    }

    private static DriftReport BuildComparativeReport(
        SnapshotComparisonPair comparison,
        ResolvedConfig config)
    {
        List<FolderDeltaEntry> changedFolders = ComputeFolderDeltas(comparison, config);

        List<FolderDeltaEntry> positiveByBytes = changedFolders.Where(entry => entry.DeltaBytes > 0).ToList();
        List<FolderDeltaEntry> positiveByCount = changedFolders.Where(entry => entry.DeltaEntryCount > 0).ToList();

        IReadOnlyList<FolderDeltaEntry> dedupedBytes = SuppressPassThroughParents(positiveByBytes, entry => entry.DeltaBytes);
        IReadOnlyList<FolderDeltaEntry> dedupedCounts = SuppressPassThroughParents(positiveByCount, entry => entry.DeltaEntryCount);

        return new DriftReport
        {
            LatestSnapshot = comparison.Latest,
            BaselineSnapshot = comparison.Baseline,
            TotalDeltaBytes = comparison.Latest.TotalBytes - comparison.Baseline.TotalBytes,
            TotalDeltaFiles = comparison.Latest.TotalFiles - comparison.Baseline.TotalFiles,
            TotalDeltaDirs = comparison.Latest.TotalDirs - comparison.Baseline.TotalDirs,
            UncoveredByBytes = dedupedBytes
                .Where(entry => !entry.IsCovered)
                .OrderByDescending(entry => entry.DeltaBytes)
                .Take(TopUncoveredLimit)
                .ToList(),
            UncoveredByCount = dedupedCounts
                .Where(entry => !entry.IsCovered)
                .OrderByDescending(entry => entry.DeltaEntryCount)
                .ThenByDescending(entry => entry.DeltaBytes)
                .Take(TopUncoveredLimit)
                .ToList(),
            CoveredDeltas = MergeTopCoveredEntries(dedupedBytes, dedupedCounts),
            SingleSnapshotUncovered = [],
            SingleSnapshotCovered = []
        };
    }

    private static List<FolderDeltaEntry> ComputeFolderDeltas(
        SnapshotComparisonPair comparison,
        ResolvedConfig config)
    {
        Dictionary<string, FolderStatRecord> latestMap = BuildFolderStatLookup(comparison.LatestEntries);
        Dictionary<string, FolderStatRecord> baselineMap = BuildFolderStatLookup(comparison.BaselineEntries);

        HashSet<string> allPaths = new(latestMap.Keys, StringComparer.OrdinalIgnoreCase);
        allPaths.UnionWith(baselineMap.Keys);

        List<FolderDeltaEntry> deltas = [];
        foreach (string folderPath in allPaths)
        {
            latestMap.TryGetValue(folderPath, out FolderStatRecord? latestStat);
            baselineMap.TryGetValue(folderPath, out FolderStatRecord? baselineStat);

            FolderDeltaEntry? deltaEntry = TryBuildChangedFolderDelta(folderPath, latestStat, baselineStat, config);
            if (deltaEntry is not null)
            {
                deltas.Add(deltaEntry);
            }
        }

        return deltas;
    }

    private static Dictionary<string, FolderStatRecord> BuildFolderStatLookup(IReadOnlyList<FolderStatRecord> entries)
    {
        Dictionary<string, FolderStatRecord> lookup = new(StringComparer.OrdinalIgnoreCase);
        foreach (FolderStatRecord entry in entries)
        {
            if (lookup.TryGetValue(entry.Path, out FolderStatRecord? existing))
            {
                lookup[entry.Path] = existing with
                {
                    SizeBytes = existing.SizeBytes + entry.SizeBytes,
                    FileCount = existing.FileCount + entry.FileCount,
                    DirCount = existing.DirCount + entry.DirCount
                };
            }
            else
            {
                lookup[entry.Path] = entry;
            }
        }

        return lookup;
    }

    private static FolderDeltaEntry? TryBuildChangedFolderDelta(
        string folderPath,
        FolderStatRecord? latestStat,
        FolderStatRecord? baselineStat,
        ResolvedConfig config)
    {
        int depth = latestStat?.Depth ?? baselineStat!.Depth;
        if (depth == 0)
        {
            return null;
        }

        long latestBytes = latestStat?.SizeBytes ?? 0;
        long baselineBytes = baselineStat?.SizeBytes ?? 0;
        long latestFiles = latestStat?.FileCount ?? 0;
        long baselineFiles = baselineStat?.FileCount ?? 0;
        long latestDirs = latestStat?.DirCount ?? 0;
        long baselineDirs = baselineStat?.DirCount ?? 0;

        long deltaBytes = latestBytes - baselineBytes;
        long deltaFiles = latestFiles - baselineFiles;
        long deltaDirs = latestDirs - baselineDirs;

        if (deltaBytes == 0 && deltaFiles == 0 && deltaDirs == 0)
        {
            return null;
        }

        return new FolderDeltaEntry
        {
            Path = latestStat?.Path ?? baselineStat!.Path,
            Depth = depth,
            BaselineBytes = baselineBytes,
            LatestBytes = latestBytes,
            DeltaBytes = deltaBytes,
            BaselineFiles = baselineFiles,
            LatestFiles = latestFiles,
            DeltaFiles = deltaFiles,
            BaselineDirs = baselineDirs,
            LatestDirs = latestDirs,
            DeltaDirs = deltaDirs,
            MatchedRuleLabel = ClassifyRuleCoverage(folderPath, config)
        };
    }

    private static List<FolderDeltaEntry> MergeTopCoveredEntries(
        IReadOnlyList<FolderDeltaEntry> dedupedBytes,
        IReadOnlyList<FolderDeltaEntry> dedupedCounts)
    {
        int perAxisQuota = TopCoveredLimit / 2;
        Dictionary<string, FolderDeltaEntry> merged = new(StringComparer.OrdinalIgnoreCase);

        foreach (FolderDeltaEntry entry in dedupedBytes
            .Where(entry => entry.IsCovered)
            .OrderByDescending(entry => entry.DeltaBytes)
            .Take(perAxisQuota))
        {
            merged[entry.Path] = entry;
        }

        foreach (FolderDeltaEntry entry in dedupedCounts
            .Where(entry => entry.IsCovered)
            .OrderByDescending(entry => entry.DeltaEntryCount)
            .Take(perAxisQuota))
        {
            merged.TryAdd(entry.Path, entry);
        }

        foreach (FolderDeltaEntry entry in dedupedBytes
            .Where(entry => entry.IsCovered)
            .OrderByDescending(entry => entry.DeltaBytes))
        {
            if (merged.Count >= TopCoveredLimit)
            {
                break;
            }

            merged.TryAdd(entry.Path, entry);
        }

        return merged.Values
            .OrderByDescending(entry => entry.DeltaBytes)
            .ThenByDescending(entry => entry.DeltaEntryCount)
            .ToList();
    }

    private static void AppendSingleSnapshotMarkdown(StringBuilder markdown, DriftReport report)
    {
        SnapshotRecord latest = report.LatestSnapshot;
        markdown.AppendLine($"- **Machine:** {latest.MachineName} | **Root:** `{latest.RootPath}`");
        markdown.AppendLine($"- **Baseline Snapshot:** #{latest.Id} ({latest.CapturedAtUtc:yyyy-MM-dd HH:mm} UTC, `{latest.Source}`) — only 1 snapshot recorded.");
        markdown.AppendLine($"- **Totals:** {FormatBytes(latest.TotalBytes)} | {latest.TotalFiles:N0} files | {latest.TotalDirs:N0} dirs");
        markdown.AppendLine();
        markdown.AppendLine("## Uncovered Folders (Largest)");
        AppendUncoveredSnapshotRows(markdown, report.SingleSnapshotUncovered);
        markdown.AppendLine();
        markdown.AppendLine("## Covered by Rules (Largest)");
        AppendCoveredSnapshotRows(markdown, report.SingleSnapshotCovered);
    }

    private static void AppendComparativeMarkdown(StringBuilder markdown, DriftReport report)
    {
        SnapshotRecord baseline = report.BaselineSnapshot!;
        SnapshotRecord latest = report.LatestSnapshot;

        markdown.AppendLine($"- **Machine:** {latest.MachineName} | **Root:** `{latest.RootPath}`");
        markdown.AppendLine($"- **Window:** #{baseline.Id} ({baseline.CapturedAtUtc:yyyy-MM-dd HH:mm} UTC) -> #{latest.Id} ({latest.CapturedAtUtc:yyyy-MM-dd HH:mm} UTC)");
        markdown.AppendLine($"- **Net Delta:** {FormatSignedBytes(report.TotalDeltaBytes)} | {FormatSignedCount(report.TotalDeltaFiles)} files | {FormatSignedCount(report.TotalDeltaDirs)} dirs");
        markdown.AppendLine();
        markdown.AppendLine("## Uncovered / Unknown Growth (Bytes)");
        AppendUncoveredDeltaRows(markdown, report.UncoveredByBytes);
        markdown.AppendLine();
        markdown.AppendLine("## Uncovered / Unknown Growth (Files + Dirs)");
        AppendUncoveredDeltaRows(markdown, report.UncoveredByCount);
        markdown.AppendLine();
        markdown.AppendLine("## Covered by Rules");
        AppendCoveredDeltaRows(markdown, report.CoveredDeltas);
    }

    private static void AppendUncoveredSnapshotRows(StringBuilder markdown, IReadOnlyList<FolderDeltaEntry> entries) =>
        AppendFormattedRows(markdown, entries, FormatUncoveredSnapshotLine);

    private static void AppendCoveredSnapshotRows(StringBuilder markdown, IReadOnlyList<FolderDeltaEntry> entries) =>
        AppendFormattedRows(markdown, entries, FormatCoveredSnapshotLine);

    private static void AppendUncoveredDeltaRows(StringBuilder markdown, IReadOnlyList<FolderDeltaEntry> entries) =>
        AppendFormattedRows(markdown, entries, FormatUncoveredDeltaLine);

    private static void AppendCoveredDeltaRows(StringBuilder markdown, IReadOnlyList<FolderDeltaEntry> entries) =>
        AppendFormattedRows(markdown, entries, FormatCoveredDeltaLine);

    private static void AppendFormattedRows(
        StringBuilder markdown,
        IReadOnlyList<FolderDeltaEntry> entries,
        Func<FolderDeltaEntry, string> lineFormatter)
    {
        if (entries.Count == 0)
        {
            markdown.AppendLine("_None._");
            return;
        }

        foreach (FolderDeltaEntry entry in entries)
        {
            markdown.AppendLine(lineFormatter(entry));
        }
    }

    private static string FormatUncoveredSnapshotLine(FolderDeltaEntry entry) =>
        $"- `{entry.Path}`: {FormatBytes(entry.LatestBytes)} ({entry.LatestFiles:N0} files, {entry.LatestDirs:N0} dirs)";

    private static string FormatCoveredSnapshotLine(FolderDeltaEntry entry) =>
        $"- `{entry.Path}` [{entry.MatchedRuleLabel}]: {FormatBytes(entry.LatestBytes)} ({entry.LatestFiles:N0} files, {entry.LatestDirs:N0} dirs)";

    private static string FormatUncoveredDeltaLine(FolderDeltaEntry entry) =>
        $"- `{entry.Path}`: {FormatSignedBytes(entry.DeltaBytes)} ({FormatSignedCount(entry.DeltaFiles)} files, {FormatSignedCount(entry.DeltaDirs)} dirs)";

    private static string FormatCoveredDeltaLine(FolderDeltaEntry entry) =>
        $"- `{entry.Path}` [{entry.MatchedRuleLabel}]: {FormatSignedBytes(entry.DeltaBytes)} ({FormatSignedCount(entry.DeltaFiles)} files, {FormatSignedCount(entry.DeltaDirs)} dirs)";

    private sealed record SnapshotComparisonPair(
        SnapshotRecord Latest,
        SnapshotRecord Baseline,
        IReadOnlyList<FolderStatRecord> LatestEntries,
        IReadOnlyList<FolderStatRecord> BaselineEntries);

    public static string FormatBytes(long byteCount)
    {
        double magnitude = Math.Abs((double)byteCount);
        string sign = byteCount < 0 ? "-" : string.Empty;

        if (magnitude >= 1_073_741_824d)
        {
            return $"{sign}{magnitude / 1_073_741_824d:F2} GB";
        }

        if (magnitude >= 1_048_576d)
        {
            return $"{sign}{magnitude / 1_048_576d:F2} MB";
        }

        if (magnitude >= 1_024d)
        {
            return $"{sign}{magnitude / 1_024d:F1} KB";
        }

        return $"{sign}{magnitude:F0} B";
    }

    private static string FormatSignedBytes(long deltaBytes) =>
        deltaBytes > 0 ? $"+{FormatBytes(deltaBytes)}" : FormatBytes(deltaBytes);

    private static string FormatSignedCount(long deltaCount) =>
        deltaCount > 0 ? $"+{deltaCount:N0}" : $"{deltaCount:N0}";
}
