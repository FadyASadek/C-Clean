using Cclean.Boundaries;

namespace Cclean.Tests.TestSupport;

public sealed class StubSystemEnvironmentBoundary : ISystemEnvironmentBoundary
{
    private volatile bool _isElevated;
    private volatile bool _isWindowsUpdateActive;

    public string SystemDriveRoot { get; set; } = @"C:\";

    public DriveSpaceSnapshot DriveSpace { get; set; } = new(
        @"C:\",
        512L * 1024 * 1024 * 1024,
        128L * 1024 * 1024 * 1024);

    public bool IsElevatedValue
    {
        get => _isElevated;
        set => _isElevated = value;
    }

    public string MachineName { get; set; } = "TESTHOST";

    public Dictionary<string, string> EnvironmentVariables { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentUiLanguageCode { get; set; } = "en";

    public bool IsWindowsUpdateActiveValue
    {
        get => _isWindowsUpdateActive;
        set => _isWindowsUpdateActive = value;
    }

    public static StubSystemEnvironmentBoundary ForSandbox(
        IsolatedSandbox sandbox,
        bool isElevated = false,
        bool isWindowsUpdateActive = false,
        string machineName = "SANDBOXHOST",
        string currentUiLanguageCode = "en")
    {
        ArgumentNullException.ThrowIfNull(sandbox);

        string roamingAppData = Path.Combine(sandbox.UserProfilePath, "AppData", "Roaming");
        string windowsDir = Path.Combine(sandbox.RootPath, "Windows");
        string programDataDir = Path.Combine(sandbox.RootPath, "ProgramData");

        return new StubSystemEnvironmentBoundary
        {
            SystemDriveRoot = sandbox.DriveRoot,
            DriveSpace = new DriveSpaceSnapshot(
                sandbox.DriveRoot,
                512L * 1024 * 1024 * 1024,
                128L * 1024 * 1024 * 1024),
            IsElevatedValue = isElevated,
            IsWindowsUpdateActiveValue = isWindowsUpdateActive,
            MachineName = machineName,
            CurrentUiLanguageCode = currentUiLanguageCode,
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["USERPROFILE"] = sandbox.UserProfilePath,
                ["LOCALAPPDATA"] = sandbox.LocalAppDataPath,
                ["APPDATA"] = roamingAppData,
                ["TEMP"] = sandbox.TempPath,
                ["TMP"] = sandbox.TempPath,
                ["WINDIR"] = windowsDir,
                ["SystemRoot"] = windowsDir,
                ["ProgramData"] = programDataDir,
                ["ALLUSERSPROFILE"] = programDataDir
            }
        };
    }

    public string GetSystemDriveRoot() => SystemDriveRoot;

    public DriveSpaceSnapshot GetDriveSpace(string driveRoot) => DriveSpace;

    public bool IsElevated() => _isElevated;

    public string GetMachineName() => MachineName;

    public string? GetEnvironmentVariable(string variableName)
    {
        if (string.IsNullOrEmpty(variableName))
        {
            return null;
        }

        if (EnvironmentVariables.TryGetValue(variableName, out string? exactMatch))
        {
            return exactMatch;
        }

        foreach (KeyValuePair<string, string> pair in EnvironmentVariables)
        {
            if (string.Equals(pair.Key, variableName, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    public string GetCurrentUiLanguageCode() => CurrentUiLanguageCode;

    public bool IsWindowsUpdateActive() => _isWindowsUpdateActive;
}
