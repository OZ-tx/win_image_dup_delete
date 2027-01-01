using System.Collections.Concurrent;
using System.Security;
using System.Security.Cryptography;
using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Core.Analysis;

public sealed class DuplicateScanner
{
    private const int AnalysisMethodVersion = 1;

    public async Task<DuplicateScanResult> ScanAsync(
        string rootPath,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        IAnalysisResultStore? resultStore = null,
        ScanResourceLimits? resourceLimits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        resourceLimits ??= MemoryLimitPolicy.CreateScanLimits(long.MaxValue, Environment.ProcessorCount);
        resourceLimits.Validate();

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
        var candidatePaths = new HashSet<string>(candidateFiles, StringComparer.OrdinalIgnoreCase);
        var hashedFiles = new ConcurrentBag<DuplicateFile>();
        var updatedCacheRecords = new ConcurrentBag<AnalyzedFileRecord>();
        if (resultStore is not null)
        {
            progress?.Report(new DuplicateScanProgress("キャッシュを確認中", 0, 0, discoveredImageCount, candidateFiles.Length));
        }
        var cachedRecords = resultStore?.FindByPaths(imagePaths) ?? new Dictionary<string, AnalyzedFileRecord>(StringComparer.OrdinalIgnoreCase);
        var filesToHash = imagePaths.Where(path => candidatePaths.Contains(path) || cachedRecords.ContainsKey(path)).ToArray();
        var progressLock = new object();
        var completed = 0;
        var successfulHashes = 0;
        progress?.Report(new DuplicateScanProgress(
            "ハッシュ計算中",
            0,
            filesToHash.Length,
            discoveredImageCount,
            candidateFiles.Length));

        await Parallel.ForEachAsync(
            filesToHash,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = resourceLimits.HashConcurrency
            },
            async (filePath, token) =>
            {
                try
                {
                    var fileInfo = new FileInfo(filePath);
                    fileInfo.Refresh();
                    if (!fileInfo.Exists)
                    {
                        throw new FileNotFoundException("ファイルが見つかりません。", filePath);
                    }

                    var lastModifiedUtc = new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero);
                    var originalLength = fileInfo.Length;
                    var hashedFile = await HashFileAsync(filePath, resourceLimits.HashBufferBytes, token).ConfigureAwait(false);
                    fileInfo.Refresh();
                    if (!fileInfo.Exists || fileInfo.Length != originalLength ||
                        fileInfo.LastWriteTimeUtc != lastModifiedUtc.UtcDateTime || hashedFile.SizeBytes != originalLength)
                    {
                        throw new IOException("分析中にファイルが変更されたため、結果を破棄しました。");
                    }

                    var unchanged = cachedRecords.TryGetValue(filePath, out var oldRecord) &&
                        IsReusable(oldRecord, hashedFile.SizeBytes, lastModifiedUtc) &&
                        string.Equals(oldRecord.Sha256, hashedFile.Sha256, StringComparison.OrdinalIgnoreCase);
                    if (resultStore is not null && !unchanged)
                    {
                        updatedCacheRecords.Add(new AnalyzedFileRecord(
                            filePath,
                            hashedFile.SizeBytes,
                            lastModifiedUtc,
                            hashedFile.Sha256,
                            AnalysisMethodVersion,
                            DateTimeOffset.UtcNow));
                    }

                    if (candidatePaths.Contains(filePath))
                    {
                        hashedFiles.Add(hashedFile);
                        Interlocked.Increment(ref successfulHashes);
                    }
                }
                catch (Exception exception) when (IsFileSystemException(exception) || exception is CryptographicException)
                {
                    issues.Add(new ScanIssue(filePath, exception.Message));
                }
                finally
                {
                    lock (progressLock)
                    {
                        completed++;
                        progress?.Report(new DuplicateScanProgress(
                            "ハッシュ計算中",
                            completed,
                            filesToHash.Length,
                            discoveredImageCount,
                            candidateFiles.Length));
                    }
                }
            }).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (resultStore is not null && !updatedCacheRecords.IsEmpty)
        {
            progress?.Report(new DuplicateScanProgress("キャッシュを保存中", 0, 0, discoveredImageCount, candidateFiles.Length));
            resultStore.UpsertRange(updatedCacheRecords.ToArray());
        }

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

    private static async Task<DuplicateFile> HashFileAsync(string path, int bufferSize, CancellationToken cancellationToken)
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
            bufferSize,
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

    private static bool IsReusable(AnalyzedFileRecord record, long fileSize, DateTimeOffset lastModifiedUtc)
    {
        return record.AnalysisMethodVersion == AnalysisMethodVersion &&
            record.FileSize == fileSize &&
            record.LastModifiedUtc.UtcDateTime.Ticks == lastModifiedUtc.UtcDateTime.Ticks;
    }

    private static bool IsFileSystemException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;
    }
}
