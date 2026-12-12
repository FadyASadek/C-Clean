namespace Cclean.Config;

public enum TargetEntryKind
{
    File,
    Directory
}

public enum RuleTier
{
    Safe,
    Dev
}

public sealed class RawCcleanConfig
{
    public int SchemaVersion { get; init; }
    public string TargetDrive { get; init; } = string.Empty;
    public int ScanDepth { get; init; }
    public Dictionary<string, RawMachineProfile> Machines { get; init; } = [];
    public RawMachineProfile? DefaultMachine { get; init; }
    public List<string> KnownScanRoots { get; init; } = [];
    public List<string> ActiveDevProcesses { get; init; } = [];
    public List<RawAgeDeleteRule> AgeDeleteRules { get; init; } = [];
    public List<RawToolCommandRule> ToolCommandRules { get; init; } = [];
    public List<RawReportOnlyRule> ReportOnlyRules { get; init; } = [];
}

public sealed class RawMachineProfile
{
    public string ProfileName { get; init; } = string.Empty;
    public string DevCacheRoot { get; init; } = string.Empty;
}

public sealed class RawAgeDeleteRule
{
    public string Id { get; init; } = string.Empty;
    public string Tier { get; init; } = string.Empty;
    public string Root { get; init; } = string.Empty;
    public TargetEntryKind TargetKind { get; init; }
    public string? NameRegex { get; init; }
    public string? RequiredChildFile { get; init; }
    public bool EmptyOnly { get; init; }
    public string? GlobPattern { get; init; }
    public List<string>? GlobPatterns { get; init; }
    public double MinAgeHours { get; init; }
}

public sealed class RawToolCommandRule
{
    public string Id { get; init; } = string.Empty;
    public string Tier { get; init; } = string.Empty;
    public string Executable { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public List<string> BlockedByProcesses { get; init; } = [];
    public List<string> CoveredPaths { get; init; } = [];
}

public sealed class RawReportOnlyRule
{
    public string Id { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
}

public sealed record ResolvedMachineProfile(
    string MachineName,
    string ProfileName,
    string DevCacheRoot);

public sealed class ResolvedAgeDeleteRule
{
    public required string Id { get; init; }
    public required RuleTier Tier { get; init; }
    public required string ResolvedRoot { get; init; }
    public required TargetEntryKind TargetKind { get; init; }
    public string? NameRegex { get; init; }
    public string? RequiredChildFile { get; init; }
    public bool EmptyOnly { get; init; }
    public required IReadOnlyList<string> GlobPatterns { get; init; }
    public required double MinAgeHours { get; init; }
}

public sealed class ResolvedToolCommandRule
{
    public required string Id { get; init; }
    public required RuleTier Tier { get; init; }
    public required string Executable { get; init; }
    public required string Arguments { get; init; }
    public required IReadOnlyList<string> BlockedByProcesses { get; init; }
    public required IReadOnlyList<string> ResolvedCoveredPaths { get; init; }
}

public sealed record ResolvedReportOnlyRule(
    string Id,
    string ResolvedPath,
    string Reason);

public sealed class ResolvedConfig
{
    public required int SchemaVersion { get; init; }
    public required string TargetDrive { get; init; }
    public required int ScanDepth { get; init; }
    public required ResolvedMachineProfile Machine { get; init; }
    public required string DefaultDatabasePath { get; init; }
    public required string UserProfilePath { get; init; }
    public required string LocalAppDataPath { get; init; }
    public required IReadOnlyList<string> KnownScanRoots { get; init; }
    public required IReadOnlyList<string> ActiveDevProcesses { get; init; }
    public required IReadOnlyList<ResolvedAgeDeleteRule> AgeDeleteRules { get; init; }
    public required IReadOnlyList<ResolvedToolCommandRule> ToolCommandRules { get; init; }
    public required IReadOnlyList<ResolvedReportOnlyRule> ReportOnlyRules { get; init; }
}
