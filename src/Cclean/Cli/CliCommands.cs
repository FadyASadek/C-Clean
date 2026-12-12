using Cclean.Planning;

namespace Cclean.Cli;

public abstract record CliCommand;

public sealed record HelpCommand : CliCommand;

public sealed record ScanCommand(
    string? WizTreeCsvPath,
    string? RootPath,
    int? MaxDepth,
    string? DatabasePath,
    string? ConfigPath,
    string? MachineName) : CliCommand;

public sealed record DriftCommand(
    string? SinceExpression,
    string? OutputPath,
    string? DatabasePath,
    string? ConfigPath,
    string? MachineName) : CliCommand;

public sealed record PlanCommand(
    PlanTier Tier,
    string? OutputPath,
    string? ConfigPath,
    string? MachineName) : CliCommand;

public sealed record ApplyCommand(
    string PlanPath,
    string? AuditOutputPath,
    string? ConfigPath,
    string? MachineName) : CliCommand;

public sealed record CliParseOutcome(
    CliCommand? Command,
    string? ErrorMessage)
{
    public bool IsSuccess => Command is not null && ErrorMessage is null;
}
