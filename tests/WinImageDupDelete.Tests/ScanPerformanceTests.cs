using System.Diagnostics;
using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Core.Configuration;
using WinImageDupDelete.Infrastructure.Analysis;
using Xunit.Abstractions;

namespace WinImageDupDelete.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class ScanPerformanceFactAttribute : FactAttribute
{
    public ScanPerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WIN_IMAGE_DUP_RUN_PERF_TESTS") != "1")
        {
            Skip = "Set WIN_IMAGE_DUP_RUN_PERF_TESTS=1 to run the synthetic scan measurement.";
        }
    }
}

public sealed class ScanPerformanceTests(ITestOutputHelper output)
{
    [ScanPerformanceFact]
    public async Task SyntheticAdvancedSimilarity_ReportsDecodeCountsTimeAndMemory()
    {
        const int fileCount = 50;
        var root = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete-FeaturesPerformance-{Guid.NewGuid():N}");
        var paths = new List<string>();
        Directory.CreateDirectory(root);
        try
        {
            using var image = new Mat(160, 160, MatType.CV_8UC1, Scalar.White);
            for (var index = 0; index < 12; index++)
            {
                Cv2.Line(image, new Point(5, 5 + index * 12), new Point(155, 8 + index * 12), Scalar.Black, 2);
            }
            var images = new List<AnalyzedSimilarImage>();
            for (var index = 0; index < fileCount; index++)
            {
                var path = Path.Combine(root, $"{index:D3}.png");
                paths.Add(path);
                Assert.True(Cv2.ImWrite(path, image));
                var info = new FileInfo(path);
                images.Add(new AnalyzedSimilarImage(new DuplicateFile(path, info.Length, $"synthetic-hash-{index}"), 0)
                {
                    LastModifiedUtc = info.LastWriteTimeUtc
                });
            }
            var group = new SimilarImageGroup(0, images.Select(item => new SimilarImageMatch(item.File, 100)).ToArray());
            var decodes = 0;
            Mat Load(string path)
            {
                decodes++;
                return CpuAdvancedSimilarityAnalyzer.LoadSsimImage(path);
            }
            var analyzer = new CpuAdvancedSimilarityAnalyzer(Load);
            var options = new CpuAdvancedSimilarityOptions(false, false);
            var uncached = await SampleAsync(() => analyzer.AnalyzeAsync(images, [group], 80, options with { FeatureCacheBudgetBytes = 0 }));
            var uncachedDecodes = decodes;
            decodes = 0;
            var cached = await SampleAsync(() => analyzer.AnalyzeAsync(images, [group], 80, options with { FeatureCacheBudgetBytes = 4 * 1024 * 1024 }));
            Assert.Equal(fileCount * (fileCount - 1), uncachedDecodes);
            Assert.Equal(fileCount, decodes);
            Assert.Empty(uncached.Result.Issues);
            Assert.Empty(cached.Result.Issues);
            var first = Assert.Single(uncached.Result.Groups);
            var second = Assert.Single(cached.Result.Groups);
            Assert.Equal(first.Files, second.Files);
            output.WriteLine($"advanced_files={fileCount} image=synthetic_png_160x160 identity=synthetic_unique_sha ssim=off orb=off order=uncached_then_cached os_cache=uncontrolled cache_bytes=4194304 uncached_decodes={uncachedDecodes} cached_decodes={decodes} uncached_ms={uncached.Elapsed.TotalMilliseconds:F0} cached_ms={cached.Elapsed.TotalMilliseconds:F0} uncached_peak_private_bytes={uncached.PeakPrivateBytes} cached_peak_private_bytes={cached.PeakPrivateBytes} uncached_peak_working_set_bytes={uncached.PeakWorkingSetBytes} cached_peak_working_set_bytes={cached.PeakWorkingSetBytes}");
        }
        finally
        {
            foreach (var path in paths)
            {
                File.Delete(path);
            }
            Directory.Delete(root);
        }
    }

    [ScanPerformanceFact]
    public async Task SyntheticDuplicateScan_ReportsTimeAndProcessMemoryForBudgetTiers()
    {
        const int fileCount = 5000;
        const int groupCount = 50;
        const int bytesPerFile = 8192;
        const long lowBudget = 256L * 1024 * 1024;
        const long highBudget = 1024L * 1024 * 1024;
        var root = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete-Performance-{Guid.NewGuid():N}");
        var databasePath = Path.Combine(root, "analysis.db");
        var created = new List<string>(fileCount);
        Directory.CreateDirectory(root);
        try
        {
            var variants = Enumerable.Range(0, groupCount).Select(index =>
            {
                var bytes = new byte[bytesPerFile];
                BitConverter.TryWriteBytes(bytes.AsSpan(), index);
                return bytes;
            }).ToArray();
            for (var index = 0; index < fileCount; index++)
            {
                var path = Path.Combine(root, $"{index:D5}.jpg");
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(path);
                await stream.WriteAsync(variants[index % groupCount]);
            }

            var low = await MeasureAsync(root, lowBudget);
            var high = await MeasureAsync(root, highBudget);
            foreach (var measurement in new[] { low, high })
            {
                Assert.Equal(fileCount, measurement.Result.DiscoveredImageCount);
                Assert.Equal(fileCount, measurement.Result.HashedFileCount);
                Assert.Equal(groupCount, measurement.Result.Groups.Count);
                Assert.All(measurement.Result.Groups, group => Assert.Equal(fileCount / groupCount, group.Files.Count));
                Assert.Empty(measurement.Result.Issues);
                output.WriteLine($"budget={measurement.BudgetBytes} elapsed_ms={measurement.Elapsed.TotalMilliseconds:F0} peak_private_bytes={measurement.PeakPrivateBytes} peak_working_set_bytes={measurement.PeakWorkingSetBytes} hash_parallelism={measurement.Limits.HashConcurrency} buffer_bytes={measurement.Limits.HashBufferBytes}");
            }
            Assert.Equal(low.Result.Groups.Select(group => group.Sha256), high.Result.Groups.Select(group => group.Sha256));
            output.WriteLine($"input_files={fileCount} bytes_per_file={bytesPerFile} groups={groupCount} analysis_db=disabled os_cache=uncontrolled order=low_then_high");

            var pixels = Enumerable.Range(0, groupCount).Select(index =>
            {
                var data = new byte[32 * 32 * 4];
                new Random(index).NextBytes(data);
                return data;
            }).ToArray();
            var decodeCount = 0;
            Task<byte[]> Decode(string path, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref decodeCount);
                var index = int.Parse(Path.GetFileNameWithoutExtension(path), System.Globalization.CultureInfo.InvariantCulture);
                return Task.FromResult(pixels[index % groupCount]);
            }
            var store = new SqliteAnalysisResultStore(databasePath);
            store.Initialize();
            var scanner = new SimilarImageScanner();
            var limits = MemoryLimitPolicy.CreateScanLimits(highBudget, Environment.ProcessorCount);
            var initial = await SampleAsync(() => scanner.ScanAsync(created, 100, Decode, resultStore: store, resourceLimits: limits));
            var initialDecodes = decodeCount;
            var repeated = await SampleAsync(() => scanner.ScanAsync(created, 100, Decode, resultStore: store, resourceLimits: limits));
            Assert.Equal(fileCount, initialDecodes);
            Assert.Equal(initialDecodes, decodeCount);
            Assert.Equal(fileCount, initial.Result.SuccessfulFileCount);
            Assert.Equal(initial.Result.AnalyzedImages, repeated.Result.AnalyzedImages);
            Assert.Empty(initial.Result.Issues);
            Assert.Empty(repeated.Result.Issues);
            output.WriteLine($"similar_input_files={fileCount} decoder=synthetic_rgba backend=cpu analysis_db=sqlite os_cache=uncontrolled initial_ms={initial.Elapsed.TotalMilliseconds:F0} repeated_ms={repeated.Elapsed.TotalMilliseconds:F0} initial_decodes={initialDecodes} repeated_decodes={decodeCount - initialDecodes} initial_peak_private_bytes={initial.PeakPrivateBytes} repeated_peak_private_bytes={repeated.PeakPrivateBytes} initial_peak_working_set_bytes={initial.PeakWorkingSetBytes} repeated_peak_working_set_bytes={repeated.PeakWorkingSetBytes}");
        }
        finally
        {
            foreach (var path in created)
            {
                File.Delete(path);
            }
            File.Delete(databasePath);
            File.Delete(databasePath + "-wal");
            File.Delete(databasePath + "-shm");
            File.Delete(databasePath + "-journal");
            Directory.Delete(root, recursive: false);
        }
    }

    private static async Task<Measurement> MeasureAsync(string root, long budget)
    {
        var limits = MemoryLimitPolicy.CreateScanLimits(budget, Environment.ProcessorCount);
        var sampled = await SampleAsync(() => new DuplicateScanner().ScanAsync(root, resourceLimits: limits));
        return new Measurement(budget, limits, sampled.Elapsed, sampled.Result, sampled.PeakPrivateBytes, sampled.PeakWorkingSetBytes);
    }

    private static async Task<Sample<T>> SampleAsync<T>(Func<Task<T>> action)
    {
        using var stop = new CancellationTokenSource();
        using var baseline = Process.GetCurrentProcess();
        baseline.Refresh();
        long peakPrivate = baseline.PrivateMemorySize64;
        long peakWorkingSet = baseline.WorkingSet64;
        var sampler = Task.Run(async () =>
        {
            using var process = Process.GetCurrentProcess();
            do
            {
                process.Refresh();
                peakPrivate = Math.Max(peakPrivate, process.PrivateMemorySize64);
                peakWorkingSet = Math.Max(peakWorkingSet, process.WorkingSet64);
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(20), stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
            } while (!stop.IsCancellationRequested);
        });
        var timer = Stopwatch.StartNew();
        T result;
        try
        {
            result = await action();
            timer.Stop();
        }
        finally
        {
            stop.Cancel();
            await sampler;
        }
        return new Sample<T>(result, timer.Elapsed, peakPrivate, peakWorkingSet);
    }

    private sealed record Measurement(long BudgetBytes, ScanResourceLimits Limits, TimeSpan Elapsed,
        DuplicateScanResult Result, long PeakPrivateBytes, long PeakWorkingSetBytes);

    private sealed record Sample<T>(T Result, TimeSpan Elapsed, long PeakPrivateBytes, long PeakWorkingSetBytes);
}
