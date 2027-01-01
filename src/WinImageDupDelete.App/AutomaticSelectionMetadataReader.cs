using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.App;

internal sealed record AutomaticSelectionMetadataResult(
    IReadOnlyDictionary<string, AutoSelectionMetadata> Metadata,
    IReadOnlyList<ScanIssue> Issues);

internal static class AutomaticSelectionMetadataReader
{
    public static async Task<AutomaticSelectionMetadataResult> ReadAsync(
        string root,
        IEnumerable<DuplicateFile> files,
        IProgress<(int Completed, int Total)> progress,
        CancellationToken cancellationToken,
        int maxConcurrency = 4)
    {
        if (maxConcurrency is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency));
        }
        var groups = files.GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var metadata = new ConcurrentDictionary<string, AutoSelectionMetadata>(StringComparer.OrdinalIgnoreCase);
        var issues = new ConcurrentBag<ScanIssue>();
        var completed = 0;
        await Parallel.ForEachAsync(groups, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxConcurrency,
            CancellationToken = cancellationToken
        }, async (group, token) =>
        {
            var file = group.First();
            try
            {
                if (group.Any(candidate => candidate.SizeBytes != file.SizeBytes ||
                    !string.Equals(candidate.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new IOException("同じパスのスキャン結果に矛盾があります。再スキャンしてください。");
                }

                var relativePath = Path.GetRelativePath(root, file.Path);
                if (Path.IsPathRooted(relativePath) || relativePath == ".." ||
                    relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    throw new IOException("スキャン対象フォルダー外のパスです。");
                }

                var relativeDirectory = Path.GetDirectoryName(relativePath);
                var depth = string.IsNullOrEmpty(relativeDirectory)
                    ? 0
                    : relativeDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length;
                var info = new FileInfo(file.Path);
                info.Refresh();
                if (!info.Exists || info.Length != file.SizeBytes)
                {
                    throw new IOException("スキャン後にファイルが変更または削除されました。再スキャンしてください。");
                }
                var modified = info.LastWriteTimeUtc;
                var (width, height) = await ImagePixelDecoder.ReadDimensionsAsync(file.Path, token);
                info.Refresh();
                if (!info.Exists || info.Length != file.SizeBytes || info.LastWriteTimeUtc != modified)
                {
                    throw new IOException("情報の読み取り中にファイルが変更または削除されました。再スキャンしてください。");
                }

                var pixelCount = checked((long)width * height);
                metadata[file.Path] = new AutoSelectionMetadata(file.Path, pixelCount, info.Length, new DateTimeOffset(modified), depth);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException or
                                               ArgumentException or NotSupportedException or SecurityException or OverflowException or FormatException)
            {
                issues.Add(new ScanIssue(file.Path, $"自動選択の情報を取得できません: {exception.Message}"));
            }

            var count = Interlocked.Increment(ref completed);
            if (count % 16 == 0 || count == groups.Length)
            {
                progress.Report((count, groups.Length));
            }
        });
        cancellationToken.ThrowIfCancellationRequested();
        return new AutomaticSelectionMetadataResult(metadata, issues.OrderBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }
}
