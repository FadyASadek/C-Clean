namespace Cclean.Boundaries;

public interface IPortableActionRunner
{
    ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout);

    ToolCommandExecutionOutcome RunCommand(
        string executable,
        string arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        RunCommand(executable, arguments, timeout);

    bool TryOpenFolder(string directoryPath);

    bool TryOpenRecycleBin() => false;
}
