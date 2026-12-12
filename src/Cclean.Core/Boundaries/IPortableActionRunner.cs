namespace Cclean.Boundaries;

public interface IPortableActionRunner
{
    ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout);

    bool TryOpenFolder(string directoryPath);
}
