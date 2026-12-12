namespace Cclean.Boundaries;

public interface IProcessExecutableInspector
{
    IReadOnlyList<string> GetRunningProcessExecutablePaths();
}
