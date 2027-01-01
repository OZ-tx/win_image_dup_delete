using OpenCvSharp;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Analysis;

internal sealed class PerceptualImageFeatureCache : IDisposable
{
    private const long EntryOverheadBytes = 1024;
    private readonly long _maximumBytes;
    private readonly bool _keepGrayscale;
    private readonly Func<string, Mat> _loadNormalizedImage;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _leastRecentlyUsed = [];
    private bool _disposed;

    public PerceptualImageFeatureCache(long maximumBytes, bool keepGrayscale, Func<string, Mat> loadNormalizedImage)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        ArgumentNullException.ThrowIfNull(loadNormalizedImage);
        _maximumBytes = maximumBytes;
        _keepGrayscale = keepGrayscale;
        _loadNormalizedImage = loadNormalizedImage;
    }

    public long RetainedBytes { get; private set; }
    public int Count => _entries.Count;

    public Lease Acquire(AnalyzedSimilarImage image, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        cancellationToken.ThrowIfCancellationRequested();
        if (_entries.TryGetValue(image.File.Path, out var existing))
        {
            existing.Pins++;
            _leastRecentlyUsed.Remove(existing.Node!);
            _leastRecentlyUsed.AddLast(existing.Node!);
            return new Lease(this, existing);
        }

        var before = ValidateSnapshot(image);
        using var normalized = _loadNormalizedImage(image.File.Path);
        cancellationToken.ThrowIfCancellationRequested();
        var after = ValidateSnapshot(image);
        if (before != after)
        {
            throw new IOException("画像の読み取り中にファイルが変更されました。再スキャンしてください。");
        }
        using var edges = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Mat? grayscale = null;
        Mat? dilated = new Mat();
        try
        {
            Cv2.Canny(normalized, edges, 60, 160);
            Cv2.Dilate(edges, dilated, kernel);
            var edgeCount = Cv2.CountNonZero(edges);
            var dilatedEdgeCount = Cv2.CountNonZero(dilated);
            if (_keepGrayscale)
            {
                grayscale = normalized.Clone();
            }
            var bytes = checked(EntryOverheadBytes + dilated.Step() * dilated.Rows +
                (grayscale is null ? 0 : grayscale.Step() * grayscale.Rows));
            cancellationToken.ThrowIfCancellationRequested();
            var entry = new Entry(image.File.Path, grayscale, dilated, edgeCount, dilatedEdgeCount, bytes);
            grayscale = null;
            dilated = null;
            var transferred = false;
            try
            {
                var lease = new Lease(this, entry);
                RetainIfPossible(entry);
                transferred = true;
                return lease;
            }
            finally
            {
                if (!transferred)
                {
                    entry.Dispose();
                }
            }
        }
        finally
        {
            grayscale?.Dispose();
            dilated?.Dispose();
        }
    }

    internal static FileStamp ValidateSnapshot(AnalyzedSimilarImage image)
    {
        var info = new FileInfo(image.File.Path);
        info.Refresh();
        if (!info.Exists)
        {
            throw new FileNotFoundException("画像が見つかりません。", image.File.Path);
        }
        var stamp = new FileStamp(info.Length, info.LastWriteTimeUtc);
        if (stamp.Length != image.File.SizeBytes ||
            (image.LastModifiedUtc is DateTimeOffset expected && stamp.LastWriteTimeUtc != expected.UtcDateTime))
        {
            throw new IOException("分析後にファイルが変更されました。再スキャンしてください。");
        }
        return stamp;
    }

    private void RetainIfPossible(Entry entry)
    {
        if (entry.Bytes > _maximumBytes)
        {
            return;
        }
        var node = _leastRecentlyUsed.First;
        while (entry.Bytes > _maximumBytes - RetainedBytes && node is not null)
        {
            var next = node.Next;
            if (node.Value.Pins == 0)
            {
                Remove(node.Value);
            }
            node = next;
        }
        if (entry.Bytes > _maximumBytes - RetainedBytes)
        {
            return;
        }
        _entries.Add(entry.Path, entry);
        var completed = false;
        try
        {
            entry.Node = _leastRecentlyUsed.AddLast(entry);
            entry.Retained = true;
            RetainedBytes += entry.Bytes;
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                _entries.Remove(entry.Path);
                if (entry.Node is not null)
                {
                    _leastRecentlyUsed.Remove(entry.Node);
                    entry.Node = null;
                }
                entry.Retained = false;
            }
        }
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry.Path);
        _leastRecentlyUsed.Remove(entry.Node!);
        entry.Node = null;
        entry.Retained = false;
        RetainedBytes -= entry.Bytes;
        if (entry.Pins == 0)
        {
            entry.Dispose();
        }
    }

    private void Release(Entry entry)
    {
        entry.Pins--;
        if (entry.Pins == 0 && !entry.Retained)
        {
            entry.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        while (_leastRecentlyUsed.First is { } first)
        {
            Remove(first.Value);
        }
    }

    internal readonly record struct FileStamp(long Length, DateTime LastWriteTimeUtc);

    internal sealed class Entry(string path, Mat? grayscale, Mat dilatedEdges, int edgeCount, int dilatedEdgeCount, long bytes) : IDisposable
    {
        public string Path { get; } = path;
        public Mat? Grayscale { get; } = grayscale;
        public Mat DilatedEdges { get; } = dilatedEdges;
        public int EdgeCount { get; } = edgeCount;
        public int DilatedEdgeCount { get; } = dilatedEdgeCount;
        public long Bytes { get; } = bytes;
        public int Pins { get; set; } = 1;
        public bool Retained { get; set; }
        public LinkedListNode<Entry>? Node { get; set; }

        public void Dispose()
        {
            Grayscale?.Dispose();
            DilatedEdges.Dispose();
        }
    }

    internal sealed class Lease(PerceptualImageFeatureCache owner, Entry entry) : IDisposable
    {
        private bool _disposed;
        public Mat? Grayscale => entry.Grayscale;
        public Mat DilatedEdges => entry.DilatedEdges;
        public int EdgeCount => entry.EdgeCount;
        public int DilatedEdgeCount => entry.DilatedEdgeCount;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            owner.Release(entry);
        }
    }
}
