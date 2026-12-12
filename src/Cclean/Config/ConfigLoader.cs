using System.Text.Json;
using System.Text.RegularExpressions;
using Cclean.Safety;
using Cclean.Serialization;

namespace Cclean.Config;

public sealed class ConfigLoadContext
{
    public string? MachineName { get; init; }
    public Func<string, string?>? EnvironmentLookup { get; init; }
    public string? FallbackStateDirectory { get; init; }

    public static ConfigLoadContext FromDictionary(
        IReadOnlyDictionary<string, string> environmentVariables,
        string? machineName = null,
        string? fallbackStateDirectory = null)
    {
        Dictionary<string, string> lookupMap = new(environmentVariables, StringComparer.OrdinalIgnoreCase);
        return new ConfigLoadContext
        {
            MachineName = machineName,
            EnvironmentLookup = variableName => lookupMap.TryGetValue(variableName, out string? found) ? found : null,
            FallbackStateDirectory = fallbackStateDirectory
        };
    }
}

public sealed partial class ConfigLoader
{
    private const int SupportedSchemaVersion = 1;
    private static readonly string[] SupportedEnvironmentVariables =
    [
        "USERPROFILE",
        "LOCALAPPDATA",
        "APPDATA",
        "TEMP",
        "WINDIR"
    ];

    private readonly IFileSystemBoundary _fileSystem;

    public ConfigLoader(IFileSystemBoundary fileSystem)
    {
        _fileSystem = fileSystem;
    }

    public static string DiscoverDefaultConfigPath(string? explicitConfigPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
        {
            return Path.GetFullPath(explicitConfigPath);
        }

        string currentDirectoryCandidate = Path.Combine(Environment.CurrentDirectory, "cclean.config.json");
        if (File.Exists(currentDirectoryCandidate))
        {
            return currentDirectoryCandidate;
        }

        return Path.Combine(AppContext.BaseDirectory, "cclean.config.json");
    }

    public ResolvedConfig LoadFromFile(string configPath, ConfigLoadContext? loadContext = null)
    {
        if (!File.Exists(configPath))
        {
            throw new FileNotFoundException($"Configuration file not found: {configPath}", configPath);
        }

        string rawJson = File.ReadAllText(configPath);
        return LoadFromJson(rawJson, loadContext);
    }

    public ResolvedConfig LoadFromJson(string rawJson, ConfigLoadContext? loadContext = null)
    {
        RawCcleanConfig? parsedConfig = JsonSerializer.Deserialize(rawJson, CcleanJsonContext.Default.RawCcleanConfig);
        if (parsedConfig is null)
        {
            throw new InvalidDataException("Configuration JSON deserialized to null.");
        }

        return Resolve(parsedConfig, loadContext);
    }

    public ResolvedConfig Resolve(RawCcleanConfig rawConfig, ConfigLoadContext? loadContext = null)
    {
        ValidateHeaderFields(rawConfig);

        string targetDrive = PathNormalization.NormalizeDriveRoot(rawConfig.TargetDrive);
        ResolvedMachineProfile machine = ResolveMachineProfile(rawConfig, loadContext?.MachineName);
        Dictionary<string, string> expansionTokens = BuildExpansionTokens(machine, loadContext?.EnvironmentLookup);
        string fallbackStateDirectory = loadContext?.FallbackStateDirectory
            ?? Path.Combine(AppContext.BaseDirectory, ".cclean-state");

        return new ResolvedConfig
        {
            SchemaVersion = rawConfig.SchemaVersion,
            TargetDrive = targetDrive,
            ScanDepth = rawConfig.ScanDepth,
            Machine = machine,
            DefaultDatabasePath = ResolveDefaultDatabasePath(machine, fallbackStateDirectory),
            UserProfilePath = ResolveConfiguredPath("%USERPROFILE%", expansionTokens),
            LocalAppDataPath = ResolveConfiguredPath("%LOCALAPPDATA%", expansionTokens),
            KnownScanRoots = ResolvePathList(rawConfig.KnownScanRoots, expansionTokens),
            ActiveDevProcesses = rawConfig.ActiveDevProcesses
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            AgeDeleteRules = rawConfig.AgeDeleteRules
                .Select(rule => ResolveAgeDeleteRule(rule, expansionTokens))
                .ToList(),
            ToolCommandRules = rawConfig.ToolCommandRules
                .Select(rule => ResolveToolCommandRule(rule, expansionTokens))
                .ToList(),
            ReportOnlyRules = rawConfig.ReportOnlyRules
                .Select(rule => ResolveReportOnlyRule(rule, expansionTokens))
                .ToList()
        };
    }

    private static void ValidateHeaderFields(RawCcleanConfig rawConfig)
    {
        if (rawConfig.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported configuration schemaVersion {rawConfig.SchemaVersion}; expected {SupportedSchemaVersion}.");
        }

        if (rawConfig.ScanDepth < 1)
        {
            throw new InvalidDataException($"scanDepth must be at least 1, got {rawConfig.ScanDepth}.");
        }
    }

    private ResolvedMachineProfile ResolveMachineProfile(RawCcleanConfig rawConfig, string? machineNameOverride)
    {
        string effectiveMachineName = string.IsNullOrWhiteSpace(machineNameOverride)
            ? Environment.MachineName
            : machineNameOverride.Trim();

        RawMachineProfile? matchedProfile = FindMachineProfileIgnoreCase(rawConfig.Machines, effectiveMachineName)
            ?? rawConfig.DefaultMachine;

        if (matchedProfile is null || string.IsNullOrWhiteSpace(matchedProfile.DevCacheRoot))
        {
            throw new InvalidDataException(
                $"No machine profile or defaultMachine devCacheRoot configured for '{effectiveMachineName}'.");
        }

        string normalizedDevCacheRoot = PathNormalization.HasValidDriveRootPrefix(matchedProfile.DevCacheRoot)
            ? _fileSystem.NormalizeLongPath(matchedProfile.DevCacheRoot)
            : matchedProfile.DevCacheRoot;

        string profileName = string.IsNullOrWhiteSpace(matchedProfile.ProfileName)
            ? "Default"
            : matchedProfile.ProfileName;

        return new ResolvedMachineProfile(effectiveMachineName, profileName, normalizedDevCacheRoot);
    }

    private static RawMachineProfile? FindMachineProfileIgnoreCase(
        Dictionary<string, RawMachineProfile> configuredMachines,
        string machineName)
    {
        foreach (KeyValuePair<string, RawMachineProfile> entry in configuredMachines)
        {
            if (string.Equals(entry.Key, machineName, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Value;
            }
        }

        return null;
    }

    private static Dictionary<string, string> BuildExpansionTokens(
        ResolvedMachineProfile machine,
        Func<string, string?>? customLookup)
    {
        Func<string, string?> lookup = customLookup ?? Environment.GetEnvironmentVariable;
        Dictionary<string, string> tokens = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVCACHE"] = machine.DevCacheRoot
        };

        foreach (string variableName in SupportedEnvironmentVariables)
        {
            string? resolved = lookup(variableName);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                tokens[variableName] = resolved;
            }
        }

        return tokens;
    }

    private string ResolveDefaultDatabasePath(ResolvedMachineProfile machine, string fallbackStateDirectory)
    {
        if (PathNormalization.HasValidDriveRootPrefix(machine.DevCacheRoot))
        {
            string devCacheDriveRoot = PathNormalization.NormalizeDriveRoot(machine.DevCacheRoot[..3]);
            bool isSystemDrive = string.Equals(devCacheDriveRoot, @"C:\", StringComparison.OrdinalIgnoreCase);

            if (!isSystemDrive && _fileSystem.TryGetRawAttributes(devCacheDriveRoot, out _))
            {
                return Path.Combine(machine.DevCacheRoot, "cclean", "cclean.db");
            }
        }

        return Path.Combine(fallbackStateDirectory, "cclean.db");
    }

    private IReadOnlyList<string> ResolvePathList(
        IEnumerable<string> rawPaths,
        IReadOnlyDictionary<string, string> expansionTokens)
    {
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
        List<string> resolvedPaths = [];

        foreach (string rawPath in rawPaths)
        {
            string resolved = ResolveConfiguredPath(rawPath, expansionTokens);
            if (!string.IsNullOrWhiteSpace(resolved) && seenPaths.Add(resolved))
            {
                resolvedPaths.Add(resolved);
            }
        }

        return resolvedPaths;
    }

    private string ResolveConfiguredPath(string rawPath, IReadOnlyDictionary<string, string> expansionTokens)
    {
        string expanded = EnvironmentTokenRegex().Replace(rawPath, match =>
        {
            string tokenName = match.Groups[1].Value;
            return expansionTokens.TryGetValue(tokenName, out string? replacement)
                ? replacement
                : match.Value;
        });

        if (expanded.Contains('%') || !PathNormalization.HasValidDriveRootPrefix(expanded))
        {
            return expanded;
        }

        return _fileSystem.NormalizeLongPath(expanded);
    }

    private ResolvedAgeDeleteRule ResolveAgeDeleteRule(
        RawAgeDeleteRule rawRule,
        IReadOnlyDictionary<string, string> expansionTokens)
    {
        List<string> combinedGlobs = [];
        if (!string.IsNullOrWhiteSpace(rawRule.GlobPattern))
        {
            combinedGlobs.Add(rawRule.GlobPattern);
        }

        if (rawRule.GlobPatterns is not null)
        {
            combinedGlobs.AddRange(rawRule.GlobPatterns.Where(pattern => !string.IsNullOrWhiteSpace(pattern)));
        }

        return new ResolvedAgeDeleteRule
        {
            Id = rawRule.Id,
            Tier = ParseRuleTier(rawRule.Tier, rawRule.Id),
            ResolvedRoot = ResolveConfiguredPath(rawRule.Root, expansionTokens),
            TargetKind = rawRule.TargetKind,
            NameRegex = string.IsNullOrWhiteSpace(rawRule.NameRegex) ? null : rawRule.NameRegex,
            RequiredChildFile = string.IsNullOrWhiteSpace(rawRule.RequiredChildFile) ? null : rawRule.RequiredChildFile,
            EmptyOnly = rawRule.EmptyOnly,
            GlobPatterns = combinedGlobs,
            MinAgeHours = rawRule.MinAgeHours
        };
    }

    private ResolvedToolCommandRule ResolveToolCommandRule(
        RawToolCommandRule rawRule,
        IReadOnlyDictionary<string, string> expansionTokens) =>
        new()
        {
            Id = rawRule.Id,
            Tier = ParseRuleTier(rawRule.Tier, rawRule.Id),
            Executable = rawRule.Executable,
            Arguments = rawRule.Arguments,
            BlockedByProcesses = rawRule.BlockedByProcesses.Where(name => !string.IsNullOrWhiteSpace(name)).ToList(),
            ResolvedCoveredPaths = ResolvePathList(rawRule.CoveredPaths, expansionTokens)
        };

    private ResolvedReportOnlyRule ResolveReportOnlyRule(
        RawReportOnlyRule rawRule,
        IReadOnlyDictionary<string, string> expansionTokens) =>
        new(
            rawRule.Id,
            ResolveConfiguredPath(rawRule.Path, expansionTokens),
            rawRule.Reason);

    private static RuleTier ParseRuleTier(string rawTier, string ruleId)
    {
        if (string.Equals(rawTier, "safe", StringComparison.OrdinalIgnoreCase))
        {
            return RuleTier.Safe;
        }

        if (string.Equals(rawTier, "dev", StringComparison.OrdinalIgnoreCase))
        {
            return RuleTier.Dev;
        }

        throw new InvalidDataException($"Rule '{ruleId}' has unsupported tier '{rawTier}'.");
    }

    [GeneratedRegex(@"%([A-Za-z0-9_]+)%", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentTokenRegex();
}
