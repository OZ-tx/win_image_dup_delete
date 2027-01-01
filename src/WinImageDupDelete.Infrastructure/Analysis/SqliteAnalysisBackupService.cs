using System.Globalization;
using System.Security;
using Microsoft.Data.Sqlite;

namespace WinImageDupDelete.Infrastructure.Analysis;

public sealed class SqliteAnalysisBackupService
{
    private readonly string _databasePath;

    public SqliteAnalysisBackupService(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        var parent = Path.GetDirectoryName(_databasePath)
            ?? throw new ArgumentException("The database path must have a parent directory.", nameof(databasePath));
        BackupDirectory = Path.Combine(parent, "Backups");
    }

    public string BackupDirectory { get; }

    public string CreateBackup(DateTimeOffset timestampUtc)
    {
        // SQLite treats an empty file as a new database, which is not a valid existing backup source.
        if (new FileInfo(_databasePath).Length < 100)
        {
            throw new InvalidDataException("The source is not a valid SQLite database.");
        }

        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        source.Open();

        Directory.CreateDirectory(BackupDirectory);
        var name = $"analysis-{timestampUtc.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}.db";
        var destinationPath = Path.Combine(BackupDirectory, name);
        var temporaryPath = destinationPath + ".tmp";
        var ownsTemporaryFile = false;
        Exception? backupError = null;

        try
        {
            using (new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporaryFile = true;
            }

            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()))
            {
                destination.Open();
                source.BackupDatabase(destination);

                using var command = destination.CreateCommand();
                command.CommandText = "PRAGMA quick_check;";
                using var reader = command.ExecuteReader();
                if (!reader.Read() || !string.Equals(reader.GetString(0), "ok", StringComparison.Ordinal) || reader.Read())
                {
                    throw new InvalidDataException("The backup failed SQLite quick_check.");
                }
            }

            File.Move(temporaryPath, destinationPath);
            ownsTemporaryFile = false;
            return destinationPath;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException)
        {
            backupError = error;
            throw;
        }
        finally
        {
            if (ownsTemporaryFile)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupError) when (backupError is not null && (cleanupError is IOException or UnauthorizedAccessException or SecurityException))
                {
                    throw new IOException($"Backup failed: {backupError.Message}. Temporary file cleanup failed: {cleanupError.Message}",
                        new AggregateException(backupError, cleanupError));
                }
            }
        }
    }
}
