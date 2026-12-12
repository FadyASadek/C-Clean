using System.Text.RegularExpressions;
using Cclean.Config;
using Cclean.Safety;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class MultiMachineConfigTests
{
    private static readonly Dictionary<string, string> SyntheticEnvironment = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USERPROFILE"] = @"C:\Users\SyntheticUser",
        ["LOCALAPPDATA"] = @"C:\Users\SyntheticUser\AppData\Local",
        ["TEMP"] = @"C:\Users\SyntheticUser\AppData\Local\Temp",
        ["WINDIR"] = @"C:\Windows"
    };

    [Theory]
    [InlineData("FADYASHRAF", "PC", @"E:\DevCache")]
    [InlineData("fadyashraf", "PC", @"E:\DevCache")]
    [InlineData("LAPTOP", "Laptop", @"D:\DevCache")]
    [InlineData("UNKNOWN-WORKSTATION", "Default", @"D:\DevCache")]
    public void LoadProductionConfig_MachineProfileResolution_SelectsExpectedProfileAndDevCacheRoot(
        string machineName,
        string expectedProfileName,
        string expectedDevCacheRoot)
    {
        using IsolatedSandbox sandbox = new();
        ConfigLoader loader = new(new WindowsFileSystemBoundary());
        ConfigLoadContext context = ConfigLoadContext.FromDictionary(
            SyntheticEnvironment,
            machineName: machineName,
            fallbackStateDirectory: sandbox.StatePath);

        ResolvedConfig config = loader.LoadFromFile(IsolatedSandbox.FindProductionConfigPath(), context);

        Assert.Equal(expectedProfileName, config.Machine.ProfileName);
        Assert.Equal(expectedDevCacheRoot, config.Machine.DevCacheRoot, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(@"C:\", config.TargetDrive);
    }

    [Fact]
    public void LoadConfig_EnvironmentAndDevCacheTokens_ExpandCleanlyWithZeroHardcodedUserPaths()
    {
        using IsolatedSandbox sandbox = new();
        string productionConfigPath = IsolatedSandbox.FindProductionConfigPath();
        string rawProductionJson = File.ReadAllText(productionConfigPath);

        Assert.DoesNotMatch(new Regex(@"[A-Za-z]:\\{1,2}Users\\{1,2}", RegexOptions.IgnoreCase), rawProductionJson);
        Assert.DoesNotMatch(new Regex(@"[A-Za-z]:/Users/", RegexOptions.IgnoreCase), rawProductionJson);

        ConfigLoader loader = new(new WindowsFileSystemBoundary());
        ConfigLoadContext context = ConfigLoadContext.FromDictionary(
            SyntheticEnvironment,
            machineName: "FADYASHRAF",
            fallbackStateDirectory: sandbox.StatePath);

        ResolvedConfig production = loader.LoadFromFile(productionConfigPath, context);

        Assert.Equal(@"C:\Users\SyntheticUser", production.UserProfilePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(@"C:\Users\SyntheticUser\AppData\Local", production.LocalAppDataPath, StringComparer.OrdinalIgnoreCase);
        Assert.All(production.KnownScanRoots, path => Assert.DoesNotContain("%", path));
        Assert.All(production.AgeDeleteRules, rule => Assert.DoesNotContain("%", rule.ResolvedRoot));
        Assert.All(production.ToolCommandRules.SelectMany(rule => rule.ResolvedCoveredPaths),
            path => Assert.DoesNotContain("%", path));
        Assert.All(production.ReportOnlyRules, rule => Assert.DoesNotContain("%", rule.ResolvedPath));

        Assert.Contains(production.KnownScanRoots, path =>
            string.Equals(path, @"C:\Users\SyntheticUser\AppData\Local\Temp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(production.KnownScanRoots, path =>
            string.Equals(path, @"C:\Users\SyntheticUser\.gemini\antigravity-cli", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(production.ReportOnlyRules, rule =>
            string.Equals(rule.ResolvedPath, @"C:\Windows\WinSxS", StringComparison.OrdinalIgnoreCase));

        // Exercise all five supported expansion tokens including %TEMP% and %DEVCACHE%.
        string tokenConfigJson = """
            {
              "schemaVersion": 1,
              "targetDrive": "C:\\",
              "scanDepth": 2,
              "machines": {
                "FADYASHRAF": { "profileName": "PC", "devCacheRoot": "E:\\DevCache" }
              },
              "defaultMachine": { "profileName": "Default", "devCacheRoot": "D:\\DevCache" },
              "knownScanRoots": [
                "%USERPROFILE%\\.cache",
                "%LOCALAPPDATA%\\Cache",
                "%TEMP%\\scratch",
                "%WINDIR%\\Temp",
                "%DEVCACHE%\\nuget"
              ],
              "activeDevProcesses": [],
              "ageDeleteRules": [],
              "toolCommandRules": [],
              "reportOnlyRules": []
            }
            """;

        ResolvedConfig expanded = loader.LoadFromJson(tokenConfigJson, context);

        Assert.Contains(expanded.KnownScanRoots, path =>
            string.Equals(path, @"C:\Users\SyntheticUser\.cache", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expanded.KnownScanRoots, path =>
            string.Equals(path, @"C:\Users\SyntheticUser\AppData\Local\Cache", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expanded.KnownScanRoots, path =>
            string.Equals(path, @"C:\Users\SyntheticUser\AppData\Local\Temp\scratch", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expanded.KnownScanRoots, path =>
            string.Equals(path, @"C:\Windows\Temp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expanded.KnownScanRoots, path =>
            string.Equals(path, @"E:\DevCache\nuget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LoadConfig_MissingDevCacheDrive_FallsBackToFallbackStateDirectoryInsteadOfSystemDrive()
    {
        using IsolatedSandbox sandbox = new();
        char missingDriveLetter = FindUnusedDriveLetter();
        string missingDevCacheRoot = $@"{missingDriveLetter}:\DevCache";

        string configJson = $$"""
            {
              "schemaVersion": 1,
              "targetDrive": "C:\\",
              "scanDepth": 3,
              "machines": {},
              "defaultMachine": {
                "profileName": "NoSecondaryDrive",
                "devCacheRoot": "{{missingDevCacheRoot.Replace(@"\", @"\\")}}"
              },
              "knownScanRoots": [],
              "activeDevProcesses": [],
              "ageDeleteRules": [],
              "toolCommandRules": [],
              "reportOnlyRules": []
            }
            """;

        ConfigLoader loader = new(new WindowsFileSystemBoundary());
        ConfigLoadContext context = ConfigLoadContext.FromDictionary(
            SyntheticEnvironment,
            machineName: "PORTABLE-BOX",
            fallbackStateDirectory: sandbox.StatePath);

        ResolvedConfig config = loader.LoadFromJson(configJson, context);

        string expectedFallbackDb = Path.Combine(sandbox.StatePath, "cclean.db");
        Assert.Equal(expectedFallbackDb, config.DefaultDatabasePath, StringComparer.OrdinalIgnoreCase);
        Assert.False(config.DefaultDatabasePath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase));
    }

    private static char FindUnusedDriveLetter()
    {
        HashSet<char> existingDrives = DriveInfo.GetDrives()
            .Select(drive => char.ToUpperInvariant(drive.Name[0]))
            .ToHashSet();

        for (char letter = 'Z'; letter >= 'Q'; letter--)
        {
            if (!existingDrives.Contains(letter))
            {
                return letter;
            }
        }

        throw new InvalidOperationException("Could not find an unused drive letter in Q..Z.");
    }
}
