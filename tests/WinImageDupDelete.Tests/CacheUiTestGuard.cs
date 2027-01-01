namespace WinImageDupDelete.App;

internal static class CacheUiTestGuard
{
    private const string ArgumentPrefix = "--cache-ui-test=";
    private const string MarkerName = "WinImageDupDelete.CacheUiTest.marker";
    private const string DirectoryPrefix = "WinImageDupDelete-CacheUi-";

    public static string GetRoot(IReadOnlyList<string> arguments, string temporaryDirectory)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryDirectory);
        var matches = arguments.Where(argument => argument.StartsWith(ArgumentPrefix, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1 || !Guid.TryParseExact(matches[0][ArgumentPrefix.Length..], "N", out _))
        {
            throw new InvalidDataException("The UI test launch identifier is missing or invalid.");
        }

        var token = matches[0][ArgumentPrefix.Length..];
        var expectedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temporaryDirectory));
        var marker = Path.Combine(expectedParent, MarkerName);
        if (!File.Exists(marker))
        {
            throw new FileNotFoundException("The UI test marker was not found.", marker);
        }
        if ((File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The UI test marker must not be a reparse point.");
        }

        var root = Path.GetFullPath(File.ReadAllText(marker).Trim());
        var parent = Directory.GetParent(root)?.FullName;
        var name = Path.GetFileName(root);
        if (!string.Equals(parent, expectedParent, StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(DirectoryPrefix, StringComparison.Ordinal) ||
            !string.Equals(name[DirectoryPrefix.Length..], token, StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(root) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The UI test root must be a dedicated temporary directory.");
        }

        var images = Path.Combine(root, "Images");
        if (!Directory.Exists(images) || (File.GetAttributes(images) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The UI test image directory is invalid.");
        }

        return root;
    }
}
