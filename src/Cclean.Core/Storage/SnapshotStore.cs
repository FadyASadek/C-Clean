using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Cclean.Storage;

public sealed class SnapshotStore
{
    private const string SchemaSql = """
        PRAGMA foreign_keys = ON;
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS snapshots (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            captured_at_utc TEXT NOT NULL,
            machine_name TEXT NOT NULL,
            root_path TEXT NOT NULL,
            source TEXT NOT NULL,
            max_depth INTEGER NOT NULL,
            total_bytes INTEGER NOT NULL,
            total_files INTEGER NOT NULL,
            total_dirs INTEGER NOT NULL,
            skipped_reparse_count INTEGER NOT NULL,
            skipped_cloud_count INTEGER NOT NULL,
            inaccessible_count INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS folder_entries (
            snapshot_id INTEGER NOT NULL,
            path TEXT NOT NULL,
            depth INTEGER NOT NULL,
            size_bytes INTEGER NOT NULL,
            file_count INTEGER NOT NULL,
            dir_count INTEGER NOT NULL,
            PRIMARY KEY (snapshot_id, path),
            FOREIGN KEY (snapshot_id) REFERENCES snapshots(id) ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS idx_folder_entries_snapshot_size
            ON folder_entries(snapshot_id, size_bytes DESC);
        """;

    private readonly string _databasePath;
    private readonly string _connectionString;

    public SnapshotStore(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Pooling = false
        }.ToString();
    }

    public string DatabasePath => _databasePath;

    public void EnsureSchema()
    {
        EnsureParentDirectoryExists();
        using SqliteConnection connection = OpenInitializedConnection();
    }

    public long SaveSnapshot(SnapshotMetadata metadata, IReadOnlyList<FolderStatRecord> folderEntries)
    {
        EnsureParentDirectoryExists();
        using SqliteConnection connection = OpenInitializedConnection();
        using SqliteTransaction transaction = connection.BeginTransaction();

        long snapshotId = InsertSnapshotHeader(connection, transaction, metadata);
        InsertFolderEntries(connection, transaction, snapshotId, folderEntries);

        transaction.Commit();
        return snapshotId;
    }

    public SnapshotRecord? GetLatestSnapshot()
    {
        IReadOnlyList<SnapshotRecord> snapshots = ListSnapshotsDescending();
        return snapshots.Count > 0 ? snapshots[0] : null;
    }

    public SnapshotRecord? GetSnapshotById(long snapshotId)
    {
        if (!File.Exists(_databasePath))
        {
            return null;
        }

        using SqliteConnection connection = OpenInitializedConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, captured_at_utc, machine_name, root_path, source, max_depth,
                   total_bytes, total_files, total_dirs,
                   skipped_reparse_count, skipped_cloud_count, inaccessible_count
            FROM snapshots
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", snapshotId);

        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadSnapshotRecord(reader) : null;
    }

    public IReadOnlyList<SnapshotRecord> ListSnapshotsDescending()
    {
        if (!File.Exists(_databasePath))
        {
            return [];
        }

        using SqliteConnection connection = OpenInitializedConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, captured_at_utc, machine_name, root_path, source, max_depth,
                   total_bytes, total_files, total_dirs,
                   skipped_reparse_count, skipped_cloud_count, inaccessible_count
            FROM snapshots
            ORDER BY id DESC;
            """;

        List<SnapshotRecord> snapshots = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            snapshots.Add(ReadSnapshotRecord(reader));
        }

        return snapshots;
    }

    public IReadOnlyList<FolderStatRecord> GetFolderEntries(long snapshotId)
    {
        if (!File.Exists(_databasePath))
        {
            return [];
        }

        using SqliteConnection connection = OpenInitializedConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, depth, size_bytes, file_count, dir_count
            FROM folder_entries
            WHERE snapshot_id = $snapshotId
            ORDER BY size_bytes DESC, path ASC;
            """;
        command.Parameters.AddWithValue("$snapshotId", snapshotId);

        List<FolderStatRecord> entries = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new FolderStatRecord(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetInt64(2),
                reader.GetInt64(3),
                reader.GetInt64(4)));
        }

        return entries;
    }

    private void EnsureParentDirectoryExists()
    {
        string? parentDirectory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }
    }

    private SqliteConnection OpenInitializedConnection()
    {
        SqliteConnection connection = new(_connectionString);
        try
        {
            connection.Open();

            using SqliteCommand schemaCommand = connection.CreateCommand();
            schemaCommand.CommandText = SchemaSql;
            schemaCommand.ExecuteNonQuery();

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static long InsertSnapshotHeader(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SnapshotMetadata metadata)
    {
        using SqliteCommand insertCommand = connection.CreateCommand();
        insertCommand.Transaction = transaction;
        insertCommand.CommandText = """
            INSERT INTO snapshots (
                captured_at_utc, machine_name, root_path, source, max_depth,
                total_bytes, total_files, total_dirs,
                skipped_reparse_count, skipped_cloud_count, inaccessible_count
            ) VALUES (
                $capturedAtUtc, $machineName, $rootPath, $source, $maxDepth,
                $totalBytes, $totalFiles, $totalDirs,
                $skippedReparseCount, $skippedCloudCount, $inaccessibleCount
            );
            SELECT last_insert_rowid();
            """;

        insertCommand.Parameters.AddWithValue("$capturedAtUtc", metadata.CapturedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        insertCommand.Parameters.AddWithValue("$machineName", metadata.MachineName);
        insertCommand.Parameters.AddWithValue("$rootPath", metadata.RootPath);
        insertCommand.Parameters.AddWithValue("$source", metadata.Source);
        insertCommand.Parameters.AddWithValue("$maxDepth", metadata.MaxDepth);
        insertCommand.Parameters.AddWithValue("$totalBytes", metadata.TotalBytes);
        insertCommand.Parameters.AddWithValue("$totalFiles", metadata.TotalFiles);
        insertCommand.Parameters.AddWithValue("$totalDirs", metadata.TotalDirs);
        insertCommand.Parameters.AddWithValue("$skippedReparseCount", metadata.SkippedReparseCount);
        insertCommand.Parameters.AddWithValue("$skippedCloudCount", metadata.SkippedCloudCount);
        insertCommand.Parameters.AddWithValue("$inaccessibleCount", metadata.InaccessibleCount);

        object? scalarId = insertCommand.ExecuteScalar();
        return Convert.ToInt64(scalarId, CultureInfo.InvariantCulture);
    }

    private static void InsertFolderEntries(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long snapshotId,
        IReadOnlyList<FolderStatRecord> folderEntries)
    {
        using SqliteCommand entryCommand = connection.CreateCommand();
        entryCommand.Transaction = transaction;
        entryCommand.CommandText = """
            INSERT OR REPLACE INTO folder_entries (
                snapshot_id, path, depth, size_bytes, file_count, dir_count
            ) VALUES (
                $snapshotId, $path, $depth, $sizeBytes, $fileCount, $dirCount
            );
            """;

        SqliteParameter snapshotParam = entryCommand.Parameters.Add("$snapshotId", SqliteType.Integer);
        SqliteParameter pathParam = entryCommand.Parameters.Add("$path", SqliteType.Text);
        SqliteParameter depthParam = entryCommand.Parameters.Add("$depth", SqliteType.Integer);
        SqliteParameter sizeParam = entryCommand.Parameters.Add("$sizeBytes", SqliteType.Integer);
        SqliteParameter fileCountParam = entryCommand.Parameters.Add("$fileCount", SqliteType.Integer);
        SqliteParameter dirCountParam = entryCommand.Parameters.Add("$dirCount", SqliteType.Integer);

        snapshotParam.Value = snapshotId;
        entryCommand.Prepare();

        foreach (FolderStatRecord entry in folderEntries)
        {
            pathParam.Value = entry.Path;
            depthParam.Value = entry.Depth;
            sizeParam.Value = entry.SizeBytes;
            fileCountParam.Value = entry.FileCount;
            dirCountParam.Value = entry.DirCount;
            entryCommand.ExecuteNonQuery();
        }
    }

    private static SnapshotRecord ReadSnapshotRecord(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            CapturedAtUtc = DateTime.Parse(
                reader.GetString(1),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind).ToUniversalTime(),
            MachineName = reader.GetString(2),
            RootPath = reader.GetString(3),
            Source = reader.GetString(4),
            MaxDepth = reader.GetInt32(5),
            TotalBytes = reader.GetInt64(6),
            TotalFiles = reader.GetInt64(7),
            TotalDirs = reader.GetInt64(8),
            SkippedReparseCount = reader.GetInt32(9),
            SkippedCloudCount = reader.GetInt32(10),
            InaccessibleCount = reader.GetInt32(11)
        };
}
