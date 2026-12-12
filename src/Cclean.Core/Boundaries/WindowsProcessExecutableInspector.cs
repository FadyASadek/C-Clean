using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsProcessExecutableInspector : IProcessExecutableInspector
{
    private const uint ProcessQueryLimitedInformation = 0x1000u;
    private const int SystemKernelMaxPid = 4;
    private const int InitialPathBufferLength = 1024;
    private const int MaxPathBufferLength = 32768;
    private const int ErrorInsufficientBuffer = 122;

    public IReadOnlyList<string> GetRunningProcessExecutablePaths()
    {
        int currentPid = Environment.ProcessId;
        HashSet<string> executablePaths = new(StringComparer.OrdinalIgnoreCase);
        Process[] activeProcesses = Process.GetProcesses();

        foreach (Process candidateProcess in activeProcesses)
        {
            try
            {
                CollectExecutablePath(candidateProcess, currentPid, executablePaths);
            }
            finally
            {
                candidateProcess.Dispose();
            }
        }

        return executablePaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void CollectExecutablePath(
        Process candidateProcess,
        int currentPid,
        HashSet<string> executablePaths)
    {
        try
        {
            int processId = candidateProcess.Id;
            if (processId <= SystemKernelMaxPid || processId == currentPid)
            {
                return;
            }

            if (TryQueryExecutablePath(processId, out string executablePath))
            {
                executablePaths.Add(executablePath);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }

    private static bool TryQueryExecutablePath(int processId, out string executablePath)
    {
        IntPtr processHandle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (processHandle == IntPtr.Zero)
        {
            executablePath = string.Empty;
            return false;
        }

        try
        {
            return TryReadFullImageName(processHandle, out executablePath);
        }
        finally
        {
            _ = CloseHandle(processHandle);
        }
    }

    private static bool TryReadFullImageName(IntPtr processHandle, out string executablePath)
    {
        int bufferLength = InitialPathBufferLength;
        while (bufferLength <= MaxPathBufferLength)
        {
            char[] buffer = new char[bufferLength];
            uint size = (uint)buffer.Length;
            if (QueryFullProcessImageNameW(processHandle, 0u, buffer, ref size) && size > 0)
            {
                executablePath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(
                    new string(buffer, 0, (int)size));
                return true;
            }

            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
            {
                break;
            }

            bufferLength *= 2;
        }

        executablePath = string.Empty;
        return false;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr hProcess,
        uint dwFlags,
        [Out] char[] lpExeName,
        ref uint lpdwSize);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
