using System.Globalization;
using System.Text;
using Cclean.Safety;
using Cclean.Storage;

namespace Cclean.Scanning;

public sealed record WizTreeImportRequest(
    string RootPath,
    int MaxDepth,
    IReadOnlyList<string> KnownScanRoots,
    string MachineName);

public sealed class WizTreeCsvImporter
{
    public const string WizTreeSource = "wiztree-csv";

    private readonly TimeProvider _timeProvider;

    public WizTreeCsvImporter(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public ScanOutcome ImportFromFile(string csvPath, WizTreeImportRequest request)
    {
        if (!File.Exists(csvPath))
        {
            throw new FileNotFoundException($"WizTree CSV file not found: {csvPath}", csvPath);
        }

        using StreamReader reader = new(csvPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ImportFromReader(reader, request);
    }

    public ScanOutcome ImportFromReader(TextReader reader, WizTreeImportRequest request)
    {
        string normalizedRoot = NormalizeImportRoot(request.RootPath);
        HashSet<string> alwaysTrackPaths = FilesystemScanner.BuildTrackedKnownRootAncestors(
            normalizedRoot,
            request.KnownScanRoots);

        CsvColumnLayout columnLayout = ReadHeaderLayout(reader);
        WizTreeRowFilter rowFilter = new(columnLayout, normalizedRoot, request.MaxDepth, alwaysTrackPaths);
        Dictionary<string, FolderStatRecord> importedEntries = ReadDirectoryRows(reader, rowFilter);

        List<FolderStatRecord> orderedEntries = importedEntries.Values
            .OrderByDescending(entry => entry.SizeBytes)
            .ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        (long totalBytes, long totalFiles, long totalDirs) = SummarizeRootTotals(orderedEntries, normalizedRoot);

        SnapshotMetadata metadata = new()
        {
            CapturedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            MachineName = request.MachineName,
            RootPath = normalizedRoot,
            Source = WizTreeSource,
            MaxDepth = request.MaxDepth,
            TotalBytes = totalBytes,
            TotalFiles = totalFiles,
            TotalDirs = totalDirs,
            SkippedReparseCount = 0,
            SkippedCloudCount = 0,
            InaccessibleCount = 0
        };

        return new ScanOutcome(metadata, orderedEntries);
    }

    private static CsvColumnLayout ReadHeaderLayout(TextReader reader)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string cleaned = line.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            IReadOnlyList<string> fields = ParseCsvFields(cleaned);
            CsvColumnLayout? layout = TryBuildColumnLayout(fields);
            if (layout is not null)
            {
                return layout;
            }
        }

        throw new InvalidDataException("WizTree CSV header containing 'File Name' and 'Size' columns was not found.");
    }

    private static CsvColumnLayout? TryBuildColumnLayout(IReadOnlyList<string> headerFields)
    {
        int fileNameIndex = -1;
        int sizeIndex = -1;
        int filesIndex = -1;
        int foldersIndex = -1;
        int attributesIndex = -1;

        for (int index = 0; index < headerFields.Count; index++)
        {
            switch (headerFields[index].Trim().ToLowerInvariant())
            {
                case "file name":
                    fileNameIndex = index;
                    break;
                case "size":
                    sizeIndex = index;
                    break;
                case "files":
                    filesIndex = index;
                    break;
                case "folders":
                    foldersIndex = index;
                    break;
                case "attributes":
                    attributesIndex = index;
                    break;
            }
        }

        return fileNameIndex >= 0 && sizeIndex >= 0
            ? new CsvColumnLayout(fileNameIndex, sizeIndex, filesIndex, foldersIndex, attributesIndex)
            : null;
    }

    private static Dictionary<string, FolderStatRecord> ReadDirectoryRows(TextReader reader, WizTreeRowFilter rowFilter)
    {
        Dictionary<string, FolderStatRecord> entriesByPath = new(StringComparer.OrdinalIgnoreCase);
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            FolderStatRecord? parsedRow = TryParseDirectoryRow(line, rowFilter);
            if (parsedRow is not null)
            {
                entriesByPath[parsedRow.Path] = parsedRow;
            }
        }

        return entriesByPath;
    }

    private static FolderStatRecord? TryParseDirectoryRow(string csvLine, WizTreeRowFilter rowFilter)
    {
        CsvColumnLayout layout = rowFilter.Layout;
        IReadOnlyList<string> fields = ParseCsvFields(csvLine);
        if (fields.Count <= Math.Max(layout.FileNameIndex, layout.SizeIndex))
        {
            return null;
        }

        string rawPath = fields[layout.FileNameIndex].Trim();
        long foldersCount = ParseOptionalInt64(fields, layout.FoldersIndex) ?? 0;
        int? rawAttributes = ParseOptionalInt32(fields, layout.AttributesIndex);

        if (string.IsNullOrEmpty(rawPath) || !IsDirectoryRow(rawPath, foldersCount, rawAttributes))
        {
            return null;
        }

        string normalizedPath = PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(rawPath);
        int depth = PathNormalization.ComputeDepthRelativeToRoot(normalizedPath, rowFilter.NormalizedRoot);
        if (depth < 0 || (depth > rowFilter.MaxDepth && !rowFilter.AlwaysTrackPaths.Contains(normalizedPath)))
        {
            return null;
        }

        if (!long.TryParse(fields[layout.SizeIndex].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long sizeBytes))
        {
            return null;
        }

        long filesCount = ParseOptionalInt64(fields, layout.FilesIndex) ?? 0;
        return new FolderStatRecord(normalizedPath, depth, sizeBytes, filesCount, foldersCount);
    }

    private static bool IsDirectoryRow(string rawPath, long foldersCount, int? rawAttributes) =>
        rawPath.EndsWith('\\')
        || rawPath.EndsWith('/')
        || foldersCount > 0
        || (rawAttributes.HasValue && FileAttributeFlags.IsDirectory(rawAttributes.Value));

    private static long? ParseOptionalInt64(IReadOnlyList<string> fields, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= fields.Count)
        {
            return null;
        }

        return long.TryParse(fields[columnIndex].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : null;
    }

    private static int? ParseOptionalInt32(IReadOnlyList<string> fields, int columnIndex)
    {
        long? parsed = ParseOptionalInt64(fields, columnIndex);
        return parsed.HasValue ? unchecked((int)parsed.Value) : null;
    }

    private static (long TotalBytes, long TotalFiles, long TotalDirs) SummarizeRootTotals(
        IReadOnlyList<FolderStatRecord> entries,
        string normalizedRoot)
    {
        FolderStatRecord? rootEntry = entries.FirstOrDefault(
            entry => string.Equals(entry.Path, normalizedRoot, StringComparison.OrdinalIgnoreCase));

        if (rootEntry is not null)
        {
            return (rootEntry.SizeBytes, rootEntry.FileCount, rootEntry.DirCount);
        }

        if (entries.Count == 0)
        {
            return (0, 0, 0);
        }

        int shallowestDepth = entries.Min(entry => entry.Depth);
        long bytes = 0;
        long files = 0;
        long dirs = 0;

        foreach (FolderStatRecord entry in entries)
        {
            if (entry.Depth == shallowestDepth)
            {
                bytes += entry.SizeBytes;
                files += entry.FileCount;
                dirs += entry.DirCount + 1;
            }
        }

        return (bytes, files, dirs);
    }

    private static string NormalizeImportRoot(string rawRoot)
    {
        string trimmed = rawRoot.Trim().Replace('/', '\\');
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return PathNormalization.NormalizeDriveRoot(trimmed);
        }

        return PathNormalization.TrimTrailingSeparatorUnlessDriveRoot(Path.GetFullPath(trimmed));
    }

    public static IReadOnlyList<string> ParseCsvFields(string csvLine)
    {
        List<string> fields = [];
        StringBuilder currentField = new();
        bool inQuotes = false;

        for (int index = 0; index < csvLine.Length; index++)
        {
            char currentChar = csvLine[index];
            if (inQuotes)
            {
                inQuotes = ConsumeQuotedCharacter(csvLine, ref index, currentField);
                continue;
            }

            if (currentChar == '"')
            {
                inQuotes = true;
            }
            else if (currentChar == ',')
            {
                fields.Add(currentField.ToString());
                currentField.Clear();
            }
            else
            {
                currentField.Append(currentChar);
            }
        }

        fields.Add(currentField.ToString());
        return fields;
    }

    private static bool ConsumeQuotedCharacter(string csvLine, ref int index, StringBuilder currentField)
    {
        if (csvLine[index] != '"')
        {
            currentField.Append(csvLine[index]);
            return true;
        }

        if (index + 1 < csvLine.Length && csvLine[index + 1] == '"')
        {
            currentField.Append('"');
            index++;
            return true;
        }

        return false;
    }

    private sealed record CsvColumnLayout(
        int FileNameIndex,
        int SizeIndex,
        int FilesIndex,
        int FoldersIndex,
        int AttributesIndex);

    private sealed record WizTreeRowFilter(
        CsvColumnLayout Layout,
        string NormalizedRoot,
        int MaxDepth,
        HashSet<string> AlwaysTrackPaths);
}
