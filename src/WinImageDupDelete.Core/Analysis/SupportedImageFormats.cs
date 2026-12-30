namespace WinImageDupDelete.Core.Analysis;

public static class SupportedImageFormats
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".webp",
        ".bmp",
        ".gif",
        ".tif",
        ".tiff"
    };

    public static bool IsSupportedPath(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
               Extensions.Contains(System.IO.Path.GetExtension(path));
    }
}
