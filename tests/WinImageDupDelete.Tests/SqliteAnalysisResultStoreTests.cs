using Microsoft.Data.Sqlite;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SqliteAnalysisResultStoreTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Initialize_CreatesNoCaseIndexAndPreservesExistingRows(int initialVersion)
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        var lower = Path.Combine(directory.Path, "photo.png");
        var upper = Path.Combine(directory.Path, "PHOTO.png");
        var unique = Path.Combine(directory.Path, "unique.png");
        if (initialVersion != 0)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            var hashColumn = initialVersion == 2 ? ", PerceptualHash TEXT NULL" : string.Empty;
            command.CommandText = $"""
                CREATE TABLE AnalyzedFiles (
                    Path TEXT NOT NULL PRIMARY KEY,
                    FileSize INTEGER NOT NULL,
                    LastModifiedUtcTicks INTEGER NOT NULL,
                    Sha256 TEXT NULL,
                    AnalysisMethodVersion INTEGER NOT NULL,
                    AnalyzedAtUtcTicks INTEGER NOT NULL{hashColumn});
                INSERT INTO AnalyzedFiles (Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks)
                    VALUES ($lower, 1, 638712864000000000, 'lower', 1, 638712864000000000),
                           ($upper, 2, 638712864000000000, 'upper', 1, 638712864000000000);
                PRAGMA user_version = {initialVersion};
                """;
            command.Parameters.AddWithValue("$lower", lower);
            command.Parameters.AddWithValue("$upper", upper);
            command.ExecuteNonQuery();
            if (initialVersion == 2)
            {
                command.CommandText = "UPDATE AnalyzedFiles SET PerceptualHash = 'FFFFFFFFFFFFFFFF' WHERE Path = $lower;";
                Assert.Equal(1, command.ExecuteNonQuery());
            }
        }

        var store = new SqliteAnalysisResultStore(databasePath);
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        if (initialVersion == 0)
        {
            store.UpsertRange([
                new AnalyzedFileRecord(lower, 1, now, "lower", 1, now),
                new AnalyzedFileRecord(upper, 2, now, "upper", 1, now)]);
        }
        var expected = new AnalyzedFileRecord(unique, 3, now, "unique", 1, now, ulong.MaxValue);
        store.Upsert(expected);
        store.Initialize();

        var uppercaseLookup = Path.Combine(directory.Path, "UNIQUE.PNG");
        Assert.Equal(expected, store.FindByPath(uppercaseLookup));
        Assert.Equal(expected, Assert.Single(store.FindByPaths([uppercaseLookup]).Values));
        using var verification = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        verification.Open();
        using (var command = verification.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM AnalyzedFiles WHERE (Path = $lower AND FileSize = 1 AND Sha256 = 'lower') OR (Path = $upper AND FileSize = 2 AND Sha256 = 'upper');";
            command.Parameters.AddWithValue("$lower", lower);
            command.Parameters.AddWithValue("$upper", upper);
            Assert.Equal(2L, command.ExecuteScalar());
            if (initialVersion == 2)
            {
                command.CommandText = "SELECT PerceptualHash FROM AnalyzedFiles WHERE Path = $lower;";
                Assert.Equal("FFFFFFFFFFFFFFFF", command.ExecuteScalar());
            }
            command.CommandText = "PRAGMA user_version;";
            Assert.Equal(2L, command.ExecuteScalar());
        }
        foreach (var predicate in new[] { "Path = $path COLLATE NOCASE", "Path COLLATE NOCASE IN ($path, $missing)" })
        {
            using var command = verification.CreateCommand();
            command.CommandText = $"EXPLAIN QUERY PLAN SELECT Path, FileSize, LastModifiedUtcTicks, Sha256, AnalysisMethodVersion, AnalyzedAtUtcTicks, PerceptualHash FROM AnalyzedFiles WHERE {predicate};";
            command.Parameters.AddWithValue("$path", uppercaseLookup);
            command.Parameters.AddWithValue("$missing", Path.Combine(directory.Path, "missing.png"));
            using var reader = command.ExecuteReader();
            var details = new List<string>();
            while (reader.Read())
            {
                details.Add(reader.GetString(3));
            }
            Assert.Contains(details, detail => detail.Contains("SEARCH", StringComparison.OrdinalIgnoreCase) &&
                detail.Contains("IX_AnalyzedFiles_Path_NoCase", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void InitializeAndUpsert_PersistAnAnalysisRecord()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(directory, "analysis.db");

        try
        {
            var store = new SqliteAnalysisResultStore(databasePath);
            store.Initialize();

            var modified = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234);
            var analyzed = new DateTimeOffset(2025, 2, 3, 4, 5, 6, TimeSpan.Zero).AddTicks(5678);
            var expected = new AnalyzedFileRecord(
                @"C:\photos\sample.jpg",
                42,
                modified,
                "sha256-value",
                1,
                analyzed);

            store.Upsert(expected);

            Assert.Equal(expected, store.FindByPath(expected.Path));
            Assert.Null(store.FindByPath(@"C:\photos\missing.png"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void UpsertRangeAndFindByPaths_RoundTripUnsignedPerceptualHash()
    {
        using var directory = new TemporaryDirectory();
        var store = new SqliteAnalysisResultStore(Path.Combine(directory.Path, "analysis.db"));
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        var expected = new AnalyzedFileRecord(
            Path.Combine(directory.Path, "image.png"),
            128,
            now,
            "sha256",
            1,
            now,
            ulong.MaxValue);

        store.UpsertRange([expected]);

        var actual = Assert.Single(store.FindByPaths([expected.Path]).Values);
        Assert.Equal(expected, actual);
        Assert.Equal(expected, store.FindByPath(expected.Path));
    }

    [Theory]
    [InlineData("not-hex")]
    [InlineData("10000000000000000")]
    public void FindByPathAndFindByPaths_InvalidPerceptualHashReportsCacheDataError(string invalidHash)
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        var store = new SqliteAnalysisResultStore(databasePath);
        store.Initialize();
        var path = Path.Combine(directory.Path, "image.png");
        var now = DateTimeOffset.UtcNow;
        store.Upsert(new AnalyzedFileRecord(path, 1, now, "sha", 1, now));
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE AnalyzedFiles SET PerceptualHash = $hash WHERE Path = $path;";
            command.Parameters.AddWithValue("$hash", invalidHash);
            command.Parameters.AddWithValue("$path", path);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        var singleError = Assert.Throws<AnalysisCacheDataException>(() => store.FindByPath(path));
        var batchError = Assert.Throws<AnalysisCacheDataException>(() => store.FindByPaths([path]));
        Assert.Contains(path, singleError.Message);
        Assert.Equal(singleError.Message, batchError.Message);
    }

    [Fact]
    public void RemoveMissingUnderRoot_DeletesOnlyAbsentEntriesInsideSelectedRoot()
    {
        using var directory = new TemporaryDirectory();
        var root = Path.Combine(directory.Path, "photos");
        var existingPath = Path.Combine(root, "keep.jpg");
        var missingPath = Path.Combine(root, "removed.jpg");
        var outsidePath = Path.Combine(directory.Path, "outside.jpg");
        var store = new SqliteAnalysisResultStore(Path.Combine(directory.Path, "analysis.db"));
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        store.UpsertRange(new[] { existingPath, missingPath, outsidePath }
            .Select(path => new AnalyzedFileRecord(path, 1, now, "sha", 1, now))
            .ToArray());

        var removed = store.RemoveMissingUnderRoot(root, [existingPath]);

        Assert.Equal(1, removed);
        Assert.NotNull(store.FindByPath(existingPath));
        Assert.Null(store.FindByPath(missingPath));
        Assert.NotNull(store.FindByPath(outsidePath));
    }

    [Fact]
    public void RemoveMissingUnderRoot_CancellationKeepsExistingRecords()
    {
        using var directory = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        var root = Path.Combine(directory.Path, "photos");
        var keep = Path.Combine(root, "keep.jpg");
        var stale = Path.Combine(root, "stale.jpg");
        var store = new SqliteAnalysisResultStore(Path.Combine(directory.Path, "analysis.db"));
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        store.UpsertRange(new[] { keep, stale }.Select(path => new AnalyzedFileRecord(path, 1, now, "sha", 1, now)).ToArray());

        Assert.Throws<OperationCanceledException>(() => store.RemoveMissingUnderRoot(root,
            new CancellingPaths(keep, cancellation), cancellation.Token));
        Assert.NotNull(store.FindByPath(keep));
        Assert.NotNull(store.FindByPath(stale));
    }

    [Fact]
    public void DeleteAll_RemovesCachedRecords()
    {
        using var directory = new TemporaryDirectory();
        var store = new SqliteAnalysisResultStore(Path.Combine(directory.Path, "analysis.db"));
        store.Initialize();
        var now = DateTimeOffset.UtcNow;
        store.Upsert(new AnalyzedFileRecord(Path.Combine(directory.Path, "image.jpg"), 1, now, "sha", 1, now));

        Assert.Equal(1, store.DeleteAll());
        Assert.Empty(store.FindByPaths([Path.Combine(directory.Path, "image.jpg")]));
    }

    [Fact]
    public void Initialize_MigratesVersionOneSchemaAndPreservesExistingRows()
    {
        using var directory = new TemporaryDirectory();
        var databasePath = Path.Combine(directory.Path, "analysis.db");
        var path = Path.Combine(directory.Path, "existing.png");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE AnalyzedFiles (
                    Path TEXT NOT NULL PRIMARY KEY,
                    FileSize INTEGER NOT NULL,
                    LastModifiedUtcTicks INTEGER NOT NULL,
                    Sha256 TEXT NULL,
                    AnalysisMethodVersion INTEGER NOT NULL,
                    AnalyzedAtUtcTicks INTEGER NOT NULL);
                INSERT INTO AnalyzedFiles VALUES ($path, 5, 638712864000000000, 'old-sha', 1, 638712864000000000);
                PRAGMA user_version = 1;
                """;
            command.Parameters.AddWithValue("$path", path);
            command.ExecuteNonQuery();
        }

        var store = new SqliteAnalysisResultStore(databasePath);
        store.Initialize();

        var migrated = store.FindByPath(path);
        Assert.NotNull(migrated);
        Assert.Equal("old-sha", migrated!.Sha256);
        Assert.Null(migrated.PerceptualHash);
    }

    private sealed class CancellingPaths(string path, CancellationTokenSource cancellation) : IReadOnlyCollection<string>
    {
        public int Count => 2;

        public IEnumerator<string> GetEnumerator()
        {
            yield return path;
            cancellation.Cancel();
            yield return path;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
