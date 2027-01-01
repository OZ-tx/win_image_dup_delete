using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SqliteAnalysisResultStoreTests
{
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
