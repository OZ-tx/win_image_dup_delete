using System.Security.Cryptography;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class DuplicateScannerTests
{
    [Fact]
    public async Task ScanAsync_GroupsFilesWithIdenticalBytesRecursively()
    {
        var root = CreateTemporaryDirectory();
        var nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        var identicalBytes = new byte[] { 1, 2, 3, 4, 5 };
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), identicalBytes);
        File.WriteAllBytes(Path.Combine(nested, "second.png"), identicalBytes);
        File.WriteAllBytes(Path.Combine(root, "ignored.txt"), identicalBytes);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.All(group.Files, file => Assert.Equal(Convert.ToHexString(SHA256.HashData(identicalBytes)), file.Sha256));
            Assert.Equal(2, result.DiscoveredImageCount);
            Assert.Equal(2, result.HashedFileCount);
            Assert.Empty(result.Issues);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_GroupsEmptyImageFiles()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "empty-a.jpg"), []);
        File.WriteAllBytes(Path.Combine(root, "empty-b.png"), []);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            var group = Assert.Single(result.Groups);
            Assert.Equal(0, group.SizeBytes);
            Assert.Equal(2, group.Files.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_DoesNotHashImagesWithUniqueFileSizes()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 3, 4]);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            Assert.Empty(result.Groups);
            Assert.Equal(2, result.DiscoveredImageCount);
            Assert.Equal(0, result.HashedFileCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_DoesNotGroupDifferentBytesWithTheSameSize()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 4]);

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root);

            Assert.Empty(result.Groups);
            Assert.Equal(2, result.HashedFileCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsProgressAndFindsDuplicates()
    {
        var root = CreateTemporaryDirectory();
        File.WriteAllBytes(Path.Combine(root, "first.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "second.png"), [1, 2, 3]);
        var progress = new RecordingProgress<DuplicateScanProgress>();

        try
        {
            var result = await new DuplicateScanner().ScanAsync(root, progress);

            Assert.Contains(progress.Values, item => item.Stage == "列挙中");
            Assert.Contains(progress.Values, item => item.Stage == "ハッシュ計算中" && item.Completed == 2);
            Assert.Single(result.Groups);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ThrowsWhenCancellationIsRequested()
    {
        var root = CreateTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new DuplicateScanner().ScanAsync(root, cancellationToken: cancellation.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];

        public void Report(T value) => Values.Add(value);
    }
}
