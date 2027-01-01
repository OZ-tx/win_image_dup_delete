using System.Security.Cryptography;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Core.Configuration;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SimilarImageScannerTests
{
    [Fact]
    public async Task ScanAsync_RespectsLowMemoryBatchAndConcurrencyWithoutChangingResults()
    {
        var root = CreateTemporaryDirectory();
        var paths = Enumerable.Range(0, 3).Select(index => Path.Combine(root, $"{index}.jpg")).ToArray();
        foreach (var (path, index) in paths.Select((path, index) => (path, index)))
        {
            File.WriteAllBytes(path, [(byte)index]);
        }
        var active = 0;
        var maximumActive = 0;
        var sync = new object();
        async Task<byte[]> Decode(string path, CancellationToken token)
        {
            var current = Interlocked.Increment(ref active);
            lock (sync)
            {
                maximumActive = Math.Max(maximumActive, current);
            }
            try
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                return CreateHalfBlackHalfWhiteImage(16);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        try
        {
            var lowComputer = new RecordingHashComputer();
            var low = await new SimilarImageScanner().ScanAsync(paths, 84, Decode, hashComputer: lowComputer,
                resourceLimits: MemoryLimitPolicy.CreateScanLimits(1, 8));
            Assert.Equal(1, maximumActive);
            Assert.Equal(3, lowComputer.CallCount);
            Assert.Equal(1, lowComputer.LastBatchSize);
            var highComputer = new RecordingHashComputer();
            var high = await new SimilarImageScanner().ScanAsync(paths, 84, Decode, hashComputer: highComputer,
                resourceLimits: MemoryLimitPolicy.CreateScanLimits(1024L * 1024 * 1024, 8));
            Assert.Equal(1, highComputer.CallCount);
            Assert.Equal(3, highComputer.LastBatchSize);
            Assert.Equal(low.AnalyzedImages, high.AnalyzedImages);
            Assert.Equal(low.Groups.SelectMany(group => group.Files).Select(match => match.File.Path),
                high.Groups.SelectMany(group => group.Files).Select(match => match.File.Path));
            Assert.Empty(low.Issues);
            Assert.Empty(high.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Compute_ReturnsSameHashForIdenticalPixels()
    {
        var pixels = CreateHalfBlackHalfWhiteImage(16);

        var firstHash = PerceptualHash.Compute(pixels, 32, 32);
        var secondHash = PerceptualHash.Compute(pixels, 32, 32);

        Assert.Equal(firstHash, secondHash);
        Assert.Equal(0, PerceptualHash.GetHammingDistance(firstHash, secondHash));
    }

    [Fact]
    public async Task ScanAsync_ExactAndSimilarScansRefreshChangedContentWithUnchangedMetadata()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var duplicateScanner = new DuplicateScanner();
        var similarScanner = new SimilarImageScanner();
        var vertical = CreateHalfBlackHalfWhiteImage(16);
        var horizontal = CreateHorizontalBlackHalfWhiteImage(16);
        var decodeCount = 0;

        Task<byte[]> Decode(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref decodeCount);
            return Task.FromResult(File.ReadAllBytes(path)[0] == 1 ? vertical : horizontal);
        }

        try
        {
            var initialExact = await duplicateScanner.ScanAsync(root, resultStore: store);
            Assert.Empty(initialExact.Groups);
            Assert.Empty(initialExact.Issues);
            var initialSimilar = await similarScanner.ScanAsync(initialExact.ImagePaths, 84, Decode, resultStore: store);
            Assert.Equal(2, initialSimilar.SuccessfulFileCount);
            Assert.Empty(initialSimilar.Issues);
            var originalRecord = store.FindByPaths([secondPath])[secondPath];
            Assert.NotNull(originalRecord.PerceptualHash);

            var originalTime = File.GetLastWriteTimeUtc(secondPath);
            var originalLength = new FileInfo(secondPath).Length;
            File.WriteAllBytes(secondPath, [1, 2, 3]);
            File.SetLastWriteTimeUtc(secondPath, originalTime);
            Assert.Equal(originalLength, new FileInfo(secondPath).Length);
            Assert.Equal(originalTime, File.GetLastWriteTimeUtc(secondPath));

            var refreshedExact = await duplicateScanner.ScanAsync(root, resultStore: store);
            var exactGroup = Assert.Single(refreshedExact.Groups);
            Assert.Equal(2, exactGroup.Files.Count);
            Assert.Empty(refreshedExact.Issues);
            var afterExact = store.FindByPaths([firstPath, secondPath]);
            Assert.Null(afterExact[secondPath].PerceptualHash);
            Assert.Equal(afterExact[firstPath].Sha256, afterExact[secondPath].Sha256);
            Assert.NotEqual(originalRecord.Sha256, afterExact[secondPath].Sha256);
            Assert.NotNull(afterExact[firstPath].PerceptualHash);

            var result = await similarScanner.ScanAsync(refreshedExact.ImagePaths, 84, Decode, resultStore: store);
            var updated = store.FindByPaths([firstPath, secondPath]);
            Assert.Equal(PerceptualHash.Compute(vertical, 32, 32), updated[secondPath].PerceptualHash);
            Assert.Equal(updated[firstPath].PerceptualHash, updated[secondPath].PerceptualHash);
            Assert.NotEqual(originalRecord.PerceptualHash, updated[secondPath].PerceptualHash);
            Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3])), updated[secondPath].Sha256);
            Assert.Equal(3, decodeCount);
            Assert.Empty(result.Groups);
            Assert.Equal(2, result.SuccessfulFileCount);
            Assert.Empty(result.Issues);

            var unchanged = await similarScanner.ScanAsync(refreshedExact.ImagePaths, 84,
                (_, _) => Task.FromException<byte[]>(new InvalidOperationException("Unchanged images must reuse pHash.")), resultStore: store);
            Assert.Equal(2, unchanged.SuccessfulFileCount);
            Assert.Empty(unchanged.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_CancellationDuringDecodeDoesNotSavePartialAnalysis()
    {
        var root = CreateTemporaryDirectory();
        var path = Path.Combine(root, "image.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        using var cancellation = new CancellationTokenSource();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SimilarImageScanner().ScanAsync(
                [path], 84, (_, _) =>
                {
                    cancellation.Cancel();
                    return Task.FromResult(CreateHalfBlackHalfWhiteImage(16));
                }, cancellationToken: cancellation.Token, resultStore: store));
            Assert.Empty(store.FindByPaths([path]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Compute_RejectsIncorrectPixelBufferLength()
    {
        var exception = Assert.Throws<ArgumentException>(() => PerceptualHash.Compute(new byte[4], 32, 32));

        Assert.Equal("rgbaPixels", exception.ParamName);
    }

    [Fact]
    public async Task ScanAsync_UsesCpuPHashToGroupImagesWhenNoCudaBackendIsProvided()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var pixelsByPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [firstPath] = CreateHalfBlackHalfWhiteImage(16),
            [secondPath] = CreateHalfBlackHalfWhiteImage(17)
        };

        try
        {
            var result = await new SimilarImageScanner().ScanAsync(
                [firstPath, secondPath],
                84,
                (path, _) => Task.FromResult(pixelsByPath[path]),
                hashComputer: new CpuPerceptualHashComputer());

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.All(group.Files, match => Assert.InRange(match.BestSimilarityPercent, 1, 100));
            Assert.Equal(2, result.SuccessfulFileCount);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsProgressWhileGroupingPerceptualHashCandidates()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var progress = new RecordingProgress();

        try
        {
            await new SimilarImageScanner().ScanAsync(
                [firstPath, secondPath],
                84,
                (_, _) => Task.FromResult(CreateHalfBlackHalfWhiteImage(16)),
                progress,
                hashComputer: new CpuPerceptualHashComputer());

            Assert.Contains(progress.Reports, report => report.Stage == "pHash候補グループを整理中" && report.Total == 2);
            Assert.Contains(progress.Reports, report => report.Stage == "類似画像グループを確定中" && report.Total == 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_VerifiesContentAndReusesUnchangedPerceptualHashWithoutDecoding()
    {
        var root = CreateTemporaryDirectory();
        var imagePath = Path.Combine(root, "cached.jpg");
        File.WriteAllBytes(imagePath, [1, 2, 3, 4]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var pixels = CreateHalfBlackHalfWhiteImage(16);
        var firstResult = await new SimilarImageScanner().ScanAsync(
            [imagePath],
            84,
            (_, _) => Task.FromResult(pixels),
            hashComputer: new CpuPerceptualHashComputer(),
            resultStore: store);

        var secondResult = await new SimilarImageScanner().ScanAsync(
            [imagePath],
            84,
            (_, _) => Task.FromException<byte[]>(new InvalidOperationException("Cache hit must not decode the image.")),
            hashComputer: new CpuPerceptualHashComputer(),
            resultStore: store);

        Assert.Equal(firstResult.AnalyzedImages, secondResult.AnalyzedImages);
        Assert.Equal(1, secondResult.SuccessfulFileCount);
        Assert.Empty(secondResult.Issues);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task ScanAsync_ChangedContentWithSameMetadataRecomputesHashesAndSimilarGroups()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        var vertical = CreateHalfBlackHalfWhiteImage(16);
        var horizontal = CreateHorizontalBlackHalfWhiteImage(16);
        var scanner = new SimilarImageScanner();
        var decodeCount = 0;
        Task<byte[]> Decode(string path, CancellationToken token)
        {
            Interlocked.Increment(ref decodeCount);
            return Task.FromResult(File.ReadAllBytes(path)[0] == 4 ? horizontal : vertical);
        }

        try
        {
            var first = await scanner.ScanAsync([firstPath, secondPath], 100, Decode, resultStore: store);
            Assert.Empty(first.Groups);
            var oldRecord = store.FindByPaths([secondPath])[secondPath];
            var originalTime = File.GetLastWriteTimeUtc(secondPath);
            File.WriteAllBytes(secondPath, [7, 8, 9]);
            File.SetLastWriteTimeUtc(secondPath, originalTime);
            Assert.Equal(originalTime, File.GetLastWriteTimeUtc(secondPath));
            Assert.Equal(3, new FileInfo(secondPath).Length);

            var second = await scanner.ScanAsync([firstPath, secondPath], 100, Decode, resultStore: store);
            Assert.Equal(3, decodeCount);
            Assert.Equal(2, Assert.Single(second.Groups).Files.Count);
            Assert.Empty(second.Issues);
            var updated = store.FindByPaths([secondPath])[secondPath];
            Assert.Equal(Convert.ToHexString(SHA256.HashData([7, 8, 9])), updated.Sha256);
            Assert.NotEqual(oldRecord.PerceptualHash, updated.PerceptualHash);
            Assert.Equal(PerceptualHash.Compute(vertical, 32, 32), updated.PerceptualHash);
            Assert.Equal(updated.Sha256, second.AnalyzedImages.Single(image => image.File.Path == secondPath).File.Sha256);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_UnreadableCachedImageReportsIssueWithoutReusingHash()
    {
        var root = CreateTemporaryDirectory();
        var path = Path.Combine(root, "cached.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new SqliteAnalysisResultStore(Path.Combine(root, "analysis.db"));
        store.Initialize();
        try
        {
            var scanner = new SimilarImageScanner();
            await scanner.ScanAsync([path], 84, (_, _) => Task.FromResult(CreateHalfBlackHalfWhiteImage(16)), resultStore: store);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = await scanner.ScanAsync([path], 84,
                    (_, _) => Task.FromException<byte[]>(new InvalidOperationException("Must not decode.")), resultStore: store);
                Assert.Equal(0, result.SuccessfulFileCount);
                Assert.Equal(path, Assert.Single(result.Issues).Path);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_UsesTheProvidedHashComputerInBatches()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var secondPath = Path.Combine(root, "second.png");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(secondPath, [4, 5, 6]);
        var computer = new RecordingHashComputer();

        try
        {
            var result = await new SimilarImageScanner().ScanAsync(
                [firstPath, secondPath],
                84,
                (_, _) => Task.FromResult(CreateHalfBlackHalfWhiteImage(16)),
                hashComputer: computer);

            Assert.Equal(1, computer.CallCount);
            Assert.Equal(2, computer.LastBatchSize);
            Assert.Equal(2, result.SuccessfulFileCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_AtOneHundredPercentIncludesOnlyIdenticalPerceptualHashes()
    {
        var root = CreateTemporaryDirectory();
        var firstPath = Path.Combine(root, "first.jpg");
        var samePerceptualHashPath = Path.Combine(root, "same-phash.png");
        var differentPerceptualHashPath = Path.Combine(root, "different-phash.jpg");
        File.WriteAllBytes(firstPath, [1, 2, 3]);
        File.WriteAllBytes(samePerceptualHashPath, [4, 5, 6]);
        File.WriteAllBytes(differentPerceptualHashPath, [7, 8, 9]);
        var verticalSplit = CreateHalfBlackHalfWhiteImage(16);
        var horizontalSplit = CreateHorizontalBlackHalfWhiteImage(16);
        Assert.NotEqual(
            PerceptualHash.Compute(verticalSplit, 32, 32),
            PerceptualHash.Compute(horizontalSplit, 32, 32));
        var pixelsByPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [firstPath] = verticalSplit,
            [samePerceptualHashPath] = verticalSplit.ToArray(),
            [differentPerceptualHashPath] = horizontalSplit
        };

        try
        {
            var result = await new SimilarImageScanner().ScanAsync(
                [firstPath, samePerceptualHashPath, differentPerceptualHashPath],
                100,
                (path, _) => Task.FromResult(pixelsByPath[path]));

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.Contains(group.Files, match => match.File.Path == firstPath && match.BestSimilarityPercent == 100);
            Assert.Contains(group.Files, match => match.File.Path == samePerceptualHashPath && match.BestSimilarityPercent == 100);
            Assert.DoesNotContain(group.Files, match => match.File.Path == differentPerceptualHashPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsDecoderFailuresWithoutFailingOtherFiles()
    {
        var root = CreateTemporaryDirectory();
        var validPath = Path.Combine(root, "valid.jpg");
        var invalidPath = Path.Combine(root, "invalid.png");
        File.WriteAllBytes(validPath, [1, 2, 3]);
        File.WriteAllBytes(invalidPath, [4, 5, 6]);

        try
        {
            var result = await new SimilarImageScanner().ScanAsync(
                [validPath, invalidPath],
                10,
                (path, _) => path == invalidPath
                    ? Task.FromException<byte[]>(new IOException("decode failed"))
                    : Task.FromResult(CreateHalfBlackHalfWhiteImage(16)));

            Assert.Equal(1, result.SuccessfulFileCount);
            var issue = Assert.Single(result.Issues);
            Assert.Equal(invalidPath, issue.Path);
            Assert.Equal("decode failed", issue.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_RejectsUnsupportedThreshold()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new SimilarImageScanner().ScanAsync([], 101, (_, _) => Task.FromResult(Array.Empty<byte>())));
    }

    private static byte[] CreateHalfBlackHalfWhiteImage(int boundary)
    {
        var pixels = new byte[32 * 32 * 4];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var value = x < boundary ? (byte)0 : (byte)255;
                var offset = ((y * 32) + x) * 4;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }

    private static byte[] CreateHorizontalBlackHalfWhiteImage(int boundary)
    {
        var pixels = new byte[32 * 32 * 4];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var value = y < boundary ? (byte)0 : (byte)255;
                var offset = ((y * 32) + x) * 4;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class RecordingProgress : IProgress<SimilarImageScanProgress>
    {
        public List<SimilarImageScanProgress> Reports { get; } = [];

        public void Report(SimilarImageScanProgress value)
        {
            Reports.Add(value);
        }
    }

    private sealed class RecordingHashComputer : IPerceptualHashComputer
    {
        private readonly CpuPerceptualHashComputer _cpuComputer = new();

        public string BackendName => "Recording";
        public int CallCount { get; private set; }
        public int LastBatchSize { get; private set; }

        public ulong[] ComputeHashes(IReadOnlyList<byte[]> rgbaImages, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastBatchSize = rgbaImages.Count;
            return _cpuComputer.ComputeHashes(rgbaImages, cancellationToken);
        }
    }
}
