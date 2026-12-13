using System.ComponentModel;
using System.Diagnostics;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsPortableActionRunner : IPortableActionRunner
{
    private const int MinimumTimeoutMilliseconds = 100;
    private const int PostTerminateWaitMilliseconds = 1000;
    private const string RecycleBinShellTarget = "shell:RecycleBinFolder";
    private static readonly string[] WindowsExecutableExtensions = [".exe", ".cmd", ".bat"];

    public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout) =>
        RunCommand(executable, arguments, timeout, CancellationToken.None);

    public ToolCommandExecutionOutcome RunCommand(
        string executable,
        string arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(executable) || executable.Contains('\0'))
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, "Executable path cannot be empty.");
        }

        int timeoutMilliseconds = ClampTimeoutMilliseconds(timeout);
        ProcessStartInfo startSpec = CreateCommandStartInfo(executable.Trim(), arguments);
        return LaunchAndWaitForCommand(startSpec, timeoutMilliseconds, cancellationToken);
    }

    public bool TryOpenFolder(string directoryPath)
    {
        if (!TryNormalizeLocalExplorerTarget(directoryPath, out string normalizedPath)
            || !TryBuildExplorerArguments(normalizedPath, out string explorerArguments))
        {
            return false;
        }

        return TryLaunchExplorer(explorerArguments);
    }

    public bool TryOpenRecycleBin() => TryLaunchExplorer(RecycleBinShellTarget);

    private static bool TryLaunchExplorer(string explorerArguments)
    {
        ProcessStartInfo startSpec = new()
        {
            FileName = "explorer.exe",
            Arguments = explorerArguments,
            UseShellExecute = true
        };

        try
        {
            using Process? launched = Process.Start(startSpec);
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            return false;
        }
    }

    private static ProcessStartInfo CreateCommandStartInfo(string executable, string arguments) =>
        new()
        {
            FileName = ResolveExecutableOnPath(executable),
            Arguments = arguments ?? string.Empty,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

    private static ToolCommandExecutionOutcome LaunchAndWaitForCommand(
        ProcessStartInfo startSpec,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        try
        {
            using Process? childProcess = Process.Start(startSpec);
            if (childProcess is null)
            {
                return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, "Failed to launch process.");
            }

            return WaitForProcessCompletion(childProcess, timeoutMilliseconds, cancellationToken);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, exception.Message);
        }
    }

    private static ToolCommandExecutionOutcome WaitForProcessCompletion(
        Process childProcess,
        int timeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        Task<string> stdoutTask = childProcess.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = childProcess.StandardError.ReadToEndAsync();

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeoutMilliseconds);

        try
        {
            childProcess.WaitForExitAsync(linkedCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            TerminateSpawnedChildTree(childProcess);
            ObserveAbandonedStreamTask(stdoutTask);
            ObserveAbandonedStreamTask(stderrTask);

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return new ToolCommandExecutionOutcome(
                -1,
                string.Empty,
                string.Empty,
                FailedToStart: false,
                ErrorMessage: $"Command timed out after {timeoutMilliseconds} ms.");
        }

        string standardOutput = stdoutTask.GetAwaiter().GetResult();
        string standardError = stderrTask.GetAwaiter().GetResult();
        return new ToolCommandExecutionOutcome(childProcess.ExitCode, standardOutput, standardError, false, null);
    }

    private static void ObserveAbandonedStreamTask(Task<string> streamTask) =>
        _ = streamTask.ContinueWith(
            static faultedTask => _ = faultedTask.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static void TerminateSpawnedChildTree(Process childProcess)
    {
        try
        {
            if (!childProcess.HasExited)
            {
                childProcess.Kill(entireProcessTree: true);
                childProcess.WaitForExit(PostTerminateWaitMilliseconds);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }

    private static int ClampTimeoutMilliseconds(TimeSpan timeout)
    {
        double totalMilliseconds = timeout.TotalMilliseconds;
        if (double.IsNaN(totalMilliseconds) || totalMilliseconds < MinimumTimeoutMilliseconds)
        {
            return MinimumTimeoutMilliseconds;
        }

        return totalMilliseconds >= int.MaxValue ? int.MaxValue : (int)totalMilliseconds;
    }

    private static string ResolveExecutableOnPath(string executable)
    {
        if (Path.IsPathRooted(executable) || Path.HasExtension(executable))
        {
            return executable;
        }

        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
        {
            return executable;
        }

        foreach (string searchDirectory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string? candidate = FindExecutableInDirectory(searchDirectory.Trim().Trim('"'), executable);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return executable;
    }

    private static string? FindExecutableInDirectory(string directory, string executable)
    {
        if (!Path.IsPathRooted(directory))
        {
            return null;
        }

        foreach (string extension in WindowsExecutableExtensions)
        {
            string candidatePath = Path.Combine(directory, executable + extension);
            if (File.Exists(candidatePath))
            {
                return candidatePath;
            }
        }

        return null;
    }

    private static bool TryNormalizeLocalExplorerTarget(string directoryPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(directoryPath)
            || ContainsForbiddenExplorerCharacters(directoryPath))
        {
            return false;
        }

        string trimmed = directoryPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || !PathNormalization.HasValidDriveRootPrefix(trimmed)
            || ContainsRelativeTraversalSegment(trimmed))
        {
            return false;
        }

        normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(trimmed);
        return true;
    }

    private static bool ContainsForbiddenExplorerCharacters(string value)
    {
        foreach (char character in value)
        {
            if (character == '\0' || character == '"' || char.IsControl(character))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsRelativeTraversalSegment(string path)
    {
        foreach (string segment in path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryBuildExplorerArguments(string normalizedPath, out string explorerArguments)
    {
        if (PathNormalization.IsDriveRoot(normalizedPath) && Directory.Exists(normalizedPath))
        {
            explorerArguments = normalizedPath;
            return true;
        }

        if (Directory.Exists(normalizedPath))
        {
            explorerArguments = $"\"{normalizedPath}\"";
            return true;
        }

        if (File.Exists(normalizedPath))
        {
            explorerArguments = $"/select,\"{normalizedPath}\"";
            return true;
        }

        explorerArguments = string.Empty;
        return false;
    }
}
