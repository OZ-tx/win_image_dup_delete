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
}
