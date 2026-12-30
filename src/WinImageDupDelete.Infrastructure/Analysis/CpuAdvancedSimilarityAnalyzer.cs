using System.Numerics;
using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Analysis;

public sealed class CpuAdvancedSimilarityAnalyzer
{
    private const int MaximumOrbFeaturesPerImage = 400;
    private const int MaximumVocabularyDescriptors = 2048;
    private const int VisualVocabularySize = 48;
    private const int VocabularyIterations = 4;
    private const int MaximumCandidatesPerImage = 200;
    private const int MaximumCandidatePairs = 100_000;
    private const int DescriptorSize = 32;

    public Task<CpuAdvancedSimilarityResult> AnalyzeAsync(
        IReadOnlyList<AnalyzedSimilarImage> analyzedImages,
        IReadOnlyList<SimilarImageGroup> perceptualHashGroups,
        int minimumSimilarityPercent,
        CpuAdvancedSimilarityOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(analyzedImages);
        ArgumentNullException.ThrowIfNull(perceptualHashGroups);
        ArgumentNullException.ThrowIfNull(options);
        SimilarityThresholdPolicy.GetMaximumHammingDistance(minimumSimilarityPercent);
        return Task.Run(
            () => Analyze(analyzedImages, perceptualHashGroups, minimumSimilarityPercent, options, cancellationToken),
            cancellationToken);
    }

    private static CpuAdvancedSimilarityResult Analyze(
        IReadOnlyList<AnalyzedSimilarImage> analyzedImages,
        IReadOnlyList<SimilarImageGroup> perceptualHashGroups,
        int minimumSimilarityPercent,
        CpuAdvancedSimilarityOptions options,
        CancellationToken cancellationToken)
    {
        var files = analyzedImages.Select(image => image.File).ToArray();
        var hashesByPath = analyzedImages.ToDictionary(image => image.File.Path, image => image.PerceptualHash, StringComparer.OrdinalIgnoreCase);
        var issues = new Dictionary<string, ScanIssue>(StringComparer.OrdinalIgnoreCase);
        var confirmedGroups = new List<SimilarImageGroup>();
        if (options.EnableSsimComparison)
        {
            AddSsimMatches(files, hashesByPath, perceptualHashGroups, minimumSimilarityPercent, confirmedGroups, issues, cancellationToken);
        }
        else
        {
            confirmedGroups.AddRange(perceptualHashGroups);
        }

        if (options.EnableOrbCropSearch)
        {
            AddOrbCropMatches(files, hashesByPath, minimumSimilarityPercent, confirmedGroups, issues, cancellationToken);
        }

        return new CpuAdvancedSimilarityResult(
            SimilarImageGroupMerger.Merge(confirmedGroups.ToArray()),
            issues.Values.OrderBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void AddSsimMatches(
        IReadOnlyList<DuplicateFile> files,
        IReadOnlyDictionary<string, ulong> hashesByPath,
        IReadOnlyList<SimilarImageGroup> groups,
        int minimumSimilarityPercent,
        ICollection<SimilarImageGroup> matches,
        IDictionary<string, ScanIssue> issues,
        CancellationToken cancellationToken)
    {
        var filesByPath = files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var comparedPairs = new HashSet<(string First, string Second)>(FilePairComparer.Instance);
        foreach (var group in groups)
        {
            for (var firstIndex = 0; firstIndex < group.Files.Count; firstIndex++)
            {
                for (var secondIndex = firstIndex + 1; secondIndex < group.Files.Count; secondIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var firstMatch = group.Files[firstIndex];
                    var secondMatch = group.Files[secondIndex];
                    var firstPath = firstMatch.File.Path;
                    var secondPath = secondMatch.File.Path;
                    if (!comparedPairs.Add((firstPath, secondPath)) ||
                        !filesByPath.TryGetValue(firstPath, out var firstFile) ||
                        !filesByPath.TryGetValue(secondPath, out var secondFile) ||
                        string.Equals(firstFile.Sha256, secondFile.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        var similarityPercent = CalculateSsimPercent(firstPath, secondPath);
                        if (similarityPercent >= minimumSimilarityPercent)
                        {
                            matches.Add(CreatePairGroup(firstMatch.File, secondMatch.File, hashesByPath[firstPath], similarityPercent));
                        }
                    }
                    catch (Exception exception) when (IsImageProcessingException(exception))
                    {
                        AddIssue(issues, firstPath, exception.Message);
                        AddIssue(issues, secondPath, exception.Message);
                    }
                }
            }
        }
    }

    private static void AddOrbCropMatches(
        IReadOnlyList<DuplicateFile> files,
        IReadOnlyDictionary<string, ulong> hashesByPath,
        int minimumSimilarityPercent,
        ICollection<SimilarImageGroup> matches,
        IDictionary<string, ScanIssue> issues,
        CancellationToken cancellationToken)
    {
        var imageFeatures = new List<ImageFeatures>(files.Count);
        using var orb = ORB.Create(MaximumOrbFeaturesPerImage, 1.2f, 8);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var gray = LoadAnalysisImage(file.Path);
                using var descriptors = new Mat();
                using var mask = new Mat();
                orb.DetectAndCompute(gray, mask, out var keypoints, descriptors);
                var descriptorRows = Math.Min(descriptors.Rows, MaximumOrbFeaturesPerImage);
                var binaryDescriptors = new byte[descriptorRows][];
                for (var row = 0; row < descriptorRows; row++)
                {
                    var descriptor = new byte[DescriptorSize];
                    for (var column = 0; column < DescriptorSize; column++)
                    {
                        descriptor[column] = descriptors.At<byte>(row, column);
                    }

                    binaryDescriptors[row] = descriptor;
                }

                imageFeatures.Add(new ImageFeatures(file, keypoints.Take(descriptorRows).Select(point => point.Pt).ToArray(), binaryDescriptors));
            }
            catch (Exception exception) when (IsImageProcessingException(exception))
            {
                AddIssue(issues, file.Path, exception.Message);
                imageFeatures.Add(new ImageFeatures(file, [], []));
            }
        }

        var usableImages = imageFeatures.Where(image => image.Descriptors.Length >= 4).ToArray();
        if (usableImages.Length < 2)
        {
            return;
        }

        var vocabularySampleList = new List<byte[]>(MaximumVocabularyDescriptors);
        for (var descriptorOffset = 0; descriptorOffset < 64 && vocabularySampleList.Count < MaximumVocabularyDescriptors; descriptorOffset++)
        {
            foreach (var image in usableImages)
            {
                if (descriptorOffset < image.Descriptors.Length)
                {
                    vocabularySampleList.Add(image.Descriptors[descriptorOffset]);
                    if (vocabularySampleList.Count == MaximumVocabularyDescriptors)
                    {
                        break;
                    }
                }
            }
        }

        var vocabularySamples = vocabularySampleList.ToArray();
        if (vocabularySamples.Length < 2)
        {
            return;
        }

        var vocabulary = BuildBinaryVisualVocabulary(vocabularySamples);
        var histograms = usableImages.ToDictionary(
            image => image.File.Path,
            image => BuildHistogram(image.Descriptors, vocabulary),
            StringComparer.OrdinalIgnoreCase);
        var candidatePairs = FindVisualVocabularyCandidates(usableImages, histograms, cancellationToken);

        foreach (var (firstIndex, secondIndex) in candidatePairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = usableImages[firstIndex];
            var second = usableImages[secondIndex];
            if (string.Equals(first.File.Sha256, second.File.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var score = MatchWithRansac(first, second, cancellationToken);
            if (score is int similarityPercent && similarityPercent >= minimumSimilarityPercent)
            {
                matches.Add(CreatePairGroup(first.File, second.File, hashesByPath[first.File.Path], similarityPercent));
            }
        }
    }

    private static byte[][] BuildBinaryVisualVocabulary(byte[][] descriptors)
    {
        var centerCount = Math.Min(VisualVocabularySize, descriptors.Length);
        var vocabulary = new byte[centerCount][];
        for (var center = 0; center < centerCount; center++)
        {
            var descriptorIndex = (int)((long)center * descriptors.Length / centerCount);
            vocabulary[center] = descriptors[descriptorIndex].ToArray();
        }

        var assignments = new int[descriptors.Length];
        for (var iteration = 0; iteration < VocabularyIterations; iteration++)
        {
            var counts = new int[centerCount];
            var bitCounts = new int[centerCount, DescriptorSize * 8];
            for (var descriptorIndex = 0; descriptorIndex < descriptors.Length; descriptorIndex++)
            {
                var bestCenter = 0;
                var bestDistance = int.MaxValue;
                for (var centerIndex = 0; centerIndex < centerCount; centerIndex++)
                {
                    var distance = HammingDistance(descriptors[descriptorIndex], vocabulary[centerIndex]);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestCenter = centerIndex;
                    }
                }

                assignments[descriptorIndex] = bestCenter;
                counts[bestCenter]++;
                for (var byteIndex = 0; byteIndex < DescriptorSize; byteIndex++)
                {
                    var value = descriptors[descriptorIndex][byteIndex];
                    for (var bit = 0; bit < 8; bit++)
                    {
                        bitCounts[bestCenter, (byteIndex * 8) + bit] += (value >> bit) & 1;
                    }
                }
            }

            for (var centerIndex = 0; centerIndex < centerCount; centerIndex++)
            {
                if (counts[centerIndex] == 0)
                {
                    continue;
                }

                var center = new byte[DescriptorSize];
                for (var bitIndex = 0; bitIndex < DescriptorSize * 8; bitIndex++)
                {
                    if (bitCounts[centerIndex, bitIndex] * 2 >= counts[centerIndex])
                    {
                        center[bitIndex / 8] |= (byte)(1 << (bitIndex % 8));
                    }
                }

                vocabulary[centerIndex] = center;
            }
        }

        return vocabulary;
    }

    private static int[] BuildHistogram(byte[][] descriptors, byte[][] vocabulary)
    {
        var histogram = new int[vocabulary.Length];
        foreach (var descriptor in descriptors)
        {
            var bestCenter = 0;
            var bestDistance = int.MaxValue;
            for (var centerIndex = 0; centerIndex < vocabulary.Length; centerIndex++)
            {
                var distance = HammingDistance(descriptor, vocabulary[centerIndex]);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestCenter = centerIndex;
                }
            }

            histogram[bestCenter]++;
        }

        return histogram;
    }

    private static IReadOnlyList<(int First, int Second)> FindVisualVocabularyCandidates(
        IReadOnlyList<ImageFeatures> images,
        IReadOnlyDictionary<string, int[]> histograms,
        CancellationToken cancellationToken)
    {
        var postings = new Dictionary<int, List<int>>();
        for (var imageIndex = 0; imageIndex < images.Count; imageIndex++)
        {
            var histogram = histograms[images[imageIndex].File.Path];
            for (var word = 0; word < histogram.Length; word++)
            {
                if (histogram[word] == 0)
                {
                    continue;
                }

                if (!postings.TryGetValue(word, out var posting))
                {
                    posting = [];
                    postings.Add(word, posting);
                }

                posting.Add(imageIndex);
            }
        }

        var overlaps = new Dictionary<long, int>();
        var maximumPostingSize = Math.Max(32, images.Count / 10);
        foreach (var posting in postings.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (posting.Count > maximumPostingSize)
            {
                continue;
            }

            for (var firstOffset = 0; firstOffset < posting.Count; firstOffset++)
            {
                var firstIndex = posting[firstOffset];
                var maximumOffset = Math.Min(posting.Count, firstOffset + 1 + MaximumCandidatesPerImage);
                for (var secondOffset = firstOffset + 1; secondOffset < maximumOffset; secondOffset++)
                {
                    var secondIndex = posting[secondOffset];
                    var key = PairKey(firstIndex, secondIndex);
                    if (!overlaps.TryAdd(key, 1))
                    {
                        overlaps[key]++;
                    }

                    if (overlaps.Count >= MaximumCandidatePairs)
                    {
                        break;
                    }
                }

                if (overlaps.Count >= MaximumCandidatePairs)
                {
                    break;
                }
            }

            if (overlaps.Count >= MaximumCandidatePairs)
            {
                break;
            }
        }

        return overlaps
            .Where(pair =>
            {
                var firstIndex = (int)(pair.Key >> 32);
                var secondIndex = (int)(pair.Key & uint.MaxValue);
                var firstWordCount = histograms[images[firstIndex].File.Path].Count(count => count > 0);
                var secondWordCount = histograms[images[secondIndex].File.Path].Count(count => count > 0);
                return pair.Value / Math.Sqrt(Math.Max(1, firstWordCount * secondWordCount)) >= 0.12;
            })
            .Select(pair => ((int)(pair.Key >> 32), (int)(pair.Key & uint.MaxValue)))
            .ToArray();
    }

    private static int? MatchWithRansac(ImageFeatures first, ImageFeatures second, CancellationToken cancellationToken)
    {
        var sourcePoints = new List<Point2d>();
        var destinationPoints = new List<Point2d>();
        foreach (var firstDescriptor in Enumerable.Range(0, first.Descriptors.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bestDistance = int.MaxValue;
            var secondBestDistance = int.MaxValue;
            var bestIndex = -1;
            for (var secondDescriptor = 0; secondDescriptor < second.Descriptors.Length; secondDescriptor++)
            {
                var distance = HammingDistance(first.Descriptors[firstDescriptor], second.Descriptors[secondDescriptor]);
                if (distance < bestDistance)
                {
                    secondBestDistance = bestDistance;
                    bestDistance = distance;
                    bestIndex = secondDescriptor;
                }
                else if (distance < secondBestDistance)
                {
                    secondBestDistance = distance;
                }
            }

            if (bestIndex >= 0 && bestDistance <= 64 && bestDistance < secondBestDistance * 0.8)
            {
                var source = first.Keypoints[firstDescriptor];
                var destination = second.Keypoints[bestIndex];
                sourcePoints.Add(new Point2d(source.X, source.Y));
                destinationPoints.Add(new Point2d(destination.X, destination.Y));
            }
        }

        if (sourcePoints.Count < 8)
        {
            return null;
        }

        using var inlierMask = new Mat();
        using var homography = Cv2.FindHomography(
            sourcePoints,
            destinationPoints,
            HomographyMethods.Ransac,
            4.0,
            inlierMask,
            2000,
            0.995);
        if (homography.Empty())
        {
            return null;
        }

        var inlierCount = Cv2.CountNonZero(inlierMask);
        if (inlierCount < 8)
        {
            return null;
        }

        return (int)Math.Round(Math.Clamp(inlierCount * 100d / first.Descriptors.Length, 0, 100));
    }

    private static int CalculateSsimPercent(string firstPath, string secondPath)
    {
        using var first = LoadSsimImage(firstPath);
        using var second = LoadSsimImage(secondPath);
        using var firstFloat = new Mat();
        using var secondFloat = new Mat();
        first.ConvertTo(firstFloat, MatType.CV_32FC1, 1d / 255);
        second.ConvertTo(secondFloat, MatType.CV_32FC1, 1d / 255);

        using var firstMean = new Mat();
        using var secondMean = new Mat();
        Cv2.GaussianBlur(firstFloat, firstMean, new Size(11, 11), 1.5);
        Cv2.GaussianBlur(secondFloat, secondMean, new Size(11, 11), 1.5);

        using var firstSquared = new Mat();
        using var secondSquared = new Mat();
        using var product = new Mat();
        Cv2.Multiply(firstFloat, firstFloat, firstSquared);
        Cv2.Multiply(secondFloat, secondFloat, secondSquared);
        Cv2.Multiply(firstFloat, secondFloat, product);

        using var firstSquaredMean = new Mat();
        using var secondSquaredMean = new Mat();
        using var productMean = new Mat();
        Cv2.GaussianBlur(firstSquared, firstSquaredMean, new Size(11, 11), 1.5);
        Cv2.GaussianBlur(secondSquared, secondSquaredMean, new Size(11, 11), 1.5);
        Cv2.GaussianBlur(product, productMean, new Size(11, 11), 1.5);

        var total = 0d;
        var rows = first.Rows;
        var columns = first.Cols;
        var count = rows * columns;
        const double c1 = 0.0001;
        const double c2 = 0.0009;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
            {
                var meanFirst = firstMean.At<float>(y, x);
                var meanSecond = secondMean.At<float>(y, x);
                var meanFirstSquared = meanFirst * meanFirst;
                var meanSecondSquared = meanSecond * meanSecond;
                var meanProduct = meanFirst * meanSecond;
                var varianceFirst = firstSquaredMean.At<float>(y, x) - meanFirstSquared;
                var varianceSecond = secondSquaredMean.At<float>(y, x) - meanSecondSquared;
                var covariance = productMean.At<float>(y, x) - meanProduct;
                var numerator = (2 * meanProduct + c1) * (2 * covariance + c2);
                var denominator = (meanFirstSquared + meanSecondSquared + c1) * (varianceFirst + varianceSecond + c2);
                total += denominator == 0 ? 1 : numerator / denominator;
            }
        }

        return (int)Math.Round(Math.Clamp(total / count, 0, 1) * 100, MidpointRounding.AwayFromZero);
    }

    private static Mat LoadAnalysisImage(string path)
    {
        var source = Cv2.ImRead(path, ImreadModes.Grayscale);
        if (source.Empty())
        {
            source.Dispose();
            throw new IOException("画像をOpenCVでデコードできませんでした。");
        }

        var maximumDimension = Math.Max(source.Width, source.Height);
        if (maximumDimension <= 1200)
        {
            return source;
        }

        var scale = 1200d / maximumDimension;
        var resized = new Mat();
        Cv2.Resize(source, resized, new Size((int)Math.Round(source.Width * scale), (int)Math.Round(source.Height * scale)), interpolation: InterpolationFlags.Area);
        source.Dispose();
        return resized;
    }

    private static Mat LoadSsimImage(string path)
    {
        using var source = Cv2.ImRead(path, ImreadModes.Grayscale);
        if (source.Empty())
        {
            throw new IOException("画像をOpenCVでデコードできませんでした。");
        }

        var resized = new Mat();
        Cv2.Resize(source, resized, new Size(160, 160), interpolation: InterpolationFlags.Area);
        return resized;
    }

    private static SimilarImageGroup CreatePairGroup(DuplicateFile first, DuplicateFile second, ulong perceptualHash, int similarityPercent)
    {
        return new SimilarImageGroup(
            perceptualHash,
            [new SimilarImageMatch(first, similarityPercent), new SimilarImageMatch(second, similarityPercent)]);
    }

    private static void AddIssue(IDictionary<string, ScanIssue> issues, string path, string message)
    {
        issues.TryAdd(path, new ScanIssue(path, message));
    }

    private static bool IsImageProcessingException(Exception exception)
    {
        return exception is OpenCVException or IOException or UnauthorizedAccessException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;
    }

    private static int HammingDistance(byte[] first, byte[] second)
    {
        var distance = 0;
        for (var index = 0; index < DescriptorSize; index++)
        {
            distance += BitOperations.PopCount((uint)(first[index] ^ second[index]));
        }

        return distance;
    }

    private static long PairKey(int first, int second)
    {
        return ((long)first << 32) | (uint)second;
    }

    private sealed record ImageFeatures(DuplicateFile File, Point2f[] Keypoints, byte[][] Descriptors);

    private sealed class FilePairComparer : IEqualityComparer<(string First, string Second)>
    {
        public static FilePairComparer Instance { get; } = new();

        public bool Equals((string First, string Second) left, (string First, string Second) right)
        {
            return (string.Equals(left.First, right.First, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(left.Second, right.Second, StringComparison.OrdinalIgnoreCase)) ||
                   (string.Equals(left.First, right.Second, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(left.Second, right.First, StringComparison.OrdinalIgnoreCase));
        }

        public int GetHashCode((string First, string Second) pair)
        {
            var firstHash = StringComparer.OrdinalIgnoreCase.GetHashCode(pair.First);
            var secondHash = StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Second);
            return firstHash ^ secondHash;
        }
    }
}
