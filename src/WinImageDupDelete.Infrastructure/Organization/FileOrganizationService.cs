using System.Security.Cryptography;
using Microsoft.VisualBasic.FileIO;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Organization;

public sealed class FileOrganizationService
{
    private const int BufferSize = 128 * 1024;

    public void MoveToRecycleBin(DuplicateFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        VerifyFileMatchesAnalysis(file);
        FileSystem.DeleteFile(file.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    public void MoveToFolder(DuplicateFile file, string destinationDirectory)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var sourcePath = Path.GetFullPath(file.Path);
        var destinationPath = Path.Combine(
            Path.GetFullPath(destinationDirectory),
            Path.GetFileName(sourcePath));
        if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("移動元と移動先が同じです。");
        }

        if (!Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException($"移動先フォルダーが見つかりません: {destinationDirectory}");
        }

        if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
        {
            throw new IOException($"移動先に同名の項目があるため、上書きせずスキップしました: {destinationPath}");
        }

        var temporaryPath = Path.Combine(
            Path.GetFullPath(destinationDirectory),
            $".WinImageDupDelete-{Guid.NewGuid():N}.tmp");
        var temporaryCreated = false;

        try
        {
            CopyAndVerify(file, sourcePath, temporaryPath);
            temporaryCreated = true;
            File.Move(temporaryPath, destinationPath);
            temporaryCreated = false;

            try
            {
                File.Delete(sourcePath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"コピー先は作成されましたが、移動元を削除できませんでした。両方のファイルを確認してください: {destinationPath}",
                    exception);
            }
        }
        catch (Exception operationException)
        {
            if (temporaryCreated)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
                {
                    throw new AggregateException(
                        "ファイル移動に失敗し、一時ファイルも削除できませんでした。手動で確認してください。",
                        operationException,
                        cleanupException);
                }
            }

            throw;
        }
    }

    private static void CopyAndVerify(DuplicateFile expectedFile, string sourcePath, string temporaryPath)
    {
        using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);
        using var destination = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long copiedBytes = 0;

        try
        {
            while (true)
            {
                var bytesRead = source.Read(buffer, 0, buffer.Length);
                if (bytesRead == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, bytesRead);
                destination.Write(buffer, 0, bytesRead);
                copiedBytes += bytesRead;
            }

            destination.Flush(flushToDisk: true);
            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (copiedBytes != expectedFile.SizeBytes ||
                !string.Equals(actualHash, expectedFile.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("分析後にファイル内容が変わったため移動を中止しました。");
            }
        }
        catch (Exception operationException)
        {
            destination.Dispose();
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                throw new AggregateException(
                    "ファイルの検証に失敗し、一時ファイルも削除できませんでした。手動で確認してください。",
                    operationException,
                    cleanupException);
            }

            throw;
        }
    }

    private static void VerifyFileMatchesAnalysis(DuplicateFile file)
    {
        using var stream = new FileStream(
            file.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);
        if (stream.Length != file.SizeBytes)
        {
            throw new IOException("分析後にファイルサイズが変わったため操作を中止しました。");
        }

        var actualHash = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("分析後にファイル内容が変わったため操作を中止しました。");
        }
    }
}
