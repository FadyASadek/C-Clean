using Cclean.Boundaries;

namespace Cclean.Tests.TestSupport;

public sealed class StubProcessInspector : IProcessInspector
{
    private readonly IReadOnlyCollection<string> _runningProcesses;

    public StubProcessInspector(params string[] runningProcessNames)
    {
        _runningProcesses = runningProcessNames;
    }

    public IReadOnlyCollection<string> GetRunningProcessNames() => _runningProcesses;
}
