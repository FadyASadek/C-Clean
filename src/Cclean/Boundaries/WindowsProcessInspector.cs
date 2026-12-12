using System.ComponentModel;
using System.Diagnostics;

namespace Cclean.Boundaries;

public sealed class WindowsProcessInspector : IProcessInspector
{
    public IReadOnlyCollection<string> GetRunningProcessNames()
    {
        HashSet<string> runningNames = new(StringComparer.OrdinalIgnoreCase);
        Process[] activeProcesses = Process.GetProcesses();

        foreach (Process candidateProcess in activeProcesses)
        {
            try
            {
                runningNames.Add(candidateProcess.ProcessName);
            }
            catch (Win32Exception)
            {
                // System-protected or exiting processes deny metadata reads; safe to skip.
            }
            catch (InvalidOperationException)
            {
                // Process exited between snapshot enumeration and ProcessName access.
            }
            finally
            {
                candidateProcess.Dispose();
            }
        }

        return runningNames;
    }
}
