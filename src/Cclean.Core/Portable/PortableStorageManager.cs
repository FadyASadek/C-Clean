using System.Globalization;
using System.Text;
using System.Text.Json;
using Cclean.Serialization;

namespace Cclean.Portable;

public sealed class PortableStorageManager
{
    private const string DataFolderName = "C-Clean-Data";
    private const string SettingsFileName = "settings.json";
    private const string LogsFolderName = "logs";
    private const int CurrentSettingsSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private PortableSettings? _inMemorySettings;
    private bool _settingsReadOnlyFallback;
    private bool _auditReadOnlyFallback;

    public PortableStorageManager(string? portableRootDirectory = null)
    {
        PortableRootDirectory = ResolvePortableRootDirectory(portableRootDirectory);
        DataDirectory = Path.Combine(PortableRootDirectory, DataFolderName);
        SettingsFilePath = Path.Combine(DataDirectory, SettingsFileName);
        LogsDirectory = Path.Combine(DataDirectory, LogsFolderName);
    }

    public string PortableRootDirectory { get; }

    public string DataDirectory { get; }

    public string SettingsFilePath { get; }

    public string LogsDirectory { get; }

    public bool IsReadOnlyFallback => _settingsReadOnlyFallback || _auditReadOnlyFallback;

    public PortableSettings LoadSettings(string systemUiLanguageCode)
    {
        if (_settingsReadOnlyFallback && _inMemorySettings is not null)
        {
            return _inMemorySettings;
        }

        PortableSettings? diskSettings = ReadSettingsFromDiskOrNull(systemUiLanguageCode);
        if (diskSettings is not null)
        {
            _inMemorySettings = diskSettings;
            return diskSettings;
        }

        return _inMemorySettings ?? CreateDefaultSettings(systemUiLanguageCode);
    }

    public bool TrySaveSettings(PortableSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _inMemorySettings = settings;
        string serializedSettings = JsonSerializer.Serialize(settings, CcleanJsonContext.Default.PortableSettings);

        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(SettingsFilePath, serializedSettings, Utf8WithoutBom);
            _settingsReadOnlyFallback = false;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _settingsReadOnlyFallback = true;
            return false;
        }
    }

    public string? TrySaveAuditReport(PortableCleanAuditReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        string serializedReport = JsonSerializer.Serialize(report, CcleanJsonContext.Default.PortableCleanAuditReport);
        string timestamp = report.CleanedAtUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string baseFileName = $"audit-{timestamp}";

        try
        {
            Directory.CreateDirectory(LogsDirectory);
            (FileStream stream, string auditPath) = OpenUniqueAuditFile(baseFileName);
            using (stream)
            using (StreamWriter writer = new(stream, Utf8WithoutBom))
            {
                writer.Write(serializedReport);
            }

            _auditReadOnlyFallback = false;
            return auditPath;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _auditReadOnlyFallback = true;
            return null;
        }
    }

    private static string ResolvePortableRootDirectory(string? portableRootDirectory)
    {
        if (!string.IsNullOrWhiteSpace(portableRootDirectory))
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(portableRootDirectory.Trim()));
        }

        string? processDirectory = string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? null
            : Path.GetDirectoryName(Environment.ProcessPath);
        string resolvedDirectory = string.IsNullOrWhiteSpace(processDirectory)
            ? AppContext.BaseDirectory
            : processDirectory;

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolvedDirectory));
    }

    private PortableSettings? ReadSettingsFromDiskOrNull(string systemUiLanguageCode)
    {
        if (!File.Exists(SettingsFilePath))
        {
            return null;
        }

        try
        {
            string rawJson = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
            PortableSettings? deserialized = JsonSerializer.Deserialize(rawJson, CcleanJsonContext.Default.PortableSettings);
            return deserialized is null
                ? null
                : NormalizeLoadedSettings(deserialized, systemUiLanguageCode);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static PortableSettings NormalizeLoadedSettings(
        PortableSettings loadedSettings,
        string systemUiLanguageCode)
    {
        PortableLanguage resolvedLanguage = PortableLanguageParser.Resolve(
            loadedSettings.LanguageCode,
            systemUiLanguageCode);

        return new PortableSettings
        {
            SchemaVersion = loadedSettings.SchemaVersion > 0
                ? loadedSettings.SchemaVersion
                : CurrentSettingsSchemaVersion,
            LanguageCode = PortableLanguageParser.ToCode(resolvedLanguage)
        };
    }

    private static PortableSettings CreateDefaultSettings(string systemUiLanguageCode) =>
        new()
        {
            SchemaVersion = CurrentSettingsSchemaVersion,
            LanguageCode = PortableLanguageParser.ToCode(
                PortableLanguageParser.Resolve(null, systemUiLanguageCode))
        };

    private (FileStream Stream, string AuditPath) OpenUniqueAuditFile(string baseFileName)
    {
        for (int suffix = 0; ; suffix++)
        {
            string candidatePath = BuildAuditFilePath(baseFileName, suffix);
            if (File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                FileStream stream = new(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return (stream, candidatePath);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                // Another writer created this candidate between File.Exists and FileMode.CreateNew; retry next suffix.
            }
        }
    }

    private string BuildAuditFilePath(string baseFileName, int suffix)
    {
        string fileName = suffix == 0
            ? $"{baseFileName}.json"
            : $"{baseFileName}-{suffix}.json";
        return Path.Combine(LogsDirectory, fileName);
    }
}
