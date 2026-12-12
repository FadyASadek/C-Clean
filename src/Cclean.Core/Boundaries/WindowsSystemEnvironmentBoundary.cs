using System.Globalization;
using System.Runtime.InteropServices;
using Cclean.Safety;

namespace Cclean.Boundaries;

public sealed class WindowsSystemEnvironmentBoundary : ISystemEnvironmentBoundary
{
    private const uint TokenQueryAccess = 0x0008u;
    private const int TokenElevationInformationClass = 20;
    private const uint ScManagerConnectAccess = 0x0001u;
    private const uint ServiceQueryStatusAccess = 0x0004u;
    private const uint ServiceStartPendingState = 0x00000002u;
    private const uint ServiceRunningState = 0x00000004u;
    private const string WindowsUpdateServiceName = "wuauserv";

    private static readonly HashSet<string> WindowsUpdateProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "TiWorker",
        "TrustedInstaller",
        "MoUsoCoreWorker",
        "wuauclt",
        "UsoClient"
    };

    private readonly IProcessInspector _processInspector;

    public WindowsSystemEnvironmentBoundary(IProcessInspector? processInspector = null)
    {
        _processInspector = processInspector ?? new WindowsProcessInspector();
    }

    public string GetSystemDriveRoot()
    {
        string? systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        return PathNormalization.NormalizeDriveRoot(string.IsNullOrWhiteSpace(systemRoot) ? @"C:\" : systemRoot);
    }

    public DriveSpaceSnapshot GetDriveSpace(string driveRoot)
    {
        string normalizedRoot = PathNormalization.NormalizeDriveRoot(driveRoot);
        DriveInfo drive = new(normalizedRoot);
        if (!drive.IsReady)
        {
            return new DriveSpaceSnapshot(normalizedRoot, 0L, 0L);
        }

        return new DriveSpaceSnapshot(
            normalizedRoot,
            Math.Max(0L, drive.TotalSize),
            Math.Max(0L, drive.AvailableFreeSpace));
    }

    public bool IsElevated()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQueryAccess, out IntPtr tokenHandle)
            || tokenHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return QueryTokenElevation(tokenHandle);
        }
        finally
        {
            CloseHandle(tokenHandle);
        }
    }

    private static bool QueryTokenElevation(IntPtr tokenHandle)
    {
        bool queried = GetTokenInformation(
            tokenHandle,
            TokenElevationInformationClass,
            out TokenElevation elevation,
            (uint)Marshal.SizeOf<TokenElevation>(),
            out _);

        return queried && elevation.TokenIsElevated != 0;
    }

    public string GetMachineName() => Environment.MachineName;

    public string? GetEnvironmentVariable(string variableName) =>
        Environment.GetEnvironmentVariable(variableName);

    public string GetCurrentUiLanguageCode() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    public bool IsWindowsUpdateActive() =>
        HasRunningWindowsUpdateProcess() || IsWindowsUpdateServiceRunning();

    private bool HasRunningWindowsUpdateProcess()
    {
        foreach (string processName in _processInspector.GetRunningProcessNames())
        {
            if (WindowsUpdateProcessNames.Contains(processName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWindowsUpdateServiceRunning()
    {
        IntPtr scmHandle = OpenSCManagerW(null, null, ScManagerConnectAccess);
        if (scmHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return QueryWindowsUpdateServiceState(scmHandle);
        }
        finally
        {
            CloseServiceHandle(scmHandle);
        }
    }

    private static bool QueryWindowsUpdateServiceState(IntPtr scmHandle)
    {
        // Read-only SERVICE_QUERY_STATUS; never stop or modify Windows Update.
        IntPtr serviceHandle = OpenServiceW(scmHandle, WindowsUpdateServiceName, ServiceQueryStatusAccess);
        if (serviceHandle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return QueryServiceStatus(serviceHandle, out ServiceStatus serviceStatus)
                && (serviceStatus.CurrentState == ServiceRunningState
                    || serviceStatus.CurrentState == ServiceStartPendingState);
        }
        finally
        {
            CloseServiceHandle(serviceHandle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenElevation
    {
        public uint TokenIsElevated;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        out TokenElevation tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(
        string? lpMachineName,
        string? lpDatabaseName,
        uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenServiceW(
        IntPtr hSCManager,
        string lpServiceName,
        uint dwDesiredAccess);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(
        IntPtr hService,
        out ServiceStatus lpServiceStatus);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);
}
