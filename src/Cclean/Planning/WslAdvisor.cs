using Cclean.Boundaries;
using Cclean.Config;
using Cclean.Drift;
using Cclean.Safety;

namespace Cclean.Planning;

public sealed record WslConfigInspection(
    bool ConfigExists,
    string ConfigPath,
    string? NetworkingMode,
    bool? DnsTunnelingEnabled);

public sealed record VhdxMeasurement(string Path, long SizeBytes);

public sealed class WslAdvisor
{
    public const string ManualGatedMode = "ManualGated";

    private static readonly string[] WslAndDockerProcesses =
    [
        "wsl",
        "wslhost",
        "wslservice",
        "vmmem",
        "vmmemWSL",
        "Docker Desktop",
        "com.docker.backend",
        "com.docker.build"
    ];

    private static readonly string[] KnownDockerVhdxRelativePaths =
    [
        @"Docker\wsl\disk\docker_data.vhdx",
        @"Docker\wsl\data\ext4.vhdx",
        @"Docker\wsl\main\ext4.vhdx"
    ];

    private readonly IFileSystemBoundary _fileSystem;
    private readonly IProcessInspector _processInspector;

    public WslAdvisor(IFileSystemBoundary fileSystem, IProcessInspector processInspector)
    {
        _fileSystem = fileSystem;
        _processInspector = processInspector;
    }

    public IReadOnlyList<WslManualStep> BuildManualSteps(ResolvedConfig config)
    {
        IReadOnlyList<string> activeProcesses = DetectActiveWslOrDockerProcesses();
        WslConfigInspection wslConfig = InspectWslConfig(config.UserProfilePath);
        IReadOnlyList<VhdxMeasurement> vhdxMeasurements = MeasureKnownVhdxFiles(config.LocalAppDataPath);
        List<string> networkingWarnings = BuildNetworkingWarnings(wslConfig, activeProcesses);

        List<WslManualStep> manualSteps =
        [
            BuildSessionReviewStep(activeProcesses, wslConfig, networkingWarnings),
            BuildDockerPruneGuidanceStep(activeProcesses),
            BuildVhdxCompactionGuidanceStep(vhdxMeasurements, networkingWarnings)
        ];

        return manualSteps;
    }

    public WslConfigInspection InspectWslConfig(string userProfilePath)
    {
        if (!PathNormalization.HasValidDriveRootPrefix(userProfilePath))
        {
            return new WslConfigInspection(false, string.Empty, null, null);
        }

        string configPath = Path.Combine(userProfilePath, ".wslconfig");
        if (!_fileSystem.TryReadTextFile(configPath, out string rawContent))
        {
            return new WslConfigInspection(false, configPath, null, null);
        }

        return ParseWslConfigContent(configPath, rawContent);
    }

    public static WslConfigInspection ParseWslConfigContent(string configPath, string rawContent)
    {
        string? networkingMode = null;
        bool? dnsTunneling = null;

        foreach (string rawLine in rawContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';') || line.StartsWith('['))
            {
                continue;
            }

            int equalsIndex = line.IndexOf('=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            string settingKey = line[..equalsIndex].Trim();
            string settingValue = StripInlineComment(line[(equalsIndex + 1)..]);

            if (string.Equals(settingKey, "networkingMode", StringComparison.OrdinalIgnoreCase))
            {
                networkingMode = settingValue;
            }
            else if (string.Equals(settingKey, "dnsTunneling", StringComparison.OrdinalIgnoreCase)
                && bool.TryParse(settingValue, out bool parsedFlag))
            {
                dnsTunneling = parsedFlag;
            }
        }

        return new WslConfigInspection(true, configPath, networkingMode, dnsTunneling);
    }

    private IReadOnlyList<string> DetectActiveWslOrDockerProcesses()
    {
        IReadOnlyCollection<string> runningProcesses = _processInspector.GetRunningProcessNames();
        HashSet<string> runningSet = new(runningProcesses, StringComparer.OrdinalIgnoreCase);

        return WslAndDockerProcesses
            .Where(runningSet.Contains)
            .ToList();
    }

    private IReadOnlyList<VhdxMeasurement> MeasureKnownVhdxFiles(string localAppDataPath)
    {
        if (!PathNormalization.HasValidDriveRootPrefix(localAppDataPath))
        {
            return [];
        }

        List<VhdxMeasurement> measurements = [];
        foreach (string relativePath in KnownDockerVhdxRelativePaths)
        {
            string fullPath = Path.Combine(localAppDataPath, relativePath);
            TryAddVhdxMeasurement(fullPath, measurements);
        }

        MeasureDistroPackageVhdxFiles(Path.Combine(localAppDataPath, "Packages"), measurements);
        return measurements;
    }

    private void MeasureDistroPackageVhdxFiles(string packagesDirectory, List<VhdxMeasurement> measurements)
    {
        if (!_fileSystem.TryGetRawAttributes(packagesDirectory, out int rootAttrs)
            || !FileAttributeFlags.IsDirectory(rootAttrs)
            || FileAttributeFlags.IsReparsePoint(rootAttrs)
            || FileAttributeFlags.IsCloudPlaceholder(rootAttrs))
        {
            return;
        }

        try
        {
            foreach (DirectoryEntrySnapshot packageEntry in _fileSystem.EnumerateEntriesSkippingReparse(packagesDirectory))
            {
                if (!packageEntry.IsDirectory
                    || FileAttributeFlags.IsReparsePoint(packageEntry.RawAttributes)
                    || FileAttributeFlags.IsCloudPlaceholder(packageEntry.RawAttributes))
                {
                    continue;
                }

                string localStateDir = Path.Combine(packageEntry.FullPath, "LocalState");
                if (!_fileSystem.TryGetRawAttributes(localStateDir, out int localStateAttrs)
                    || !FileAttributeFlags.IsDirectory(localStateAttrs)
                    || FileAttributeFlags.IsReparsePoint(localStateAttrs)
                    || FileAttributeFlags.IsCloudPlaceholder(localStateAttrs))
                {
                    continue;
                }

                TryAddVhdxMeasurement(Path.Combine(localStateDir, "ext4.vhdx"), measurements);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Read-only advisory measurement; skip inaccessible Packages directory.
        }
        catch (IOException)
        {
            // Read-only advisory measurement; skip transient I/O error.
        }
    }

    private void TryAddVhdxMeasurement(string vhdxPath, List<VhdxMeasurement> measurements)
    {
        if (_fileSystem.TryGetFileMetadata(vhdxPath, out long sizeBytes, out _))
        {
            measurements.Add(new VhdxMeasurement(vhdxPath, sizeBytes));
        }
    }

    private static List<string> BuildNetworkingWarnings(
        WslConfigInspection wslConfig,
        IReadOnlyList<string> activeProcesses)
    {
        List<string> warnings = [];

        if (string.Equals(wslConfig.NetworkingMode, "mirrored", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                "Detected networkingMode=mirrored in .wslconfig: running 'wsl --shutdown' resets mirrored host-loopback bindings, VPN routes, and active containers until WSL and Docker Desktop are restarted cleanly.");
        }

        if (wslConfig.DnsTunnelingEnabled == true)
        {
            warnings.Add(
                "Detected dnsTunneling=true in .wslconfig: shutting down WSL interrupts tunneled DNS resolution for all running distros and containers.");
        }

        if (activeProcesses.Count > 0)
        {
            warnings.Add(
                $"Active WSL/Docker processes detected ({string.Join(", ", activeProcesses)}): close active terminals, IDEs, and containers before any manual shutdown.");
        }

        return warnings;
    }

    private static WslManualStep BuildSessionReviewStep(
        IReadOnlyList<string> activeProcesses,
        WslConfigInspection wslConfig,
        List<string> warnings)
    {
        string configStatus = wslConfig.ConfigExists
            ? $"Inspected {wslConfig.ConfigPath} (networkingMode={wslConfig.NetworkingMode ?? "default"}, dnsTunneling={wslConfig.DnsTunnelingEnabled?.ToString() ?? "default"})."
            : "No .wslconfig found in user profile.";

        string processStatus = activeProcesses.Count > 0
            ? $"Active processes: {string.Join(", ", activeProcesses)}."
            : "No active WSL or Docker processes detected.";

        return new WslManualStep
        {
            StepId = "wsl-preflight-review",
            Mode = ManualGatedMode,
            Title = "Review active WSL/Docker sessions and .wslconfig networking settings",
            Guidance = $"{configStatus} {processStatus} cclean never stops WSL or Docker automatically.",
            Warnings = warnings,
            EstimatedBytes = null,
            SuggestedCommand = "wsl --list --verbose"
        };
    }

    private static WslManualStep BuildDockerPruneGuidanceStep(IReadOnlyList<string> activeProcesses)
    {
        List<string> warnings = activeProcesses.Count > 0
            ? ["Docker/WSL processes are active; verify no builds or containers rely on cached layers before pruning."]
            : [];

        return new WslManualStep
        {
            StepId = "docker-manual-audit",
            Mode = ManualGatedMode,
            Title = "Inspect Docker disk usage before manual pruning",
            Guidance = "Run 'docker system df' manually to review images, build cache, and unused volumes before running any prune command.",
            Warnings = warnings,
            EstimatedBytes = null,
            SuggestedCommand = "docker system df"
        };
    }

    private static WslManualStep BuildVhdxCompactionGuidanceStep(
        IReadOnlyList<VhdxMeasurement> vhdxMeasurements,
        List<string> networkingWarnings)
    {
        long? totalVhdxBytes = vhdxMeasurements.Count > 0
            ? vhdxMeasurements.Sum(measurement => measurement.SizeBytes)
            : null;

        string measurementSummary = vhdxMeasurements.Count > 0
            ? string.Join("; ", vhdxMeasurements.Select(measurement =>
                $"{measurement.Path} ({DriftAnalyzer.FormatBytes(measurement.SizeBytes)})"))
            : "No Docker or WSL VHDX files detected under LocalAppData.";

        return new WslManualStep
        {
            StepId = "vhdx-manual-compaction",
            Mode = ManualGatedMode,
            Title = "Optional manual VHDX compaction (maintenance window only)",
            Guidance = $"Measured VHDX files: {measurementSummary}. Compacting VHDX files requires manually stopping Docker Desktop, running 'wsl --shutdown', and running elevated Optimize-VHD or diskpart compact vdisk.",
            Warnings = networkingWarnings,
            EstimatedBytes = totalVhdxBytes,
            SuggestedCommand = "wsl --shutdown"
        };
    }

    private static string StripInlineComment(string rawSettingValue)
    {
        int hashIndex = rawSettingValue.IndexOf('#');
        int semicolonIndex = rawSettingValue.IndexOf(';');

        int cutIndex = (hashIndex, semicolonIndex) switch
        {
            (>= 0, >= 0) => Math.Min(hashIndex, semicolonIndex),
            (>= 0, < 0) => hashIndex,
            (< 0, >= 0) => semicolonIndex,
            _ => -1
        };

        return cutIndex >= 0
            ? rawSettingValue[..cutIndex].Trim()
            : rawSettingValue.Trim();
    }
}
