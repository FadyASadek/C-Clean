using System.Collections.Concurrent;
using Cclean.Boundaries;

namespace Cclean.Tests.TestSupport;

public sealed record RecordedToolCommand(string Executable, string Arguments);

public sealed class StubToolCommandRunner : IToolCommandRunner
{
    private readonly Func<string, string, ToolCommandExecutionOutcome> _handler;
    private readonly ConcurrentQueue<RecordedToolCommand> _invocations = new();

    public StubToolCommandRunner(Func<string, string, ToolCommandExecutionOutcome>? handler = null)
    {
        _handler = handler ?? ((_, _) => new ToolCommandExecutionOutcome(
            ExitCode: 0,
            StandardOutput: "ok",
            StandardError: string.Empty,
            FailedToStart: false,
            ErrorMessage: null));
    }

    public IReadOnlyList<RecordedToolCommand> Invocations => _invocations.ToArray();

    public ToolCommandExecutionOutcome RunCommand(string executable, string arguments)
    {
        _invocations.Enqueue(new RecordedToolCommand(executable, arguments));
        return _handler(executable, arguments);
    }
}
