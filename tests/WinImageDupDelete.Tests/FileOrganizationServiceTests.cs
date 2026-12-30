using System.Security.Cryptography;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Organization;

namespace WinImageDupDelete.Tests;

public sealed class FileOrganizationServiceTests
{
    [Fact]
    public void MoveToFolder_CopiesVerifiedFileAndRemovesSource()
    {
        var root = CreateTemporaryDirectory();
        var sourceDirectory = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var destinationDirectory = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        var sourcePath = Path.Combine(sourceDirectory, "duplicate.jpg");
        var bytes = new byte[] { 10, 20, 30, 40 };
        File.WriteAllBytes(sourcePath, bytes);
        var file = CreateDuplicateFile(sourcePath, bytes);

        try
        {
            new FileOrganizationService().MoveToFolder(file, destinationDirectory);

            Assert.False(File.Exists(sourcePath));
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(destinationDirectory, "duplicate.jpg")));
            Assert.Empty(Directory.GetFiles(destinationDirectory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MoveToFolder_DoesNotOverwriteAnExistingDestination()
    {
        var root = CreateTemporaryDirectory();
        var sourceDirectory = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var destinationDirectory = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        var sourcePath = Path.Combine(sourceDirectory, "duplicate.jpg");
        var destinationPath = Path.Combine(destinationDirectory, "duplicate.jpg");
        var sourceBytes = new byte[] { 1, 2, 3 };
        var destinationBytes = new byte[] { 4, 5, 6 };
        File.WriteAllBytes(sourcePath, sourceBytes);
        File.WriteAllBytes(destinationPath, destinationBytes);

        try
        {
            Assert.Throws<IOException>(() => new FileOrganizationService().MoveToFolder(
                CreateDuplicateFile(sourcePath, sourceBytes),
                destinationDirectory));

            Assert.Equal(sourceBytes, File.ReadAllBytes(sourcePath));
            Assert.Equal(destinationBytes, File.ReadAllBytes(destinationPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MoveToFolder_RejectsFilesChangedAfterAnalysis()
    {
        var root = CreateTemporaryDirectory();
        var sourceDirectory = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var destinationDirectory = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        var sourcePath = Path.Combine(sourceDirectory, "duplicate.jpg");
        var analyzedBytes = new byte[] { 1, 2, 3 };
        File.WriteAllBytes(sourcePath, analyzedBytes);
        var file = CreateDuplicateFile(sourcePath, analyzedBytes);
        File.WriteAllBytes(sourcePath, [1, 2, 4]);

        try
        {
            Assert.Throws<IOException>(() => new FileOrganizationService().MoveToFolder(file, destinationDirectory));

            Assert.True(File.Exists(sourcePath));
            Assert.Empty(Directory.GetFiles(destinationDirectory));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static DuplicateFile CreateDuplicateFile(string path, byte[] bytes)
    {
        return new DuplicateFile(path, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
