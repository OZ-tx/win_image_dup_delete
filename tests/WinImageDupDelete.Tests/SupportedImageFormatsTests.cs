using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SupportedImageFormatsTests
{
    [Theory]
    [InlineData(@"C:\photos\sample.jpg")]
    [InlineData(@"C:\photos\sample.JPEG")]
    [InlineData(@"C:\photos\sample.png")]
    [InlineData(@"C:\photos\sample.webp")]
    [InlineData(@"C:\photos\sample.bmp")]
    [InlineData(@"C:\photos\sample.gif")]
    [InlineData(@"C:\photos\sample.tif")]
    [InlineData(@"C:\photos\sample.tiff")]
    public void IsSupportedPath_ReturnsTrueForSupportedExtensions(string path)
    {
        Assert.True(SupportedImageFormats.IsSupportedPath(path));
    }

    [Theory]
    [InlineData(@"C:\photos\sample.txt")]
    [InlineData(@"C:\photos\sample.jpg.tmp")]
    [InlineData("")]
    [InlineData(null)]
    public void IsSupportedPath_ReturnsFalseForUnsupportedOrMissingPaths(string? path)
    {
        Assert.False(SupportedImageFormats.IsSupportedPath(path));
    }
}
