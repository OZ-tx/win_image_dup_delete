using System.Collections.Concurrent;
using System.Security;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Core.Analysis;

public sealed class SimilarImageScanner
{
    private const int AnalysisMethodVersion = 1;

    public async Task<SimilarImageScanResult> ScanAsync(
        IReadOnlyList<string> imagePaths,
        int minimumSimilarityPercent,
        Func<string, CancellationToken, Task<byte[]>> decodePixelsAsync,
        IProgress<SimilarImageScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        IPerceptualHashComputer? hashComputer = null,
        IAnalysisResultStore? resultStore = null,
        ScanResourceLimits? resourceLimits = null)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);
        ArgumentNullException.ThrowIfNull(decodePixelsAsync);
        resourceLimits ??= MemoryLimitPolicy.CreateScanLimits(long.MaxValue, Environment.ProcessorCount);
        resourceLimits.Validate();
        var maximumHammingDistance = SimilarityThresholdPolicy.GetMaximumHammingDistance(minimumSimilarityPercent);

        var files = new List<AnalyzedSimilarImage>();
        var issues = new ConcurrentBag<ScanIssue>();
        var computer = hashComputer ?? new CpuPerceptualHashComputer();
        var completed = 0;
        progress?.Report(new SimilarImageScanProgress(0, imagePaths.Count, "類似画像を分析中"));

        for (var batchStart = 0; batchStart < imagePaths.Count; batchStart += resourceLimits.SimilarBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchLength = Math.Min(resourceLimits.SimilarBatchSize, imagePaths.Count - batchStart);
            var batchPaths = imagePaths.Skip(batchStart).Take(batchLength).ToArray();
            var cachedRecords = resultStore?.FindByPaths(batchPaths) ?? new Dictionary<string, AnalyzedFileRecord>(StringComparer.OrdinalIgnoreCase);
            var decoded = new DecodedSimilarImage?[batchLength];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, batchLength),
                new ParallelOptions
                {
                    CancellationToken = cancellationToken,
                    MaxDegreeOfParallelism = resourceLimits.SimilarConcurrency
                },
                async (batchIndex, token) =>
                {
                    var path = imagePaths[batchStart + batchIndex];
                    try
                    {
                        cachedRecords.TryGetValue(path, out var cachedRecord);
                        decoded[batchIndex] = await AnalyzeFileAsync(path, decodePixelsAsync, cachedRecord, resourceLimits.HashBufferBytes, token).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (
                        IsFileSystemException(exception) ||
                        exception is CryptographicException or NotSupportedException or COMException)
                    {
                        issues.Add(new ScanIssue(path, exception.Message));
                    }
                }).ConfigureAwait(false);

            var successful = decoded.Where(image => image is not null).Select(image => image!).ToArray();
            var hashCandidates = successful.Where(image => image.CachedPerceptualHash is null).ToArray();
            var hashes = hashCandidates.Length == 0
                ? []
                : computer.ComputeHashes(hashCandidates.Select(image => image.Pixels!).ToArray(), cancellationToken);
            if (hashes.Length != hashCandidates.Length)
            {
                throw new InvalidOperationException("The perceptual hash backend returned an unexpected number of hashes.");
            }

            var hashesByPath = hashCandidates
                .Select((image, index) => (image.File.Path, Hash: hashes[index]))
                .ToDictionary(item => item.Path, item => item.Hash, StringComparer.OrdinalIgnoreCase);
            var updatedCacheRecords = new List<AnalyzedFileRecord>(successful.Length);
            foreach (var image in successful)
            {
                var perceptualHash = image.CachedPerceptualHash ?? hashesByPath[image.File.Path];
                files.Add(new AnalyzedSimilarImage(image.File, perceptualHash) { LastModifiedUtc = image.LastModifiedUtc });
                if (image.Pixels is not null)
                {
                    updatedCacheRecords.Add(new AnalyzedFileRecord(
                        image.File.Path,
                        image.File.SizeBytes,
                        image.LastModifiedUtc,
                        image.File.Sha256,
                        AnalysisMethodVersion,
                        DateTimeOffset.UtcNow,
                        perceptualHash));
                }
            }

            resultStore?.UpsertRange(updatedCacheRecords);
            completed += batchLength;
            progress?.Report(new SimilarImageScanProgress(completed, imagePaths.Count, "類似画像を分析中"));
        }

        var groups = FindGroups(files.ToArray(), maximumHammingDistance, progress, cancellationToken);
        return new SimilarImageScanResult(
            imagePaths.Count,
            files.Count,
            files.ToArray(),
            groups,
            issues.OrderBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static async Task<DecodedSimilarImage> AnalyzeFileAsync(
        string path,
        Func<string, CancellationToken, Task<byte[]>> decodePixelsAsync,
        AnalyzedFileRecord? cachedRecord,
        int bufferSize,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(path);
        fileInfo.Refresh();
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("ファイルが見つかりません。", path);
        }

        var originalLength = fileInfo.Length;
        var originalLastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
        var lastModifiedUtc = new DateTimeOffset(originalLastWriteTimeUtc, TimeSpan.Zero);
        var cacheIsReusable = cachedRecord is not null &&
            cachedRecord.AnalysisMethodVersion == AnalysisMethodVersion &&
            cachedRecord.FileSize == originalLength &&
            cachedRecord.LastModifiedUtc.UtcDateTime.Ticks == lastModifiedUtc.UtcDateTime.Ticks;
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != originalLength)
        {
            throw new IOException("分析の開始時にファイルサイズが変わりました。");
        }

        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        if (stream.Length != originalLength)
        {
            throw new IOException("分析中にファイルサイズが変わったため、類似判定結果を破棄しました。");
        }

        var sha256 = Convert.ToHexString(hash);
        cacheIsReusable = cacheIsReusable &&
            string.Equals(cachedRecord!.Sha256, sha256, StringComparison.OrdinalIgnoreCase);
        if (cacheIsReusable && cachedRecord!.PerceptualHash is ulong cachedHash)
        {
            fileInfo.Refresh();
            if (!fileInfo.Exists || fileInfo.Length != originalLength || fileInfo.LastWriteTimeUtc != originalLastWriteTimeUtc)
            {
                throw new IOException("キャッシュ確認中にファイルが変更されたため、類似判定結果を破棄しました。");
            }

            return new DecodedSimilarImage(
                new DuplicateFile(path, originalLength, sha256),
                null,
                cachedHash,
                lastModifiedUtc);
        }

        var pixels = await decodePixelsAsync(path, cancellationToken).ConfigureAwait(false);
        if (pixels.Length != 32 * 32 * 4)
        {
            throw new ArgumentException("デコーダーは32×32のRGBAピクセルを返す必要があります。", nameof(decodePixelsAsync));
        }

        cancellationToken.ThrowIfCancellationRequested();
        fileInfo.Refresh();
        if (!fileInfo.Exists || fileInfo.Length != originalLength || stream.Length != originalLength || fileInfo.LastWriteTimeUtc != originalLastWriteTimeUtc)
        {
            throw new IOException("分析中にファイルが変更されたため、類似判定結果を破棄しました。");
        }

        return new DecodedSimilarImage(
            new DuplicateFile(path, originalLength, sha256),
            pixels,
            cacheIsReusable ? cachedRecord!.PerceptualHash : null,
            lastModifiedUtc);
    }

    private static IReadOnlyList<SimilarImageGroup> FindGroups(
        AnalyzedSimilarImage[] images,
        int maximumHammingDistance,
        IProgress<SimilarImageScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new SimilarImageScanProgress(0, images.Length, "pHash候補グループを整理中"));
        var disjointSet = new DisjointSet(images.Length);
        var bestDistances = new int[images.Length];
        Array.Fill(bestDistances, int.MaxValue);
        var tree = new HammingBallTree();
        var matches = 0;

        var reportInterval = Math.Max(1, images.Length / 100);
        for (var index = 0; index < images.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = images[index];
            foreach (var candidateIndex in tree.FindWithinDistance(current.PerceptualHash, maximumHammingDistance))
            {
                var candidate = images[candidateIndex];
                if (string.Equals(candidate.File.Sha256, current.File.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var distance = PerceptualHash.GetHammingDistance(candidate.PerceptualHash, current.PerceptualHash);
                disjointSet.Union(index, candidateIndex);
                bestDistances[index] = Math.Min(bestDistances[index], distance);
                bestDistances[candidateIndex] = Math.Min(bestDistances[candidateIndex], distance);
                matches++;
            }

            tree.Add(current.PerceptualHash, index);
            if ((index + 1) % reportInterval == 0 || index + 1 == images.Length)
            {
                progress?.Report(new SimilarImageScanProgress(index + 1, images.Length, "pHash候補グループを整理中"));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new SimilarImageScanProgress(0, 0, "類似画像グループを確定中"));
        if (matches == 0)
        {
            return [];
        }

        return Enumerable.Range(0, images.Length)
            .Where(index => bestDistances[index] != int.MaxValue)
            .GroupBy(disjointSet.Find)
            .Select(component =>
            {
                var members = component
                    .Select(index => new SimilarImageMatch(
                        images[index].File,
                        SimilarityThresholdPolicy.GetSimilarityPercent(bestDistances[index])))
                    .OrderByDescending(match => match.BestSimilarityPercent)
                    .ThenBy(match => match.File.Path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var groupHash = images[component.First()].PerceptualHash;
                return new SimilarImageGroup(groupHash, members);
            })
            .OrderByDescending(group => group.Files.Count)
            .ThenBy(group => group.Files[0].File.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsFileSystemException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
    }

    private sealed record DecodedSimilarImage(
        DuplicateFile File,
        byte[]? Pixels,
        ulong? CachedPerceptualHash,
        DateTimeOffset LastModifiedUtc);

    private sealed class HammingBallTree
    {
        private Node? _root;

        public void Add(ulong hash, int index)
        {
            if (_root is null)
            {
                _root = new Node(hash, index);
                return;
            }

            var current = _root;
            while (true)
            {
                var distance = PerceptualHash.GetHammingDistance(hash, current.Hash);
                if (distance == 0)
                {
                    current.Indices.Add(index);
                    return;
                }

                if (!current.Children.TryGetValue(distance, out var child))
                {
                    current.Children.Add(distance, new Node(hash, index));
                    return;
                }

                current = child;
            }
        }

        public IReadOnlyList<int> FindWithinDistance(ulong hash, int maximumDistance)
        {
            if (_root is null)
            {
                return [];
            }

            var matches = new List<int>();
            var pending = new Stack<Node>();
            pending.Push(_root);
            while (pending.TryPop(out var node))
            {
                var distance = PerceptualHash.GetHammingDistance(hash, node.Hash);
                if (distance <= maximumDistance)
                {
                    matches.AddRange(node.Indices);
                }

                var minimumChildDistance = distance - maximumDistance;
                var maximumChildDistance = distance + maximumDistance;
                foreach (var child in node.Children)
                {
                    if (child.Key >= minimumChildDistance && child.Key <= maximumChildDistance)
                    {
                        pending.Push(child.Value);
                    }
                }
            }

            return matches;
        }

        private sealed class Node(ulong hash, int index)
        {
            public ulong Hash { get; } = hash;
            public List<int> Indices { get; } = [index];
            public Dictionary<int, Node> Children { get; } = [];
        }
    }

    private sealed class DisjointSet(int count)
    {
        private readonly int[] _parents = Enumerable.Range(0, count).ToArray();
        private readonly byte[] _ranks = new byte[count];

        public int Find(int item)
        {
            if (_parents[item] != item)
            {
                _parents[item] = Find(_parents[item]);
            }

            return _parents[item];
        }

        public void Union(int left, int right)
        {
            var leftRoot = Find(left);
            var rightRoot = Find(right);
            if (leftRoot == rightRoot)
            {
                return;
            }

            if (_ranks[leftRoot] < _ranks[rightRoot])
            {
                _parents[leftRoot] = rightRoot;
            }
            else if (_ranks[leftRoot] > _ranks[rightRoot])
            {
                _parents[rightRoot] = leftRoot;
            }
            else
            {
                _parents[rightRoot] = leftRoot;
                _ranks[leftRoot]++;
            }
        }
    }
}
