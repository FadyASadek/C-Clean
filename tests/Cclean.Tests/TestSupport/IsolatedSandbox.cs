using System.Diagnostics;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using Cclean.Config;
using Cclean.Safety;
using Cclean.Serialization;

namespace Cclean.Tests.TestSupport;

public sealed class IsolatedSandbox : IDisposable
{
    private static readonly string SandboxesRoot = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, ".test-sandboxes"));

    private readonly List<string> _junctionPaths = [];
    private bool _disposed;

    public IsolatedSandbox()
    {
        RootPath = Path.GetFullPath(Path.Combine(SandboxesRoot, Guid.NewGuid().ToString("N")));
        if (IsOnSystemDriveC(RootPath))
        {
            throw new InvalidOperationException(
                $"Test sandbox root must never be on C:\\. Resolved path: {RootPath}");
        }

        DriveRoot = PathNormalization.NormalizeDriveRoot(Path.GetPathRoot(RootPath)!);
        UserProfilePath = Path.Combine(RootPath, "UserProfile");
        LocalAppDataPath = Path.Combine(UserProfilePath, "AppData", "Local");
        TempPath = Path.Combine(LocalAppDataPath, "Temp");
        WslCrashesPath = Path.Combine(TempPath, "wsl-crashes");
        CrashDumpsPath = Path.Combine(LocalAppDataPath, "CrashDumps");
        VictimPath = Path.Combine(RootPath, "victim");
        DevCachePath = Path.Combine(RootPath, "DevCache");
        StatePath = Path.Combine(RootPath, "state");
        DatabasePath = Path.Combine(StatePath, "cclean.db");

        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(TempPath);
        Directory.CreateDirectory(WslCrashesPath);
        Directory.CreateDirectory(CrashDumpsPath);
        Directory.CreateDirectory(VictimPath);
        Directory.CreateDirectory(DevCachePath);
        Directory.CreateDirectory(StatePath);
    }

    public string RootPath { get; }
    public string DriveRoot { get; }
    public string UserProfilePath { get; }
    public string LocalAppDataPath { get; }
    public string TempPath { get; }
    public string WslCrashesPath { get; }
    public string CrashDumpsPath { get; }
    public string VictimPath { get; }
    public string DevCachePath { get; }
    public string StatePath { get; }
    public string DatabasePath { get; }

    public string CreateDirectory(string path, DateTime? lastWriteTimeUtc = null)
    {
        string fullPath = EnsureInsideSandbox(path);
        Directory.CreateDirectory(fullPath);
        if (lastWriteTimeUtc.HasValue)
        {
            Directory.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc.Value);
        }

        return fullPath;
    }

    public string CreateFile(string path, string content, DateTime? lastWriteTimeUtc = null)
    {
        string fullPath = EnsureInsideSandbox(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (lastWriteTimeUtc.HasValue)
        {
            File.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc.Value);
        }

        return fullPath;
    }

    public string CreateFileWithSize(string path, int byteCount, DateTime? lastWriteTimeUtc = null)
    {
        string fullPath = EnsureInsideSandbox(path);
        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        byte[] payload = new byte[byteCount];
        Array.Fill(payload, (byte)'A');
        File.WriteAllBytes(fullPath, payload);
        if (lastWriteTimeUtc.HasValue)
        {
            File.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc.Value);
        }

        return fullPath;
    }

    public void SetDirectoryWriteTimeUtc(string directoryPath, DateTime lastWriteTimeUtc)
    {
        string fullPath = EnsureInsideSandbox(directoryPath);
        Directory.SetLastWriteTimeUtc(fullPath, lastWriteTimeUtc);
    }

    public string CreateJunction(string linkPath, string targetPath)
    {
        string fullLinkPath = EnsureInsideSandbox(linkPath);
        string fullTargetPath = EnsureInsideSandbox(targetPath);

        string? parentDirectory = Path.GetDirectoryName(fullLinkPath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        ProcessStartInfo startInfo = new()
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{fullLinkPath}\" \"{fullTargetPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink /J.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"mklink /J failed with exit code {process.ExitCode}: {stderr} {stdout}".Trim());
        }

        FileAttributes attributes = File.GetAttributes(fullLinkPath);
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            throw new InvalidOperationException($"Created path is not a reparse point: {fullLinkPath}");
        }

        _junctionPaths.Add(fullLinkPath);
        return fullLinkPath;
    }

    public RawCcleanConfig CreateRawConfig(string machineName = "TESTHOST") =>
        new()
        {
            SchemaVersion = 1,
            TargetDrive = DriveRoot,
            ScanDepth = 4,
            Machines = new Dictionary<string, RawMachineProfile>(StringComparer.OrdinalIgnoreCase)
            {
                [machineName] = new RawMachineProfile
                {
                    ProfileName = "Sandbox",
                    DevCacheRoot = DevCachePath
                }
            },
            DefaultMachine = new RawMachineProfile
            {
                ProfileName = "SandboxDefault",
                DevCacheRoot = DevCachePath
            },
            KnownScanRoots =
            [
                TempPath,
                CrashDumpsPath,
                Path.Combine(LocalAppDataPath, "Docker"),
                Path.Combine(LocalAppDataPath, "npm-cache"),
                Path.Combine(LocalAppDataPath, "pnpm"),
                Path.Combine(UserProfilePath, ".nuget")
            ],
            ActiveDevProcesses = ["devenv", "Code", "rider64", "dotnet", "node"],
            AgeDeleteRules =
            [
                new RawAgeDeleteRule
                {
                    Id = "vs-installer-temp-dirs",
                    Tier = "safe",
                    Root = TempPath,
                    TargetKind = TargetEntryKind.Directory,
                    NameRegex = @"^[a-z0-9]{8}\.[a-z0-9]{3}$",
                    RequiredChildFile = "vs_installer.exe",
                    MinAgeHours = 6
                },
                new RawAgeDeleteRule
                {
                    Id = "empty-temp-dirs",
                    Tier = "safe",
                    Root = TempPath,
                    TargetKind = TargetEntryKind.Directory,
                    EmptyOnly = true,
                    MinAgeHours = 24
                },
                new RawAgeDeleteRule
                {
                    Id = "wsl-crash-dumps-subdir",
                    Tier = "safe",
                    Root = WslCrashesPath,
                    TargetKind = TargetEntryKind.File,
                    GlobPattern = "wsl-crash-*.dmp",
                    MinAgeHours = 24
                },
                new RawAgeDeleteRule
                {
                    Id = "wsl-crash-dumps-root",
                    Tier = "safe",
                    Root = TempPath,
                    TargetKind = TargetEntryKind.File,
                    GlobPattern = "wsl-crash-*.dmp",
                    MinAgeHours = 24
                },
                new RawAgeDeleteRule
                {
                    Id = "stale-temp-files",
                    Tier = "safe",
                    Root = TempPath,
                    TargetKind = TargetEntryKind.File,
                    GlobPatterns = ["*.tmp", "*.dmp", "*.log"],
                    MinAgeHours = 48
                },
                new RawAgeDeleteRule
                {
                    Id = "local-crash-dumps",
                    Tier = "safe",
                    Root = CrashDumpsPath,
                    TargetKind = TargetEntryKind.File,
                    GlobPattern = "*.dmp",
                    MinAgeHours = 72
                }
            ],
            ToolCommandRules =
            [
                new RawToolCommandRule
                {
                    Id = "nuget-http-cache",
                    Tier = "dev",
                    Executable = "dotnet",
                    Arguments = "nuget locals http-cache --clear",
                    BlockedByProcesses = ["devenv", "rider64", "dotnet"],
                    CoveredPaths =
                    [
                        Path.Combine(LocalAppDataPath, "NuGet", "v3-cache"),
                        Path.Combine(UserProfilePath, ".nuget")
                    ]
                },
                new RawToolCommandRule
                {
                    Id = "npm-cache-verify",
                    Tier = "dev",
                    Executable = "npm",
                    Arguments = "cache verify",
                    BlockedByProcesses = ["Code", "node"],
                    CoveredPaths = [Path.Combine(LocalAppDataPath, "npm-cache")]
                },
                new RawToolCommandRule
                {
                    Id = "pnpm-store-prune",
                    Tier = "dev",
                    Executable = "pnpm",
                    Arguments = "store prune",
                    BlockedByProcesses = ["Code", "node"],
                    CoveredPaths = [Path.Combine(LocalAppDataPath, "pnpm")]
                },
                new RawToolCommandRule
                {
                    Id = "docker-builder-prune",
                    Tier = "dev",
                    Executable = "docker",
                    Arguments = "builder prune --filter until=168h --force",
                    BlockedByProcesses = ["devenv", "Code", "rider64", "dotnet", "node"],
                    CoveredPaths = [Path.Combine(LocalAppDataPath, "Docker")]
                }
            ],
            ReportOnlyRules =
            [
                new RawReportOnlyRule
                {
                    Id = "sandbox-protected-claude",
                    Path = Path.Combine(LocalAppDataPath, "Claude-Data"),
                    Reason = "Protected test state."
                }
            ]
        };

    public ResolvedConfig BuildResolvedConfig(
        IFileSystemBoundary? fileSystem = null,
        string machineName = "TESTHOST")
    {
        ConfigLoader loader = new(fileSystem ?? new WindowsFileSystemBoundary());
        Dictionary<string, string> environment = new(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = UserProfilePath,
            ["LOCALAPPDATA"] = LocalAppDataPath,
            ["TEMP"] = TempPath,
            ["WINDIR"] = Path.Combine(RootPath, "Windows")
        };

        ConfigLoadContext loadContext = ConfigLoadContext.FromDictionary(
            environment,
            machineName: machineName,
            fallbackStateDirectory: StatePath);

        return loader.Resolve(CreateRawConfig(machineName), loadContext);
    }

    public string WriteSandboxConfigFile(string machineName = "TESTHOST", string fileName = "cclean.sandbox.config.json")
    {
        string configPath = Path.Combine(StatePath, fileName);
        RawCcleanConfig rawConfig = CreateRawConfig(machineName);
        string json = JsonSerializer.Serialize(rawConfig, CcleanJsonContext.Default.RawCcleanConfig);
        return CreateFile(configPath, json);
    }

    public static string FindProductionConfigPath()
    {
        string baseCandidate = Path.Combine(AppContext.BaseDirectory, "cclean.config.json");
        if (File.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        string? cursor = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(cursor))
        {
            string candidate = Path.Combine(cursor, "cclean.config.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            cursor = Path.GetDirectoryName(cursor);
        }

        throw new FileNotFoundException("Could not locate production cclean.config.json.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Unlink every tracked junction first via non-recursive Directory.Delete so teardown can never traverse into targets.
        foreach (string junctionPath in _junctionPaths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => path.Length))
        {
            TryDeleteJunctionOnly(junctionPath);
        }

        if (Directory.Exists(RootPath))
        {
            UnlinkRemainingReparsePointsAndClearAttributes(RootPath);
            Directory.Delete(RootPath, recursive: true);
        }

        TryRemoveEmptySandboxesRoot();
    }

    private string EnsureInsideSandbox(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (IsOnSystemDriveC(fullPath))
        {
            throw new InvalidOperationException($"Refusing to touch C:\\ path: {fullPath}");
        }

        if (!PathNormalization.IsEqualOrDescendantOf(fullPath, RootPath))
        {
            throw new InvalidOperationException(
                $"Path '{fullPath}' escapes sandbox root '{RootPath}'.");
        }

        return fullPath;
    }

    private static bool IsOnSystemDriveC(string path) =>
        path.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("C:/", StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteJunctionOnly(string junctionPath)
    {
        if (!Directory.Exists(junctionPath))
        {
            return;
        }

        FileAttributes attributes = File.GetAttributes(junctionPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(junctionPath, recursive: false);
        }
    }

    private static void UnlinkRemainingReparsePointsAndClearAttributes(string rootDirectory)
    {
        Stack<string> pending = new();
        pending.Push(rootDirectory);

        EnumerationOptions options = new()
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            FileSystemEnumerable<(string FullPath, bool IsDirectory, FileAttributes Attributes)> entries = new(
                current,
                static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.IsDirectory, entry.Attributes),
                options);

            foreach ((string fullPath, bool isDirectory, FileAttributes attributes) in entries)
            {
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (isDirectory)
                    {
                        Directory.Delete(fullPath, recursive: false);
                    }
                    else
                    {
                        File.Delete(fullPath);
                    }

                    continue;
                }

                if ((attributes & (FileAttributes.ReadOnly | FileAttributes.Offline)) != 0)
                {
                    File.SetAttributes(fullPath, FileAttributes.Normal);
                }

                if (isDirectory)
                {
                    pending.Push(fullPath);
                }
            }
        }
    }

    private static void TryRemoveEmptySandboxesRoot()
    {
        try
        {
            if (Directory.Exists(SandboxesRoot))
            {
                Directory.Delete(SandboxesRoot, recursive: false);
            }
        }
        catch (IOException)
        {
            // Another parallel test still owns a sibling sandbox directory.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
