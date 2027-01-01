using Microsoft.Data.Sqlite;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SqliteAnalysisBackupServiceTests
{
    [Fact]
    public void CreateBackup_CreatesIndependentRestorableSnapshotsWithoutChangingSource()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        using (var source = Open(databasePath, SqliteOpenMode.ReadWriteCreate))
        {
            Execute(source, "CREATE TABLE items (value TEXT NOT NULL); INSERT INTO items VALUES ('first');");
        }

        var service = new SqliteAnalysisBackupService(databasePath);
        var timestamp = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var firstBackup = service.CreateBackup(timestamp);
        using (var source = Open(databasePath, SqliteOpenMode.ReadWrite))
        {
            Execute(source, "INSERT INTO items VALUES ('second');");
        }

        var secondBackup = service.CreateBackup(timestamp);
        Assert.Equal(Path.Combine(directory.Path, "Backups"), service.BackupDirectory);
        Assert.NotEqual(firstBackup, secondBackup);
        Assert.Equal(service.BackupDirectory, Path.GetDirectoryName(firstBackup));
        Assert.Equal(1L, CountRows(firstBackup));
        Assert.Equal(2L, CountRows(secondBackup));
        Assert.Equal(2L, CountRows(databasePath));

        using (var backup = Open(firstBackup, SqliteOpenMode.ReadWrite))
        {
            Execute(backup, "DELETE FROM items;");
        }

        Assert.Equal(2L, CountRows(databasePath));
        Assert.Equal(2L, CountRows(secondBackup));
        var restoredPath = Path.Combine(directory.Path, "restored.db");
        File.Copy(secondBackup, restoredPath);
        Assert.Equal(2L, CountRows(restoredPath));
        Assert.Equal(2, Directory.GetFiles(service.BackupDirectory, "*.db").Length);
        Assert.Empty(Directory.GetFiles(service.BackupDirectory, "*.tmp"));
    }

    [Fact]
    public void CreateBackup_RetainsRecordsAfterLiveCacheIsCleared()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        var store = new SqliteAnalysisResultStore(databasePath);
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        var record = new AnalyzedFileRecord(Path.Combine(directory.Path, "image.jpg"), 42, now, "sha", 1, now, 123);
        store.Upsert(record);

        var backupPath = new SqliteAnalysisBackupService(databasePath).CreateBackup(now);
        Assert.Equal(1, store.DeleteAll());

        using var backup = Open(backupPath, SqliteOpenMode.ReadOnly);
        using var command = backup.CreateCommand();
        command.CommandText = "SELECT Sha256, PerceptualHash FROM AnalyzedFiles WHERE Path = $path;";
        command.Parameters.AddWithValue("$path", record.Path);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("sha", reader.GetString(0));
        Assert.Equal("000000000000007B", reader.GetString(1));
        Assert.False(reader.Read());
        Assert.Null(store.FindByPath(record.Path));
    }

    [Fact]
    public void CreateBackup_IncludesCommittedUncheckpointedWalChanges()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        using var source = Open(databasePath, SqliteOpenMode.ReadWriteCreate);
        Execute(source, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE items (value TEXT NOT NULL);");
        Execute(source, "PRAGMA wal_checkpoint(TRUNCATE);");
        Execute(source, "INSERT INTO items VALUES ('only in wal');");
        Assert.True(new FileInfo(databasePath + "-wal").Length > 0);

        var backup = new SqliteAnalysisBackupService(databasePath).CreateBackup(DateTimeOffset.UtcNow);

        Assert.Equal(1L, CountRows(backup));
        Assert.Equal(1L, CountRows(databasePath));
    }

    [Fact]
    public void CreateBackup_MissingSourceFailsWithoutCreatingDatabaseOrBackup()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "missing.db");
        var service = new SqliteAnalysisBackupService(databasePath);

        Assert.Throws<FileNotFoundException>(() => service.CreateBackup(DateTimeOffset.UtcNow));
        Assert.False(File.Exists(databasePath));
        Assert.False(Directory.Exists(service.BackupDirectory));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(512)]
    public void CreateBackup_InvalidSourceFailsWithoutLeavingBackupOrRemovingExistingFiles(int length)
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "invalid.db");
        File.WriteAllBytes(databasePath, new byte[length]);
        var service = new SqliteAnalysisBackupService(databasePath);
        Directory.CreateDirectory(service.BackupDirectory);
        var existing = Path.Combine(service.BackupDirectory, "existing.db");
        var existingTemporary = Path.Combine(service.BackupDirectory, "existing.db.tmp");
        File.WriteAllText(existing, "keep backup");
        File.WriteAllText(existingTemporary, "keep temporary");

        if (length == 0)
        {
            Assert.Throws<InvalidDataException>(() => service.CreateBackup(DateTimeOffset.UtcNow));
        }
        else
        {
            Assert.Throws<SqliteException>(() => service.CreateBackup(DateTimeOffset.UtcNow));
        }

        Assert.Equal("keep backup", File.ReadAllText(existing));
        Assert.Equal("keep temporary", File.ReadAllText(existingTemporary));
        Assert.Equal(2, Directory.GetFiles(service.BackupDirectory).Length);
    }

    [Fact]
    public void CreateBackup_UnwritableDestinationFailsWithoutChangingSource()
    {
        using var directory = new TestDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        using (var source = Open(databasePath, SqliteOpenMode.ReadWriteCreate))
        {
            Execute(source, "CREATE TABLE items (value TEXT NOT NULL); INSERT INTO items VALUES ('first');");
        }

        var service = new SqliteAnalysisBackupService(databasePath);
        File.WriteAllText(service.BackupDirectory, "not a directory");

        Assert.ThrowsAny<IOException>(() => service.CreateBackup(DateTimeOffset.UtcNow));
        Assert.Equal("not a directory", File.ReadAllText(service.BackupDirectory));
        Assert.Equal(1L, CountRows(databasePath));
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long CountRows(string path)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM items;";
        return (long)command.ExecuteScalar()!;
    }

    private sealed class TestDirectory : IDisposable
    {
        public TestDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"BackupTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
