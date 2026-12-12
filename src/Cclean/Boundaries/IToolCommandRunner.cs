namespace Cclean.Boundaries;

public sealed record ToolCommandExecutionOutcome(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool FailedToStart,
    string? ErrorMessage);

public interface IToolCommandRunner
{
    ToolCommandExecutionOutcome RunCommand(string executable, string arguments);
}
