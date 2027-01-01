using System.Security.Cryptography;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Core.Configuration;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class DuplicateScannerTests
{
    [Fact]
    public async Task ScanAsync_LowMemoryBudgetPreservesDuplicateResults()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "a.jpg"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(root, "b.jpg"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(root, "c.jpg"), [4, 5, 6]);
            var scanner = new DuplicateScanner();
            var low = await scanner.ScanAsync(root, resourceLimits: MemoryLimitPolicy.CreateScanLimits(1, 8));
            var high = await scanner.ScanAsync(root, resourceLimits: MemoryLimitPolicy.CreateScanLimits(1024L * 1024 * 1024, 8));
            Assert.Equal(high.HashedFileCount, low.HashedFileCount);
            Assert.Equal(Assert.Single(high.Groups).Sha256, Assert.Single(low.Groups).Sha256);
            Assert.Equal(high.Groups[0].Files.Select(file => file.Path), low.Groups[0].Files.Select(file => file.Path));
            Assert.Empty(low.Issues);
            Assert.Empty(high.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_GroupsFilesWithIdenticalBytesRecursively()
    {
        var root = CreateTemporaryDirectory();
        var nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        var identicalBytes = new byte[] { 1, 2, 3, 4, 5 };
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), identicalBytes);
        File.WriteAllBytes(Path.Combine(nested, "second.png"), identicalBytes);
        File.WriteAllBytes(Path.Combine(root, "ignored.txt"), identicalBytes);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.All(group.Files, file => Assert.Equal(Convert.ToHexString(SHA256.HashData(identicalBytes)), file.Sha256));
            Assert.Equal(2, result.DiscoveredImageCount);
            Assert.Equal(2, result.HashedFileCount);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("size")]
    [InlineData("timestamp")]
    [InlineData("version")]
    [InlineData("missing-sha")]
    public async Task ScanAsync_DiscardsPerceptualHashWhenCachedMetadataOrShaDoesNotMatch(string mismatch)
    {
        var root = CreateTemporaryDirectory();
        var path = Path.Combine(root, "cached.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var file = new FileInfo(path);
        var record = new AnalyzedFileRecord(path, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
            Convert.ToHexString(SHA256.HashData([1, 2, 3])), 1, DateTimeOffset.UtcNow, 42);
        record = mismatch switch
        {
            "size" => record with { FileSize = record.FileSize + 1 },
            "timestamp" => record with { LastModifiedUtc = record.LastModifiedUtc.AddSeconds(-1) },
            "version" => record with { AnalysisMethodVersion = 2 },
            _ => record with { Sha256 = null }
        };
        store.UpsertRange([record]);
        try
        {
            var result = await new DuplicateScanner().ScanAsync(root, resultStore: store);
            var updated = store.FindByPaths([path])[path];
            Assert.Null(updated.PerceptualHash);
            Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3])), updated.Sha256);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_RehashesChangedFilesAndRetainsOnlyValidPerceptualHashes()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        try
        {
            var scanner = new DuplicateScanner();
            await scanner.ScanAsync(root, resultStore: store);
            var records = store.FindByPaths([firstPath, secondPath]);
            store.UpsertRange(records.Values.Select(record => record with { PerceptualHash = 42 }).ToArray());
            var originalTime = File.GetLastWriteTimeUtc(secondPath);
            File.WriteAllBytes(secondPath, [1, 2, 3]);
            File.SetLastWriteTimeUtc(secondPath, originalTime);
            Assert.Equal(originalTime, File.GetLastWriteTimeUtc(secondPath));
            Assert.Equal(3, new FileInfo(secondPath).Length);

            var result = await new DuplicateScanner().ScanAsync(root, resultStore: store);

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3])), group.Sha256);
            var updated = store.FindByPaths([firstPath, secondPath]);
            Assert.Equal(42UL, updated[firstPath].PerceptualHash);
            Assert.Null(updated[secondPath].PerceptualHash);
            Assert.Equal(group.Sha256, updated[secondPath].Sha256);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_UpdatesCachedUniqueSizeWithoutHashingUncachedUniqueSize()
    {
        var root = CreateTemporaryDirectory();
        var cachedPath = Path.Combine(root, "cached.jpg");
        var uncachedPath = Path.Combine(root, "uncached.png");
        File.WriteAllBytes(cachedPath, [1, 2, 3]);
        File.WriteAllBytes(uncachedPath, [1, 2, 3, 4]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var file = new FileInfo(cachedPath);
        store.UpsertRange([new AnalyzedFileRecord(cachedPath, file.Length,
            new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
            Convert.ToHexString(SHA256.HashData([1, 2, 3])), 1, DateTimeOffset.UtcNow, 42)]);
        var originalTime = file.LastWriteTimeUtc;
        File.WriteAllBytes(cachedPath, [4, 5, 6]);
        File.SetLastWriteTimeUtc(cachedPath, originalTime);
        Assert.Equal(originalTime, File.GetLastWriteTimeUtc(cachedPath));
        var progress = new RecordingProgress<DuplicateScanProgress>();

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root, progress, resultStore: store);
            var records = store.FindByPaths([cachedPath, uncachedPath]);
            Assert.Equal(Convert.ToHexString(SHA256.HashData([4, 5, 6])), records[cachedPath].Sha256);
            Assert.Null(records[cachedPath].PerceptualHash);
            Assert.False(records.ContainsKey(uncachedPath));
            Assert.Empty(result.Groups);
            Assert.Equal(0, result.HashedFileCount);
            Assert.Contains(progress.Values, item => item.Stage == "ハッシュ計算中" && item.Completed == 1 && item.Total == 1 && item.CandidateFileCount == 0);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_UnchangedCachedFilePreservesAnalysisRecord()
    {
        var root = CreateTemporaryDirectory();
        var path = Path.Combine(root, "cached.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var file = new FileInfo(path);
        var record = new AnalyzedFileRecord(path, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
            Convert.ToHexString(SHA256.HashData([1, 2, 3])), 1, DateTimeOffset.UtcNow.AddDays(-1), 42);
        store.Upsert(record);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root, resultStore: store);
            Assert.Empty(result.Issues);
            Assert.Equal(record, store.FindByPath(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsUnreadableCachedFileInsteadOfUsingOldHash()
    {
        var root = CreateTemporaryDirectory();
        var path = Path.Combine(root, "cached.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var file = new FileInfo(path);
        store.UpsertRange([new AnalyzedFileRecord(path, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
            "old", 1, DateTimeOffset.UtcNow, 42)]);
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = await new DuplicateScanner().ScanAsync(root, resultStore: store);
                Assert.Equal(path, Assert.Single(result.Issues).Path);
                Assert.Equal(0, result.HashedFileCount);
            }
            Assert.Equal("old", store.FindByPaths([path])[path].Sha256);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_GroupsEmptyImageFiles()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "empty-a.jpg"), []);
        File.WriteAllBytes(Path.Combine(root, "empty-b.png"), []);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            var group = Assert.Single(result.Groups);
            Assert.Equal(0, group.SizeBytes);
            Assert.Equal(2, group.Files.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_DoesNotHashImagesWithUniqueFileSizes()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 3, 4]);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            Assert.Empty(result.Groups);
            Assert.Equal(2, result.DiscoveredImageCount);
            Assert.Equal(0, result.HashedFileCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_DoesNotGroupDifferentBytesWithTheSameSize()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 4]);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            Assert.Empty(result.Groups);
            Assert.Equal(2, result.HashedFileCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsProgressAndFindsDuplicates()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 3]);
        var progress = new RecordingProgress<DuplicateScanProgress>();

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root, progress);

            Assert.Contains(progress.Values, item => item.Stage == "列挙中");
            Assert.Contains(progress.Values, item => item.Stage == "ハッシュ計算中" && item.Completed == 2);
            Assert.Single(result.Groups);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ThrowsWhenCancellationIsRequested()
    {
        var root = CreateTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new DuplicateScanner().ScanAsync(root, cancellationToken: cancellation.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];

        public void Report(T value) => Values.Add(value);
    }
}
