using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cclean.Portable;
using Cclean.Serialization;
using Cclean.Tests.TestSupport;
using Xunit;

namespace Cclean.Tests;

public sealed class PortableStorageAndLocalizationTests
{
    private const char LeftToRightIsolate = '\u2066';
    private const char PopDirectionalIsolate = '\u2069';

    private static readonly DateTime FixedAuditTimestampUtc = new(2026, 6, 15, 12, 30, 45, DateTimeKind.Utc);
    private static readonly Regex FormatPlaceholderRegex = new(
        @"(?<!\{)\{(\d+)(?:,[^:}]+)?(?::([^}]+))?\}(?!\})",
        RegexOptions.Compiled);
    private static readonly Regex DriveRootRegex = new(@"[A-Za-z]:\\", RegexOptions.Compiled);

    [Fact]
    public void LocalizationCatalog_AllPortableTextKeys_HaveParityAndNonEmptyValuesInEnglishAndArabic()
    {
        HashSet<string> declaredKeys = typeof(PortableTextKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(declaredKeys);
        Assert.True(declaredKeys.SetEquals(LocalizationCatalog.English.Keys));
        Assert.True(declaredKeys.SetEquals(LocalizationCatalog.Arabic.Keys));
        Assert.True(new HashSet<string>(LocalizationCatalog.English.Keys, StringComparer.Ordinal)
            .SetEquals(LocalizationCatalog.Arabic.Keys));

        foreach (string key in declaredKeys)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(LocalizationCatalog.Get(PortableLanguage.English, key)),
                $"English value for '{key}' must not be null or whitespace.");
            Assert.False(
                string.IsNullOrWhiteSpace(LocalizationCatalog.Get(PortableLanguage.Arabic, key)),
                $"Arabic value for '{key}' must not be null or whitespace.");
        }
    }

    [Fact]
    public void LocalizationCatalog_FormatPlaceholders_MatchIdenticallyBetweenLanguagesAndFormatCleanly()
    {
        int formatKeyCount = 0;

        foreach ((string key, string englishTemplate) in LocalizationCatalog.English)
        {
            string arabicTemplate = LocalizationCatalog.Arabic[key];
            List<string> englishPlaceholders = ExtractSortedPlaceholders(englishTemplate);
            List<string> arabicPlaceholders = ExtractSortedPlaceholders(arabicTemplate);

            Assert.Equal(englishPlaceholders, arabicPlaceholders);

            if (englishPlaceholders.Count == 0)
            {
                continue;
            }

            formatKeyCount++;
            object[] sampleArgs = BuildDummyFormatArguments(englishTemplate);

            string formattedEnglish = LocalizationCatalog.Format(PortableLanguage.English, key, sampleArgs);
            string formattedArabic = LocalizationCatalog.Format(PortableLanguage.Arabic, key, sampleArgs);

            Assert.False(string.IsNullOrWhiteSpace(formattedEnglish));
            Assert.False(string.IsNullOrWhiteSpace(formattedArabic));
            Assert.Empty(FormatPlaceholderRegex.Matches(formattedEnglish));
            Assert.Empty(FormatPlaceholderRegex.Matches(formattedArabic));
        }

        Assert.True(formatKeyCount > 0);
    }

    [Fact]
    public void LocalizationCatalog_ArabicDriveRootMentions_AreIsolatedWithUnicodeLriAndPdi()
    {
        HashSet<string> observedDriveRoots = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string key, string arabicValue) in LocalizationCatalog.Arabic)
        {
            foreach (Match match in DriveRootRegex.Matches(arabicValue))
            {
                observedDriveRoots.Add(match.Value);

                bool hasLeadingLri = match.Index > 0 && arabicValue[match.Index - 1] == LeftToRightIsolate;
                bool hasTrailingPdi = match.Index + match.Length < arabicValue.Length
                    && arabicValue[match.Index + match.Length] == PopDirectionalIsolate;

                Assert.True(
                    hasLeadingLri && hasTrailingPdi,
                    $"Arabic localization key '{key}' has unisolated drive root '{match.Value}': {arabicValue}");
            }
        }

        Assert.Contains(@"C:\", observedDriveRoots);
        Assert.Contains(@"D:\", observedDriveRoots);
        Assert.Contains(@"E:\", observedDriveRoots);
    }

    [Theory]
    [InlineData(PortableLanguage.English)]
    [InlineData(PortableLanguage.Arabic)]
    public void LocalizationCatalog_UnknownKey_ThrowsKeyNotFoundException(PortableLanguage language)
    {
        Assert.Throws<KeyNotFoundException>(() => LocalizationCatalog.Get(language, "Unknown.Localization.Key"));
    }

    [Theory]
    [InlineData("ar", "en-US", PortableLanguage.Arabic)]
    [InlineData("en", "ar-EG", PortableLanguage.English)]
    [InlineData("  AR-EG  ", "en-US", PortableLanguage.Arabic)]
    [InlineData(null, "ar-SA", PortableLanguage.Arabic)]
    [InlineData("", "ar-EG", PortableLanguage.Arabic)]
    [InlineData("invalid", "ar", PortableLanguage.Arabic)]
    [InlineData(null, "fr-FR", PortableLanguage.English)]
    [InlineData("invalid", "de-DE", PortableLanguage.English)]
    [InlineData(null, null, PortableLanguage.English)]
    public void PortableLanguageParser_Resolve_AppliesSavedOverrideAndFallsBackCleanly(
        string? savedCode,
        string? systemUiCode,
        PortableLanguage expectedLanguage)
    {
        PortableLanguage resolved = PortableLanguageParser.Resolve(savedCode, systemUiCode);

        Assert.Equal(expectedLanguage, resolved);
    }

    [Fact]
    public void PortableStorageManager_WritableUsbRoot_RoundTripsSettingsAndCollisionSafeAuditsWithoutBomOrSystemDriveWrites()
    {
        using IsolatedSandbox sandbox = new();
        string usbRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "usb-drive"));
        PortableStorageManager storage = new(usbRoot);

        string expectedDataDir = Path.Combine(usbRoot, "C-Clean-Data");
        string expectedSettingsPath = Path.Combine(expectedDataDir, "settings.json");
        string expectedLogsDir = Path.Combine(expectedDataDir, "logs");

        Assert.Equal(expectedDataDir, storage.DataDirectory);
        Assert.Equal(expectedSettingsPath, storage.SettingsFilePath);
        Assert.Equal(expectedLogsDir, storage.LogsDirectory);
        AssertNotOnSystemDrive(storage.PortableRootDirectory);
        AssertNotOnSystemDrive(storage.DataDirectory);
        AssertNotOnSystemDrive(storage.SettingsFilePath);
        AssertNotOnSystemDrive(storage.LogsDirectory);

        PortableSettings savedSettings = new() { SchemaVersion = 1, LanguageCode = "ar" };
        Assert.True(storage.TrySaveSettings(savedSettings));
        Assert.False(storage.IsReadOnlyFallback);
        Assert.True(File.Exists(expectedSettingsPath));
        AssertUtf8WithoutBom(expectedSettingsPath);

        PortableSettings reloadedFromDisk = new PortableStorageManager(usbRoot).LoadSettings("en-US");
        Assert.Equal(1, reloadedFromDisk.SchemaVersion);
        Assert.Equal("ar", reloadedFromDisk.LanguageCode);

        PortableCleanAuditReport firstReport = CreateSampleAuditReport(FixedAuditTimestampUtc, bytesFreed: 1_024, deletedCount: 2);
        PortableCleanAuditReport secondReport = CreateSampleAuditReport(FixedAuditTimestampUtc, bytesFreed: 2_048, deletedCount: 4);
        PortableCleanAuditReport thirdReport = CreateSampleAuditReport(FixedAuditTimestampUtc, bytesFreed: 4_096, deletedCount: 8);

        string? firstAuditPath = storage.TrySaveAuditReport(firstReport);
        string? secondAuditPath = storage.TrySaveAuditReport(secondReport);
        string? thirdAuditPath = storage.TrySaveAuditReport(thirdReport);

        Assert.Equal(Path.Combine(expectedLogsDir, "audit-20260615-123045.json"), firstAuditPath);
        Assert.Equal(Path.Combine(expectedLogsDir, "audit-20260615-123045-1.json"), secondAuditPath);
        Assert.Equal(Path.Combine(expectedLogsDir, "audit-20260615-123045-2.json"), thirdAuditPath);
        Assert.False(storage.IsReadOnlyFallback);

        (string Path, long ExpectedBytes, int ExpectedDeleted)[] savedAudits =
        [
            (firstAuditPath!, 1_024, 2),
            (secondAuditPath!, 2_048, 4),
            (thirdAuditPath!, 4_096, 8)
        ];

        foreach ((string auditPath, long expectedBytes, int expectedDeleted) in savedAudits)
        {
            AssertNotOnSystemDrive(auditPath);
            Assert.True(File.Exists(auditPath));
            AssertUtf8WithoutBom(auditPath);

            PortableCleanAuditReport? deserialized = JsonSerializer.Deserialize(
                File.ReadAllText(auditPath),
                CcleanJsonContext.Default.PortableCleanAuditReport);
            Assert.NotNull(deserialized);
            Assert.Equal(1, deserialized.SchemaVersion);
            Assert.Equal("GUEST-PC", deserialized.MachineName);
            Assert.Equal(@"C:\", deserialized.TargetDrive);
            Assert.Equal(expectedBytes, deserialized.TotalBytesFreed);
            Assert.Equal(expectedDeleted, deserialized.TotalDeletedCount);
            PortableCategoryAuditEntry outcome = Assert.Single(deserialized.CategoryOutcomes);
            Assert.Equal(PortableCategoryIds.TempFiles, outcome.CategoryId);
            Assert.Equal(PortableCategoryCleanStatus.Cleaned, outcome.Status);
        }
    }

    [Theory]
    [InlineData("{ not valid json", "ar-SA", "ar")]
    [InlineData("{ not valid json", "fr-FR", "en")]
    [InlineData("null", "ar-EG", "ar")]
    [InlineData("{\"schemaVersion\":0,\"languageCode\":\"invalid\"}", "ar-SA", "ar")]
    public void PortableStorageManager_CorruptOrInvalidSettingsJson_FallsBackToSystemUiLanguageWithoutThrowing(
        string corruptContents,
        string systemUiLanguageCode,
        string expectedLanguageCode)
    {
        using IsolatedSandbox sandbox = new();
        string usbRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "corrupt-usb"));
        sandbox.CreateFile(Path.Combine(usbRoot, "C-Clean-Data", "settings.json"), corruptContents);

        PortableStorageManager storage = new(usbRoot);
        PortableSettings loaded = storage.LoadSettings(systemUiLanguageCode);

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal(expectedLanguageCode, loaded.LanguageCode);
    }

    [Fact]
    public void PortableStorageManager_WriteBlockedUsbRoot_EntersReadOnlyFallbackAndKeepsSettingsInMemory()
    {
        using IsolatedSandbox sandbox = new();
        string usbRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "write-blocked-usb"));
        string blockingFile = sandbox.CreateFile(Path.Combine(usbRoot, "C-Clean-Data"), "write-blocked-marker");

        PortableStorageManager storage = new(usbRoot);
        AssertNotOnSystemDrive(storage.DataDirectory);

        bool settingsSaved = storage.TrySaveSettings(new PortableSettings { SchemaVersion = 1, LanguageCode = "ar" });
        Assert.False(settingsSaved);
        Assert.True(storage.IsReadOnlyFallback);

        PortableSettings inMemorySettings = storage.LoadSettings("en-US");
        Assert.Equal("ar", inMemorySettings.LanguageCode);

        string? auditPath = storage.TrySaveAuditReport(
            CreateSampleAuditReport(FixedAuditTimestampUtc, bytesFreed: 512, deletedCount: 1));
        Assert.Null(auditPath);
        Assert.True(storage.IsReadOnlyFallback);
        Assert.False(Directory.Exists(storage.DataDirectory));
        Assert.Equal("write-blocked-marker", File.ReadAllText(blockingFile));
    }

    [Fact]
    public void PortableStorageManager_ReadOnlySettingsFile_PreservesInMemoryLanguageOverStaleDiskFile()
    {
        using IsolatedSandbox sandbox = new();
        string usbRoot = sandbox.CreateDirectory(Path.Combine(sandbox.RootPath, "readonly-settings-usb"));
        PortableStorageManager storage = new(usbRoot);

        Assert.True(storage.TrySaveSettings(new PortableSettings { SchemaVersion = 1, LanguageCode = "en" }));
        File.SetAttributes(storage.SettingsFilePath, FileAttributes.ReadOnly);

        bool updatedSaved = storage.TrySaveSettings(new PortableSettings { SchemaVersion = 1, LanguageCode = "ar" });

        Assert.False(updatedSaved);
        Assert.True(storage.IsReadOnlyFallback);
        Assert.Equal("ar", storage.LoadSettings("en-US").LanguageCode);
        Assert.Contains("\"en\"", File.ReadAllText(storage.SettingsFilePath));
        AssertNotOnSystemDrive(storage.SettingsFilePath);
    }

    private static List<string> ExtractSortedPlaceholders(string template) =>
        FormatPlaceholderRegex.Matches(template)
            .Select(match => match.Value)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

    private static object[] BuildDummyFormatArguments(string template)
    {
        MatchCollection matches = FormatPlaceholderRegex.Matches(template);
        int maxIndex = matches.Max(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        object[] args = new object[maxIndex + 1];

        for (int index = 0; index < args.Length; index++)
        {
            args[index] = "SampleValue";
        }

        foreach (Match match in matches)
        {
            int argIndex = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (match.Groups[2].Success && !string.IsNullOrEmpty(match.Groups[2].Value))
            {
                args[argIndex] = 1_234L;
            }
        }

        return args;
    }

    private static PortableCleanAuditReport CreateSampleAuditReport(
        DateTime cleanedAtUtc,
        long bytesFreed,
        int deletedCount) =>
        new()
        {
            SchemaVersion = 1,
            CleanedAtUtc = cleanedAtUtc,
            MachineName = "GUEST-PC",
            TargetDrive = @"C:\",
            WasElevated = false,
            TotalBytesFreed = bytesFreed,
            FreeSpaceBeforeBytes = 100_000_000_000L,
            FreeSpaceAfterBytes = 100_000_000_000L + bytesFreed,
            TotalDeletedCount = deletedCount,
            TotalLockedSkippedCount = 0,
            TotalGuardrailRejectedCount = 0,
            CategoryOutcomes =
            [
                new PortableCategoryAuditEntry
                {
                    CategoryId = PortableCategoryIds.TempFiles,
                    Status = PortableCategoryCleanStatus.Cleaned,
                    BytesFreed = bytesFreed,
                    DeletedCount = deletedCount,
                    LockedSkippedCount = 0,
                    GuardrailRejectedCount = 0,
                    Details = $"Deleted {deletedCount} item(s)."
                }
            ]
        };

    private static void AssertUtf8WithoutBom(string filePath)
    {
        byte[] rawBytes = File.ReadAllBytes(filePath);
        Assert.True(rawBytes.Length > 0);
        bool hasUtf8Bom = rawBytes.Length >= 3
            && rawBytes[0] == 0xEF
            && rawBytes[1] == 0xBB
            && rawBytes[2] == 0xBF;
        Assert.False(hasUtf8Bom, $"File '{filePath}' must be encoded as UTF-8 without BOM.");
    }

    private static void AssertNotOnSystemDrive(string path) =>
        Assert.False(
            path.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("C:/", StringComparison.OrdinalIgnoreCase),
            $"Portable storage path must never target C:\\: '{path}'.");
}
