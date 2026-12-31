using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class CpuAdvancedSimilarityAnalyzerTests
{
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
