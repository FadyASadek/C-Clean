using System.ComponentModel;
using System.Diagnostics;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsPortableActionRunner : IPortableActionRunner
{
    private const int MinimumTimeoutMilliseconds = 100;
    private static readonly string[] WindowsExecutableExtensions = [".exe", ".cmd", ".bat"];

    public ToolCommandExecutionOutcome RunCommand(string executable, string arguments, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(executable) || executable.Contains('\0'))
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, "Executable path cannot be empty.");
        }

        int timeoutMilliseconds = ClampTimeoutMilliseconds(timeout);
        ProcessStartInfo startSpec = CreateCommandStartInfo(executable.Trim(), arguments);
        return LaunchAndWaitForCommand(startSpec, timeoutMilliseconds);
    }

    public bool TryOpenFolder(string directoryPath)
    {
        if (!TryNormalizeLocalExplorerTarget(directoryPath, out string normalizedPath)
            || !TryBuildExplorerArguments(normalizedPath, out string explorerArguments))
        {
            return false;
        }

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
        int timeoutMilliseconds)
    {
        try
        {
            using Process? childProcess = Process.Start(startSpec);
            if (childProcess is null)
            {
                return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, "Failed to launch process.");
            }

            return WaitForProcessCompletion(childProcess, timeoutMilliseconds);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, exception.Message);
        }
    }

    private static ToolCommandExecutionOutcome WaitForProcessCompletion(Process childProcess, int timeoutMilliseconds)
    {
        Task<string> stdoutTask = childProcess.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = childProcess.StandardError.ReadToEndAsync();

        if (!childProcess.WaitForExit(timeoutMilliseconds))
        {
            TerminateSpawnedChildTree(childProcess);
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

    private static void TerminateSpawnedChildTree(Process childProcess)
    {
        try
        {
            childProcess.Kill(entireProcessTree: true);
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
