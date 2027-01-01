using System.Globalization;
using Microsoft.Data.Sqlite;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Analysis;

public sealed class SqliteAnalysisResultStore : IAnalysisResultStore
{
    private const int SchemaVersion = 2;
    private readonly string _connectionString;

    public SqliteAnalysisResultStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
    }

    public string DatabasePath { get; }

    public void Initialize()
    {
        var databaseDirectory = Path.GetDirectoryName(DatabasePath);
        if (string.IsNullOrEmpty(databaseDirectory))
        {
            throw new InvalidOperationException("The database path must have a parent directory.");
        }

        Directory.CreateDirectory(databaseDirectory);

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var versionCommand = connection.CreateCommand();
        versionCommand.Transaction = transaction;
        versionCommand.CommandText = "PRAGMA user_version;";
        var currentVersion = Convert.ToInt32(versionCommand.ExecuteScalar());

        if (currentVersion > SchemaVersion)
        {
            throw new InvalidOperationException(
                $"Database schema version {currentVersion} is newer than the supported version {SchemaVersion}.");
        }

        if (currentVersion == 0)
        {
            using var createCommand = connection.CreateCommand();
            createCommand.Transaction = transaction;
            createCommand.CommandText =
                """
                CREATE TABLE AnalyzedFiles (
                    Path TEXT NOT NULL PRIMARY KEY,
                    FileSize INTEGER NOT NULL CHECK (FileSize >= 0),
                    LastModifiedUtcTicks INTEGER NOT NULL,
                    Sha256 TEXT NULL,
                    AnalysisMethodVersion INTEGER NOT NULL CHECK (AnalysisMethodVersion > 0),
                    AnalyzedAtUtcTicks INTEGER NOT NULL,
                    PerceptualHash TEXT NULL
                );
                PRAGMA user_version = 2;
                """;
            createCommand.ExecuteNonQuery();
        }
        else if (currentVersion == 1)
        {
            using var migrateCommand = connection.CreateCommand();
            migrateCommand.Transaction = transaction;
            migrateCommand.CommandText =
                "ALTER TABLE AnalyzedFiles ADD COLUMN PerceptualHash TEXT NULL; PRAGMA user_version = 2;";
            migrateCommand.ExecuteNonQuery();
        }

        using var indexCommand = connection.CreateCommand();
        indexCommand.Transaction = transaction;
        indexCommand.CommandText =
            "CREATE INDEX IF NOT EXISTS IX_AnalyzedFiles_Path_NoCase ON AnalyzedFiles (Path COLLATE NOCASE);";
        indexCommand.ExecuteNonQuery();

        transaction.Commit();
    }

    public AnalyzedFileRecord? FindByPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks, PerceptualHash
            FROM AnalyzedFiles
            WHERE Path = $path COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$path", path);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return ReadRecord(reader);
    }

    public void Upsert(AnalyzedFileRecord record)
    {
        UpsertRange([record]);
    }

    public IReadOnlyDictionary<string, AnalyzedFileRecord> FindByPaths(IReadOnlyCollection<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var result = new Dictionary<string, AnalyzedFileRecord>(StringComparer.OrdinalIgnoreCase);
        var pathArray = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        const int parameterBatchSize = 900;
        for (var batchStart = 0; batchStart < pathArray.Length; batchStart += parameterBatchSize)
        {
            var batch = pathArray.Skip(batchStart).Take(parameterBatchSize).ToArray();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            var parameterNames = new string[batch.Length];
            for (var index = 0; index < batch.Length; index++)
            {
                parameterNames[index] = $"$path{index}";
                command.Parameters.AddWithValue(parameterNames[index], batch[index]);
            }

            command.CommandText = $"""
                SELECT Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks, PerceptualHash
                FROM AnalyzedFiles
                WHERE Path COLLATE NOCASE IN ({string.Join(",", parameterNames)});
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var record = ReadRecord(reader);
                result[record.Path] = record;
            }
        }

        return result;
    }

    public void UpsertRange(IReadOnlyCollection<AnalyzedFileRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return;
        }

        foreach (var record in records)
        {
            ValidateRecord(record);
        }

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO AnalyzedFiles (
                Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks, PerceptualHash)
            VALUES (
                $path, $fileSize, $lastModifiedUtcTicks, $sha256, $analysisMethodVersion, $analyzedAtUtcTicks, $perceptualHash)
            ON CONFLICT(Path) DO UPDATE SET
                FileSize = excluded.FileSize,
                LastModifiedUtcTicks = excluded.LastModifiedUtcTicks,
                Sha256 = excluded.Sha256,
                AnalysisMethodVersion = excluded.AnalysisMethodVersion,
                AnalyzedAtUtcTicks = excluded.AnalyzedAtUtcTicks,
                PerceptualHash = excluded.PerceptualHash;
            """;
        var pathParameter = command.Parameters.Add("$path", SqliteType.Text);
        var sizeParameter = command.Parameters.Add("$fileSize", SqliteType.Integer);
        var modifiedParameter = command.Parameters.Add("$lastModifiedUtcTicks", SqliteType.Integer);
        var shaParameter = command.Parameters.Add("$sha256", SqliteType.Text);
        var methodParameter = command.Parameters.Add("$analysisMethodVersion", SqliteType.Integer);
        var analyzedParameter = command.Parameters.Add("$analyzedAtUtcTicks", SqliteType.Integer);
        var perceptualHashParameter = command.Parameters.Add("$perceptualHash", SqliteType.Text);

        foreach (var record in records)
        {
            pathParameter.Value = record.Path;
            sizeParameter.Value = record.FileSize;
            modifiedParameter.Value = record.LastModifiedUtc.UtcDateTime.Ticks;
            shaParameter.Value = (object?)record.Sha256 ?? DBNull.Value;
            methodParameter.Value = record.AnalysisMethodVersion;
            analyzedParameter.Value = record.AnalyzedAtUtc.UtcDateTime.Ticks;
            perceptualHashParameter.Value = record.PerceptualHash is ulong hash
                ? hash.ToString("X16", CultureInfo.InvariantCulture)
                : DBNull.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public int RemoveMissingUnderRoot(string rootPath, IReadOnlyCollection<string> currentPaths, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(currentPaths);
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        using (var createTemporaryTable = connection.CreateCommand())
        {
            createTemporaryTable.Transaction = transaction;
            createTemporaryTable.CommandText = "CREATE TEMP TABLE CurrentScanPaths (Path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE);";
            createTemporaryTable.ExecuteNonQuery();
        }

        using (var insertPath = connection.CreateCommand())
        {
            insertPath.Transaction = transaction;
            insertPath.CommandText = "INSERT OR IGNORE INTO CurrentScanPaths (Path) VALUES ($path);";
            var pathParameter = insertPath.Parameters.Add("$path", SqliteType.Text);
            foreach (var path in currentPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pathParameter.Value = Path.GetFullPath(path);
                insertPath.ExecuteNonQuery();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var deleteCommand = connection.CreateCommand();
        deleteCommand.Transaction = transaction;
        deleteCommand.CommandText = """
            DELETE FROM AnalyzedFiles
            WHERE (Path = $root COLLATE NOCASE OR substr(Path, 1, length($prefix)) = $prefix COLLATE NOCASE)
              AND NOT EXISTS (SELECT 1 FROM CurrentScanPaths WHERE CurrentScanPaths.Path = AnalyzedFiles.Path COLLATE NOCASE);
            """;
        deleteCommand.Parameters.AddWithValue("$root", normalizedRoot);
        deleteCommand.Parameters.AddWithValue("$prefix", rootPrefix);
        var removedCount = deleteCommand.ExecuteNonQuery();
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return removedCount;
    }

    public int DeleteAll()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM AnalyzedFiles;";
        return command.ExecuteNonQuery();
    }

    private static AnalyzedFileRecord ReadRecord(SqliteDataReader reader)
    {
        var path = reader.GetString(0);
        ulong? perceptualHash = null;
        if (!reader.IsDBNull(6))
        {
            if (!ulong.TryParse(reader.GetString(6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
            {
                throw new AnalysisCacheDataException($"分析キャッシュのpHashが不正です: {path}");
            }
            perceptualHash = hash;
        }
        return new AnalyzedFileRecord(
            path,
            reader.GetInt64(1),
            new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4),
            new DateTimeOffset(reader.GetInt64(5), TimeSpan.Zero),
            perceptualHash);
    }

    private static void ValidateRecord(AnalyzedFileRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Path);
        if (record.FileSize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(record), "File size cannot be negative.");
        }

        if (record.AnalysisMethodVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(record), "Analysis method version must be positive.");
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
