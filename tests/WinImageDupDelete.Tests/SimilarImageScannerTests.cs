using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SimilarImageScannerTests
{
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
