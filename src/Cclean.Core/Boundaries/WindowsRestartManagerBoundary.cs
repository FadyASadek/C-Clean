using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsRestartManagerBoundary : IFileLockInspector
{
    public static readonly TimeSpan DefaultRestartManagerTimeout = TimeSpan.FromMilliseconds(4000);

    private const int MaxInspectedFiles = 32;
    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;
    private const int RmAppTypeUnknown = 0;
    private const uint RmRebootReasonNone = 0u;
    private const int SessionKeyBufferLength = 64;
    private const int MaxAppNameLength = 256;
    private const int MaxServiceNameLength = 64;
    private const int MaxGetListRetries = 3;

    private static readonly TimeSpan DefaultTimeout = DefaultRestartManagerTimeout;
    private static readonly FileLockInspectionResult UnlockedResult = new(false, []);
    private static readonly FileLockInspectionResult FailClosedResult = new(true, []);

    private readonly IFileSystemBoundary _fileSystem;

    public WindowsRestartManagerBoundary(IFileSystemBoundary? fileSystem = null)
    {
        _fileSystem = fileSystem ?? new WindowsFileSystemBoundary();
    }

    public FileLockInspectionResult InspectFiles(IReadOnlyList<string> filePaths, TimeSpan timeout)
    {
        if (filePaths is null || filePaths.Count == 0)
        {
            return UnlockedResult;
        }

        string[] inspectableFiles = FilterInspectableFiles(filePaths);
        if (inspectableFiles.Length == 0)
        {
            return UnlockedResult;
        }

        TimeSpan effectiveTimeout = NormalizeTimeout(timeout);
        Task<FileLockInspectionResult> queryTask = Task.Run(() => ExecuteRestartManagerQuery(inspectableFiles));
        // Fail closed on timeout so recent active files are never deleted when lock verification stalls.
        return queryTask.Wait(effectiveTimeout) ? queryTask.Result : FailClosedResult;
    }

    private string[] FilterInspectableFiles(IReadOnlyList<string> filePaths)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> validPaths = new(Math.Min(filePaths.Count, MaxInspectedFiles));

        foreach (string candidate in filePaths)
        {
            if (validPaths.Count >= MaxInspectedFiles)
            {
                break;
            }

            if (TryTrimCandidatePath(candidate, out string trimmed)
                && seen.Add(trimmed)
                && IsInspectableLocalFile(trimmed))
            {
                validPaths.Add(trimmed);
            }
        }

        return validPaths.ToArray();
    }

    private static bool TryTrimCandidatePath(string candidate, out string trimmed)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\0'))
        {
            trimmed = string.Empty;
            return false;
        }

        trimmed = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(candidate.Trim());
        return trimmed.Length > 0;
    }

    private bool IsInspectableLocalFile(string path) =>
        // Inspect raw attributes first so Restart Manager never touches cloud placeholders or reparse points.
        _fileSystem.TryGetRawAttributes(path, out int rawAttributes)
        && !FileAttributeFlags.IsDirectory(rawAttributes)
        && !FileAttributeFlags.IsReparsePoint(rawAttributes)
        && !FileAttributeFlags.IsCloudPlaceholder(rawAttributes);

    private static TimeSpan NormalizeTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return DefaultTimeout;
        }

        return timeout.TotalMilliseconds > int.MaxValue
            ? TimeSpan.FromMilliseconds(int.MaxValue)
            : timeout;
    }

    private static FileLockInspectionResult ExecuteRestartManagerQuery(string[] filePaths)
    {
        try
        {
            char[] sessionKey = new char[SessionKeyBufferLength];
            if (RmStartSession(out uint sessionHandle, 0, sessionKey) != ErrorSuccess)
            {
                return FailClosedResult;
            }

            try
            {
                return RegisterAndQuerySession(sessionHandle, filePaths);
            }
            finally
            {
                _ = RmEndSession(sessionHandle);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or ExternalException or DllNotFoundException or EntryPointNotFoundException)
        {
            return FailClosedResult;
        }
    }

    private static FileLockInspectionResult RegisterAndQuerySession(uint sessionHandle, string[] filePaths)
    {
        int registerStatus = RmRegisterResources(
            sessionHandle,
            (uint)filePaths.Length,
            filePaths,
            0u,
            IntPtr.Zero,
            0u,
            null);

        return registerStatus == ErrorSuccess
            ? QueryRegisteredResources(sessionHandle)
            : FailClosedResult;
    }

    private static FileLockInspectionResult QueryRegisteredResources(uint sessionHandle)
    {
        uint procInfoNeeded = 0;
        uint procInfoCount = 0;
        uint rebootReasons = RmRebootReasonNone;

        int status = RmGetList(sessionHandle, out procInfoNeeded, ref procInfoCount, null, ref rebootReasons);
        if (status == ErrorSuccess)
        {
            return UnlockedResult;
        }

        if (status != ErrorMoreData || procInfoNeeded == 0)
        {
            return FailClosedResult;
        }

        return ReadAffectedProcesses(sessionHandle, procInfoNeeded);
    }

    private static FileLockInspectionResult ReadAffectedProcesses(uint sessionHandle, uint initialNeeded)
    {
        uint procInfoNeeded = initialNeeded;
        for (int attempt = 0; attempt < MaxGetListRetries; attempt++)
        {
            RmProcessInfo[] affectedApps = new RmProcessInfo[procInfoNeeded];
            uint procInfoCount = procInfoNeeded;
            uint rebootReasons = RmRebootReasonNone;

            int status = RmGetList(sessionHandle, out procInfoNeeded, ref procInfoCount, affectedApps, ref rebootReasons);
            if (status == ErrorSuccess)
            {
                IReadOnlyList<string> processNames = ExtractLockingProcessNames(affectedApps, procInfoCount);
                return new FileLockInspectionResult(processNames.Count > 0, processNames);
            }

            if (status != ErrorMoreData || procInfoNeeded == 0)
            {
                return FailClosedResult;
            }
        }

        return FailClosedResult;
    }

    private static IReadOnlyList<string> ExtractLockingProcessNames(RmProcessInfo[] affectedApps, uint count)
    {
        int currentPid = Environment.ProcessId;
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < count && index < affectedApps.Length; index++)
        {
            RmProcessInfo entry = affectedApps[index];
            int processId = entry.Process.DwProcessId;
            if (processId <= 0 || processId == currentPid)
            {
                continue;
            }

            names.Add(ResolveProcessDisplayName(entry, processId));
        }

        return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ResolveProcessDisplayName(RmProcessInfo entry, int processId)
    {
        string appName = entry.StrAppName?.Trim() ?? string.Empty;
        if (entry.ApplicationType != RmAppTypeUnknown && appName.Length > 0)
        {
            return appName;
        }

        if (TryGetProcessNameById(processId, out string processName))
        {
            return processName;
        }

        if (appName.Length > 0)
        {
            return appName;
        }

        string serviceName = entry.StrServiceShortName?.Trim() ?? string.Empty;
        return serviceName.Length > 0 ? serviceName : $"PID {processId}";
    }

    private static bool TryGetProcessNameById(int processId, out string processName)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            string name = process.ProcessName.Trim();
            if (name.Length > 0)
            {
                processName = name;
                return true;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
        }

        processName = string.Empty;
        return false;
    }

    // Win32 RM_UNIQUE_PROCESS: 4-byte PID + two 4-byte FILETIME parts (12 bytes, 4-byte aligned).
    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int DwProcessId;
        public uint ProcessStartTimeLow;
        public uint ProcessStartTimeHigh;
    }

    // Win32 RM_PROCESS_INFO (668 bytes on x86/x64): Process (12) + strAppName[256] (512)
    // + strServiceShortName[64] (128) + ApplicationType (4) + AppStatus (4) + TSSessionId (4) + bRestartable (4).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxAppNameLength)]
        public string? StrAppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxServiceNameLength)]
        public string? StrServiceShortName;

        public int ApplicationType;
        public uint AppStatus;
        public uint TsSessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(
        out uint pSessionHandle,
        int dwSessionFlags,
        [Out] char[] strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(
        uint dwSessionHandle,
        uint nFiles,
        string[] rgsFileNames,
        uint nApplications,
        IntPtr rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [Out] RmProcessInfo[]? rgAffectedApps,
        ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint dwSessionHandle);
}
