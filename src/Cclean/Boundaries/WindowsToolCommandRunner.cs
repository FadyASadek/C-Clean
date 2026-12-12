using System.ComponentModel;
using System.Diagnostics;

namespace Cclean.Boundaries;

public sealed class WindowsToolCommandRunner : IToolCommandRunner
{
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromMinutes(5);
    private static readonly string[] WindowsExecutableExtensions = [".exe", ".cmd", ".bat"];

    public ToolCommandExecutionOutcome RunCommand(string executable, string arguments)
    {
        string resolvedExecutable = ResolveExecutableOnPath(executable);
        ProcessStartInfo startSpec = new()
        {
            FileName = resolvedExecutable,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        try
        {
            using Process? childProcess = Process.Start(startSpec);
            if (childProcess is null)
            {
                return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, "Failed to launch process.");
            }

            return WaitForProcessCompletion(childProcess);
        }
        catch (Win32Exception exception)
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, exception.Message);
        }
        catch (IOException exception)
        {
            return new ToolCommandExecutionOutcome(-1, string.Empty, string.Empty, true, exception.Message);
        }
    }

    private static ToolCommandExecutionOutcome WaitForProcessCompletion(Process childProcess)
    {
        Task<string> stdoutTask = childProcess.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = childProcess.StandardError.ReadToEndAsync();

        bool exitedInTime = childProcess.WaitForExit((int)DefaultCommandTimeout.TotalMilliseconds);
        if (!exitedInTime)
        {
            try
            {
                childProcess.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }

            return new ToolCommandExecutionOutcome(
                -1,
                string.Empty,
                string.Empty,
                FailedToStart: false,
                ErrorMessage: $"Command exceeded timeout of {DefaultCommandTimeout.TotalMinutes:F0} minutes.");
        }

        string standardOutput = stdoutTask.GetAwaiter().GetResult();
        string standardError = stderrTask.GetAwaiter().GetResult();
        return new ToolCommandExecutionOutcome(childProcess.ExitCode, standardOutput, standardError, false, null);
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
            string trimmedDirectory = searchDirectory.Trim().Trim('"');
            if (!Path.IsPathRooted(trimmedDirectory))
            {
                continue;
            }

            foreach (string extension in WindowsExecutableExtensions)
            {
                string candidatePath = Path.Combine(trimmedDirectory, executable + extension);
                if (File.Exists(candidatePath))
                {
                    return candidatePath;
                }
            }
        }

        return executable;
    }
}
