using System.Collections.Concurrent;
using System.Security;
using System.Security.Cryptography;

namespace WinImageDupDelete.Core.Analysis;

public sealed class DuplicateScanner
{
    private const int HashConcurrencyLimit = 4;
    private const int BufferSize = 128 * 1024;

    public async Task<DuplicateScanResult> ScanAsync(
        string rootPath,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var fullRootPath = Path.GetFullPath(rootPath);
        if (!Directory.Exists(fullRootPath))
        {
            throw new DirectoryNotFoundException($"The selected folder does not exist: {fullRootPath}");
        }

        var issues = new ConcurrentBag<ScanIssue>();
        var filesBySize = new Dictionary<long, List<string>>();
        var directories = new Queue<string>();
        directories.Enqueue(fullRootPath);
        var discoveredImageCount = 0;

        while (directories.TryDequeue(out var directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new DuplicateScanProgress(
                "列挙中",
                0,
                0,
                discoveredImageCount,
                0));

            try
            {
                var enumeratedEntries = 0;
                foreach (var filePath in Directory.EnumerateFiles(directoryPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    enumeratedEntries++;
                    if (enumeratedEntries % 256 == 0)
                    {
                        progress?.Report(new DuplicateScanProgress(
                            "列挙中",
                            0,
                            0,
                            discoveredImageCount,
                            0));
                    }

                    if (!SupportedImageFormats.IsSupportedPath(filePath))
                    {
                        continue;
                    }

                    try
                    {
                        var file = new FileInfo(filePath);
                        file.Refresh();
                        if (!file.Exists)
                        {
                            issues.Add(new ScanIssue(filePath, "ファイルが列挙後に見つからなくなりました。"));
                            continue;
                        }

                        if (!filesBySize.TryGetValue(file.Length, out var paths))
                        {
                            paths = [];
                            filesBySize.Add(file.Length, paths);
                        }

                        paths.Add(filePath);
                        discoveredImageCount++;
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        issues.Add(new ScanIssue(filePath, exception.Message));
                    }
                }
            }
            catch (Exception exception) when (IsFileSystemException(exception))
            {
                issues.Add(new ScanIssue(directoryPath, exception.Message));
            }

            try
            {
                foreach (var childDirectory in Directory.EnumerateDirectories(directoryPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if ((File.GetAttributes(childDirectory) & FileAttributes.ReparsePoint) == 0)
                        {
                            directories.Enqueue(childDirectory);
                        }
                    }
                    catch (Exception exception) when (IsFileSystemException(exception))
                    {
                        issues.Add(new ScanIssue(childDirectory, exception.Message));
                    }
                }
            }
            catch (Exception exception) when (IsFileSystemException(exception))
            {
                issues.Add(new ScanIssue(directoryPath, exception.Message));
            }
        }

        var imagePaths = filesBySize.Values
            .SelectMany(paths => paths)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var candidateFiles = filesBySize.Values
            .Where(paths => paths.Count > 1)
            .SelectMany(paths => paths)
            .ToArray();
        var hashedFiles = new ConcurrentBag<DuplicateFile>();
        var completed = 0;
        var successfulHashes = 0;
        progress?.Report(new DuplicateScanProgress(
            "ハッシュ計算中",
            0,
            candidateFiles.Length,
            discoveredImageCount,
            candidateFiles.Length));

        await Parallel.ForEachAsync(
            candidateFiles,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Min(HashConcurrencyLimit, Math.Max(1, Environment.ProcessorCount))
            },
            async (filePath, token) =>
            {
                try
                {
                    var hashedFile = await HashFileAsync(filePath, token).ConfigureAwait(false);
                    hashedFiles.Add(hashedFile);
                    Interlocked.Increment(ref successfulHashes);
                }
                catch (Exception exception) when (IsFileSystemException(exception) || exception is CryptographicException)
                {
                    issues.Add(new ScanIssue(filePath, exception.Message));
                }
                finally
                {
                    var completedCount = Interlocked.Increment(ref completed);
                    progress?.Report(new DuplicateScanProgress(
                        "ハッシュ計算中",
                        completedCount,
                        candidateFiles.Length,
                        discoveredImageCount,
                        candidateFiles.Length));
                }
            }).ConfigureAwait(false);

        var groups = hashedFiles
            .GroupBy(file => file.Sha256, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => new DuplicateGroup(
                group.Key,
                group.First().SizeBytes,
                group.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(group => group.Files[0].Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new DuplicateScanResult(
            fullRootPath,
            discoveredImageCount,
            successfulHashes,
            imagePaths,
            groups,
            issues.OrderBy(issue => issue.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static async Task<DuplicateFile> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(path);
        fileInfo.Refresh();
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("ファイルが見つかりません。", path);
        }

        var originalLength = fileInfo.Length;
        var originalLastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (stream.Length != originalLength)
        {
            throw new IOException("ハッシュ計算の開始時にファイルサイズが変わりました。");
        }

        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        fileInfo.Refresh();
        if (!fileInfo.Exists || fileInfo.Length != originalLength || fileInfo.LastWriteTimeUtc != originalLastWriteTimeUtc)
        {
            throw new IOException("分析中にファイルが変更されたため、結果を破棄しました。");
        }

        return new DuplicateFile(path, originalLength, Convert.ToHexString(hash));
    }

    private static bool IsFileSystemException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
    }
}
