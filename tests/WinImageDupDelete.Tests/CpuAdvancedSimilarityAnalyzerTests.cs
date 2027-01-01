using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class CpuAdvancedSimilarityAnalyzerTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(65, 35)]
    [InlineData(66, 34)]
    [InlineData(100, 0)]
    public void EdgeStructureSimilarity_UsesDilatedMaskCounts(int offset, int expected)
    {
        using var cache = new PerceptualImageFeatureCache(0, false, _ => throw new InvalidOperationException());
        using var firstMask = new Mat(1, 200, MatType.CV_8UC1, Scalar.Black);
        using var secondMask = new Mat(1, 200, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(firstMask, new Rect(0, 0, 100, 1), Scalar.White, -1);
        Cv2.Rectangle(secondMask, new Rect(offset, 0, 100, 1), Scalar.White, -1);
        var firstEntry = new PerceptualImageFeatureCache.Entry("first", null, firstMask, 12, 100, 0);
        var secondEntry = new PerceptualImageFeatureCache.Entry("second", null, secondMask, 12, 100, 0);
        using var first = new PerceptualImageFeatureCache.Lease(cache, firstEntry);
        using var second = new PerceptualImageFeatureCache.Lease(cache, secondEntry);

        Assert.Equal(expected, CpuAdvancedSimilarityAnalyzer.CalculateEdgeStructureSimilarityPercent(first, second));
    }

    [Theory]
    [InlineData(80, 120, 40, 40)]
    [InlineData(200, 200, 131, 35)]
    public void EdgeStructureSimilarity_HandlesUnequalCountsAndMidpointRounding(int firstWidth, int secondWidth, int offset, int expected)
    {
        using var cache = new PerceptualImageFeatureCache(0, false, _ => throw new InvalidOperationException());
        using var firstMask = new Mat(1, 400, MatType.CV_8UC1, Scalar.Black);
        using var secondMask = new Mat(1, 400, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(firstMask, new Rect(0, 0, firstWidth, 1), Scalar.White, -1);
        Cv2.Rectangle(secondMask, new Rect(offset, 0, secondWidth, 1), Scalar.White, -1);
        var firstEntry = new PerceptualImageFeatureCache.Entry("first", null, firstMask, 12, firstWidth, 0);
        var secondEntry = new PerceptualImageFeatureCache.Entry("second", null, secondMask, 24, secondWidth, 0);
        using var first = new PerceptualImageFeatureCache.Lease(cache, firstEntry);
        using var second = new PerceptualImageFeatureCache.Lease(cache, secondEntry);

        Assert.Equal(expected, CpuAdvancedSimilarityAnalyzer.CalculateEdgeStructureSimilarityPercent(first, second));
    }

    [Theory]
    [InlineData(11, 12)]
    [InlineData(12, 11)]
    public void EdgeStructureSimilarity_RejectsInsufficientOriginalEdges(int firstCount, int secondCount)
    {
        using var cache = new PerceptualImageFeatureCache(0, false, _ => throw new InvalidOperationException());
        using var firstMask = new Mat(1, 100, MatType.CV_8UC1, Scalar.White);
        using var secondMask = new Mat(1, 100, MatType.CV_8UC1, Scalar.White);
        var firstEntry = new PerceptualImageFeatureCache.Entry("first", null, firstMask, firstCount, 100, 0);
        var secondEntry = new PerceptualImageFeatureCache.Entry("second", null, secondMask, secondCount, 100, 0);
        using var first = new PerceptualImageFeatureCache.Lease(cache, firstEntry);
        using var second = new PerceptualImageFeatureCache.Lease(cache, secondEntry);

        Assert.Null(CpuAdvancedSimilarityAnalyzer.CalculateEdgeStructureSimilarityPercent(first, second));
    }

    [Theory]
    [InlineData(0, 100, true, false)]
    [InlineData(1, 67, true, false)]
    [InlineData(2, 33, false, false)]
    [InlineData(3, 0, false, false)]
    [InlineData(0, 100, true, true)]
    [InlineData(1, 67, true, true)]
    [InlineData(2, 33, false, true)]
    [InlineData(3, 0, false, true)]
    public async Task AnalyzeAsync_ShiftedEdge_UsesNormalizedOverlap(int shift, int expectedScore, bool accepted, bool enableCache)
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "first.png");
        var secondPath = Path.Combine(directory.Path, "second.png");
        using var firstImage = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        using var secondImage = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        Cv2.Rectangle(firstImage, new Rect(0, 0, 80, 160), Scalar.Black, -1);
        Cv2.Rectangle(secondImage, new Rect(0, 0, 80 + shift, 160), Scalar.Black, -1);
        Assert.True(Cv2.ImWrite(firstPath, firstImage));
        Assert.True(Cv2.ImWrite(secondPath, secondImage));
        var files = new[]
        {
            new DuplicateFile(firstPath, new FileInfo(firstPath).Length, "first-hash"),
            new DuplicateFile(secondPath, new FileInfo(secondPath).Length, "second-hash")
        };
        var images = CreateAnalyzedImages(files);
        using (var cache = new PerceptualImageFeatureCache(1024 * 1024, false, CpuAdvancedSimilarityAnalyzer.LoadSsimImage))
        using (var first = cache.Acquire(images[0], CancellationToken.None))
        using (var second = cache.Acquire(images[1], CancellationToken.None))
        {
            Assert.Equal(160, first.EdgeCount);
            Assert.Equal(Cv2.CountNonZero(first.DilatedEdges), first.DilatedEdgeCount);
            Assert.Equal(Cv2.CountNonZero(second.DilatedEdges), second.DilatedEdgeCount);
            Assert.Equal(expectedScore, CpuAdvancedSimilarityAnalyzer.CalculateEdgeStructureSimilarityPercent(first, second));
        }

        var options = new CpuAdvancedSimilarityOptions(false, false) { FeatureCacheBudgetBytes = enableCache ? 1024 * 1024 : 0 };
        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(images, [CreateCandidateGroup(files)], 80, options);
        Assert.Equal(accepted ? 1 : 0, result.Groups.Count);
        Assert.Empty(result.Issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeAsync_ConnectedCandidates_RejectsBelowThresholdPairWhenQualifyingEdgesFail(bool enableSsim)
    {
        using var directory = new TemporaryDirectory();
        var paths = Enumerable.Range(0, 3).Select(index => Path.Combine(directory.Path, $"{index}.png")).ToArray();
        using var left = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        using var right = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        Cv2.Circle(left, new Point(40, 80), 20, Scalar.Black, -1);
        Cv2.Circle(right, new Point(120, 80), 20, Scalar.Black, -1);
        Assert.True(Cv2.ImWrite(paths[0], left));
        Assert.True(Cv2.ImWrite(paths[1], right));
        Assert.True(Cv2.ImWrite(paths[2], left));
        var files = paths.Select((path, index) => new DuplicateFile(path, new FileInfo(path).Length, $"hash-{index}")).ToArray();
        var images = new[]
        {
            new AnalyzedSimilarImage(files[0], 0),
            new AnalyzedSimilarImage(files[1], 0x3f),
            new AnalyzedSimilarImage(files[2], 0xfff)
        };
        Assert.True(SimilarityThresholdPolicy.GetSimilarityPercent(6) >= 90);
        Assert.True(SimilarityThresholdPolicy.GetSimilarityPercent(12) < 90);

        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(
            images, [CreateCandidateGroup(files)], 90,
            new CpuAdvancedSimilarityOptions(false, enableSsim));

        Assert.Empty(result.Groups);
        Assert.Empty(result.Issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeAsync_PairExactlyAtPHashThreshold_IsAccepted(bool enableSsim)
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "first.png");
        var secondPath = Path.Combine(directory.Path, "second.png");
        using var image = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        Cv2.Circle(image, new Point(40, 80), 20, Scalar.Black, -1);
        Assert.True(Cv2.ImWrite(firstPath, image));
        Assert.True(Cv2.ImWrite(secondPath, image));
        var files = new[]
        {
            new DuplicateFile(firstPath, new FileInfo(firstPath).Length, "first-hash"),
            new DuplicateFile(secondPath, new FileInfo(secondPath).Length, "second-hash")
        };
        var images = new[] { new AnalyzedSimilarImage(files[0], 0), new AnalyzedSimilarImage(files[1], 0x1fff) };
        Assert.Equal(80, SimilarityThresholdPolicy.GetSimilarityPercent(13));

        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(
            images, [CreateCandidateGroup(files)], 80,
            new CpuAdvancedSimilarityOptions(false, enableSsim));

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.All(group.Files, match => Assert.Equal(80, match.BestSimilarityPercent));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task AnalyzeAsync_SsimEnabled_ConfirmsNearIdenticalPerceptualCandidates()
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "first.png");
        var secondPath = Path.Combine(directory.Path, "second.png");
        using var firstImage = new Mat(160, 160, MatType.CV_8UC1);
        Cv2.Randu(firstImage, 0, 256);
        using var secondImage = firstImage.Clone();
        Cv2.Rectangle(secondImage, new Rect(10, 10, 3, 3), Scalar.Black, -1);
        Assert.True(Cv2.ImWrite(firstPath, firstImage));
        Assert.True(Cv2.ImWrite(secondPath, secondImage));

        var files = new[]
        {
            new DuplicateFile(firstPath, new FileInfo(firstPath).Length, "first-hash"),
            new DuplicateFile(secondPath, new FileInfo(secondPath).Length, "second-hash")
        };
        var analyzedImages = CreateAnalyzedImages(files);
        var candidateGroup = CreateCandidateGroup(files);

        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(
            analyzedImages,
            [candidateGroup],
            80,
            new CpuAdvancedSimilarityOptions(EnableOrbCropSearch: false, EnableSsimComparison: true));

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.True(group.Files.All(match => match.BestSimilarityPercent >= 80));
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task AnalyzeAsync_PHashCandidateWithDifferentBlackAndWhiteEdgeStructure_IsRejected()
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "circle-left.png");
        var secondPath = Path.Combine(directory.Path, "circle-right.png");
        using var firstImage = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        using var secondImage = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
        Cv2.Circle(firstImage, new Point(40, 80), 20, Scalar.Black, -1);
        Cv2.Circle(secondImage, new Point(120, 80), 20, Scalar.Black, -1);
        Assert.True(Cv2.ImWrite(firstPath, firstImage));
        Assert.True(Cv2.ImWrite(secondPath, secondImage));

        var files = new[]
        {
            new DuplicateFile(firstPath, new FileInfo(firstPath).Length, "left-hash"),
            new DuplicateFile(secondPath, new FileInfo(secondPath).Length, "right-hash")
        };
        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(
            CreateAnalyzedImages(files),
            [CreateCandidateGroup(files)],
            80,
            new CpuAdvancedSimilarityOptions(EnableOrbCropSearch: false, EnableSsimComparison: false));

        Assert.Empty(result.Groups);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task AnalyzeAsync_OrbCropSearchEnabled_FindsGeometricallyMatchedCrop()
    {
        using var directory = new TemporaryDirectory();
        var firstPath = Path.Combine(directory.Path, "full.png");
        var secondPath = Path.Combine(directory.Path, "crop.png");
        using var fullImage = new Mat(480, 640, MatType.CV_8UC1, Scalar.Black);
        var random = new Random(1024);
        for (var index = 0; index < 600; index++)
        {
            var center = new Point(random.Next(20, 620), random.Next(20, 460));
            Cv2.Circle(fullImage, center, random.Next(2, 12), new Scalar(random.Next(40, 256)), random.Next(1, 4));
        }

        for (var index = 0; index < 80; index++)
        {
            var start = new Point(random.Next(0, 640), random.Next(0, 480));
            var end = new Point(Math.Clamp(start.X + random.Next(-40, 41), 0, 639), Math.Clamp(start.Y + random.Next(-40, 41), 0, 479));
            Cv2.Line(fullImage, start, end, new Scalar(random.Next(40, 256)), 2);
        }

        using var cropped = new Mat(fullImage, new Rect(80, 60, 480, 360)).Clone();
        Assert.True(Cv2.ImWrite(firstPath, fullImage));
        Assert.True(Cv2.ImWrite(secondPath, cropped));

        var files = new[]
        {
            new DuplicateFile(firstPath, new FileInfo(firstPath).Length, "full-hash"),
            new DuplicateFile(secondPath, new FileInfo(secondPath).Length, "crop-hash")
        };
        var progress = new RecordingProgress();
        var result = await new CpuAdvancedSimilarityAnalyzer().AnalyzeAsync(
            CreateAnalyzedImages(files),
            [],
            1,
            new CpuAdvancedSimilarityOptions(EnableOrbCropSearch: true, EnableSsimComparison: false),
            progress: progress);

        Assert.Contains(progress.Reports, report => report.Stage == "ORB特徴を抽出中" && report.Total == 2);
        Assert.Contains(progress.Reports, report => report.Stage == "ORB Visual Vocabularyを作成中" && report.Total == 0);
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.Empty(result.Issues);
    }

    private static IReadOnlyList<AnalyzedSimilarImage> CreateAnalyzedImages(IReadOnlyList<DuplicateFile> files)
    {
        return files.Select((file, index) => new AnalyzedSimilarImage(file, (ulong)(index + 1))).ToArray();
    }

    private static SimilarImageGroup CreateCandidateGroup(IReadOnlyList<DuplicateFile> files)
    {
        return new SimilarImageGroup(
            1,
            files.Select(file => new SimilarImageMatch(file, 95)).ToArray());
    }

    private sealed class RecordingProgress : IProgress<SimilarImageScanProgress>
    {
        public List<SimilarImageScanProgress> Reports { get; } = [];

        public void Report(SimilarImageScanProgress value)
        {
            Reports.Add(value);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
