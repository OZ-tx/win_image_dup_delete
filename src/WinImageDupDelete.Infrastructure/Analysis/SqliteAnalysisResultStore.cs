using Microsoft.Data.Sqlite;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Analysis;

public sealed class SqliteAnalysisResultStore : IAnalysisResultStore
{
    private const int SchemaVersion = 1;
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
                    AnalyzedAtUtcTicks INTEGER NOT NULL
                );
                PRAGMA user_version = 1;
                """;
            createCommand.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public AnalyzedFileRecord? FindByPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks
            FROM AnalyzedFiles
            WHERE Path = $path;
            """;
        command.Parameters.AddWithValue("$path", path);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new AnalyzedFileRecord(
            reader.GetString(0),
            reader.GetInt64(1),
            new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4),
            new DateTimeOffset(reader.GetInt64(5), TimeSpan.Zero));
    }

    public void Upsert(AnalyzedFileRecord record)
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

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO AnalyzedFiles (
                Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks)
            VALUES (
                $path, $fileSize, $lastModifiedUtcTicks, $sha256, $analysisMethodVersion, $analyzedAtUtcTicks)
            ON CONFLICT(Path) DO UPDATE SET
                FileSize = excluded.FileSize,
                LastModifiedUtcTicks = excluded.LastModifiedUtcTicks,
                Sha256 = excluded.Sha256,
                AnalysisMethodVersion = excluded.AnalysisMethodVersion,
                AnalyzedAtUtcTicks = excluded.AnalyzedAtUtcTicks;
            """;
        command.Parameters.AddWithValue("$path", record.Path);
        command.Parameters.AddWithValue("$fileSize", record.FileSize);
        command.Parameters.AddWithValue("$lastModifiedUtcTicks", record.LastModifiedUtc.UtcDateTime.Ticks);
        command.Parameters.AddWithValue("$sha256", (object?)record.Sha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$analysisMethodVersion", record.AnalysisMethodVersion);
        command.Parameters.AddWithValue("$analyzedAtUtcTicks", record.AnalyzedAtUtc.UtcDateTime.Ticks);
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
