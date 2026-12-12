namespace Cclean.Boundaries;

public interface IProcessInspector
{
    IReadOnlyCollection<string> GetRunningProcessNames();
}
