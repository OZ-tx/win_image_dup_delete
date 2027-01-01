using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class PerceptualImageFeatureCacheTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeAsync_CachePreservesResultsAndLoadsEachImageOncePerScan(bool enableSsim)
    {
        using var fixture = new ImageFixture(8);
        var loads = 0;
        Mat Load(string path)
        {
            loads++;
            return CpuAdvancedSimilarityAnalyzer.LoadSsimImage(path);
        }
        var analyzer = new CpuAdvancedSimilarityAnalyzer(Load);
        var options = new CpuAdvancedSimilarityOptions(false, enableSsim);
        var uncached = await analyzer.AnalyzeAsync(fixture.Images, [fixture.Group], 80, options with { FeatureCacheBudgetBytes = 0 });
        Assert.Equal(8 * 7, loads);
        loads = 0;
        var cached = await analyzer.AnalyzeAsync(fixture.Images, [fixture.Group], 80, options with { FeatureCacheBudgetBytes = 1024 * 1024 });
        Assert.Equal(8, loads);
        Assert.Empty(uncached.Issues);
        Assert.Empty(cached.Issues);
        Assert.NotEmpty(cached.Groups);
        Assert.All(cached.Groups.SelectMany(group => group.Files), match => Assert.Equal(100, match.BestSimilarityPercent));
        Assert.Equal(Describe(uncached.Groups), Describe(cached.Groups));
        await analyzer.AnalyzeAsync(fixture.Images, [fixture.Group], 80, options with { FeatureCacheBudgetBytes = 1024 * 1024 });
        Assert.Equal(16, loads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnalyzeAsync_MixedCandidatesPreserveMatchesAndScores(bool enableSsim)
    {
        using var fixture = new ImageFixture(3);
        var images = fixture.Images.ToArray();
        using (var changed = Cv2.ImRead(images[1].File.Path, ImreadModes.Grayscale))
        {
            Cv2.Rectangle(changed, new Rect(10, 10, 3, 3), Scalar.Black, -1);
            Assert.True(Cv2.ImWrite(images[1].File.Path, changed));
        }
        using (var blank = new Mat(160, 160, MatType.CV_8UC1, Scalar.White))
        {
            Assert.True(Cv2.ImWrite(images[2].File.Path, blank));
        }
        for (var index = 1; index < images.Length; index++)
        {
            var info = new FileInfo(images[index].File.Path);
            images[index] = new AnalyzedSimilarImage(images[index].File with { SizeBytes = info.Length }, (ulong)index)
            {
                LastModifiedUtc = info.LastWriteTimeUtc
            };
        }
        var group = new SimilarImageGroup(0, images.Select(item => new SimilarImageMatch(item.File, 100)).ToArray());
        var options = new CpuAdvancedSimilarityOptions(false, enableSsim);
        var analyzer = new CpuAdvancedSimilarityAnalyzer();
        var uncached = await analyzer.AnalyzeAsync(images, [group], 80, options with { FeatureCacheBudgetBytes = 0 });
        var cached = await analyzer.AnalyzeAsync(images, [group], 80, options with { FeatureCacheBudgetBytes = 1024 * 1024 });
        Assert.Empty(uncached.Issues);
        Assert.Empty(cached.Issues);
        Assert.Equal(Describe(uncached.Groups), Describe(cached.Groups));
        var matches = Assert.Single(cached.Groups).Files;
        Assert.Equal(2, matches.Count);
        Assert.DoesNotContain(matches, match => match.File.Path == images[2].File.Path);
        Assert.All(matches, match => Assert.InRange(match.BestSimilarityPercent, 80, 99));
    }

    [Fact]
    public void Cache_EvictsOnlyUnpinnedEntriesAndReleasesTransientFeatures()
    {
        using var fixture = new ImageFixture(3);
        const long budget = 160 * 160 + 1024;
        using var cache = new PerceptualImageFeatureCache(budget, false, CpuAdvancedSimilarityAnalyzer.LoadSsimImage);
        var first = cache.Acquire(fixture.Images[0], CancellationToken.None);
        var firstEdges = first.DilatedEdges;
        Assert.Equal(1, cache.Count);
        Assert.InRange(cache.RetainedBytes, 1, budget);
        var second = cache.Acquire(fixture.Images[1], CancellationToken.None);
        var secondEdges = second.DilatedEdges;
        Assert.Equal(1, cache.Count);
        Assert.False(firstEdges.IsDisposed);
        second.Dispose();
        Assert.True(secondEdges.IsDisposed);
        first.Dispose();
        Assert.False(firstEdges.IsDisposed);
        Mat thirdEdges;
        using (var third = cache.Acquire(fixture.Images[2], CancellationToken.None))
        {
            thirdEdges = third.DilatedEdges;
            Assert.True(firstEdges.IsDisposed);
            Assert.False(third.DilatedEdges.IsDisposed);
            Assert.InRange(cache.RetainedBytes, 1, budget);
            cache.Dispose();
            Assert.False(third.DilatedEdges.IsDisposed);
        }
        Assert.True(thirdEdges.IsDisposed);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.RetainedBytes);
    }

    [Fact]
    public async Task AnalyzeAsync_LoadFailureReportsBothPathsAndIsNotCached()
    {
        using var fixture = new ImageFixture(2);
        var loads = 0;
        var analyzer = new CpuAdvancedSimilarityAnalyzer(_ =>
        {
            loads++;
            throw new IOException("decode failed");
        });
        var result = await analyzer.AnalyzeAsync(fixture.Images, [fixture.Group], 80, new CpuAdvancedSimilarityOptions(false, false));
        Assert.Equal(1, loads);
        Assert.Empty(result.Groups);
        Assert.Equal(2, result.Issues.Count);
        Assert.All(fixture.Images, image => Assert.Contains(result.Issues, issue => issue.Path == image.File.Path && issue.Message.Contains("decode failed")));
        var repeated = await analyzer.AnalyzeAsync(fixture.Images, [fixture.Group], 80, new CpuAdvancedSimilarityOptions(false, false));
        Assert.Equal(2, loads);
        Assert.Equal(2, repeated.Issues.Count);
    }

    [Fact]
    public void Cache_RecentlyUsedEntrySurvivesEviction()
    {
        using var fixture = new ImageFixture(3);
        using var cache = new PerceptualImageFeatureCache(2 * (160 * 160 + 1024), false, CpuAdvancedSimilarityAnalyzer.LoadSsimImage);
        Mat firstEdges;
        Mat secondEdges;
        using (var first = cache.Acquire(fixture.Images[0], CancellationToken.None))
        {
            firstEdges = first.DilatedEdges;
        }
        using (var second = cache.Acquire(fixture.Images[1], CancellationToken.None))
        {
            secondEdges = second.DilatedEdges;
        }
        using (cache.Acquire(fixture.Images[0], CancellationToken.None))
        {
        }
        using (cache.Acquire(fixture.Images[2], CancellationToken.None))
        {
            Assert.False(firstEdges.IsDisposed);
            Assert.True(secondEdges.IsDisposed);
            Assert.Equal(2, cache.Count);
        }
    }

    [Fact]
    public void Cache_CancellationDuringLoadDisposesImageAndRetainsNothing()
    {
        using var fixture = new ImageFixture(1);
        using var cancellation = new CancellationTokenSource();
        Mat? loaded = null;
        using var cache = new PerceptualImageFeatureCache(1024 * 1024, true, path =>
        {
            loaded = CpuAdvancedSimilarityAnalyzer.LoadSsimImage(path);
            cancellation.Cancel();
            return loaded;
        });
        Assert.Throws<OperationCanceledException>(() => cache.Acquire(fixture.Images[0], cancellation.Token));
        Assert.NotNull(loaded);
        Assert.True(loaded.IsDisposed);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.RetainedBytes);
    }

    [Fact]
    public void Cache_FileChangedDuringLoadRaisesErrorAndDisposesImage()
    {
        using var fixture = new ImageFixture(1);
        Mat? loaded = null;
        using var cache = new PerceptualImageFeatureCache(1024 * 1024, true, path =>
        {
            loaded = CpuAdvancedSimilarityAnalyzer.LoadSsimImage(path);
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
            return loaded;
        });
        Assert.Throws<IOException>(() => cache.Acquire(fixture.Images[0], CancellationToken.None));
        Assert.NotNull(loaded);
        Assert.True(loaded.IsDisposed);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task AnalyzeAsync_FileChangedAfterCachingExcludesAffectedPairs()
    {
        using var fixture = new ImageFixture(3);
        var calls = 0;
        Mat Load(string path)
        {
            calls++;
            if (calls == 2)
            {
                var changed = fixture.Images[0].File.Path;
                File.SetLastWriteTimeUtc(changed, File.GetLastWriteTimeUtc(changed).AddMinutes(1));
            }
            return CpuAdvancedSimilarityAnalyzer.LoadSsimImage(path);
        }
        var result = await new CpuAdvancedSimilarityAnalyzer(Load).AnalyzeAsync(
            fixture.Images, [fixture.Group], 80,
            new CpuAdvancedSimilarityOptions(false, false) { FeatureCacheBudgetBytes = 1024 * 1024 });
        Assert.Contains(result.Issues, issue => issue.Path == fixture.Images[0].File.Path);
        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.DoesNotContain(group.Files, match => match.File.Path == fixture.Images[0].File.Path);
    }

    private static string[] Describe(IReadOnlyList<SimilarImageGroup> groups) => groups
        .Select(group => $"{group.PerceptualHash}:{string.Join(',', group.Files.Select(match => $"{match.File.Path}:{match.BestSimilarityPercent}"))}")
        .ToArray();

    private sealed class ImageFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete-Features-{Guid.NewGuid():N}");

        public ImageFixture(int count)
        {
            Directory.CreateDirectory(_directory);
            using var image = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
            for (var index = 0; index < 12; index++)
            {
                Cv2.Line(image, new Point(5, 5 + index * 12), new Point(155, 8 + index * 12), Scalar.Black, 2);
            }
            var images = new List<AnalyzedSimilarImage>();
            for (var index = 0; index < count; index++)
            {
                var path = Path.Combine(_directory, $"{index}.png");
                Assert.True(Cv2.ImWrite(path, image));
                var info = new FileInfo(path);
                images.Add(new AnalyzedSimilarImage(new DuplicateFile(path, info.Length, $"hash-{index}"), 0)
                {
                    LastModifiedUtc = info.LastWriteTimeUtc
                });
            }
            Images = images;
            Group = new SimilarImageGroup(0, images.Select(item => new SimilarImageMatch(item.File, 100)).ToArray());
        }

        public IReadOnlyList<AnalyzedSimilarImage> Images { get; }
        public SimilarImageGroup Group { get; }

        public void Dispose()
        {
            foreach (var image in Images)
            {
                File.Delete(image.File.Path);
            }
            Directory.Delete(_directory);
        }
    }
}
