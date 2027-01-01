using WinImageDupDelete.App;

namespace WinImageDupDelete.Tests;

public sealed class CacheUiTestGuardTests
{
    [Fact]
    public void GetRoot_RejectsMissingOrInvalidLaunchIdentifier()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete-Guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            Assert.Throws<InvalidDataException>(() => CacheUiTestGuard.GetRoot([], temp));
            Assert.Throws<InvalidDataException>(() => CacheUiTestGuard.GetRoot(["--cache-ui-test=invalid"], temp));
            var argument = $"--cache-ui-test={Guid.NewGuid():N}";
            Assert.Throws<FileNotFoundException>(() => CacheUiTestGuard.GetRoot([argument], temp));
        }
        finally
        {
            Directory.Delete(temp);
        }
    }

    [Fact]
    public void GetRoot_RequiresMatchingMarkerAndOwnedTemporaryDirectory()
    {
        var parent = Path.Combine(Path.GetTempPath(), $"WinImageDupDelete-Guard-{Guid.NewGuid():N}");
        var token = Guid.NewGuid().ToString("N");
        var root = Path.Combine(parent, "WinImageDupDelete-CacheUi-" + token);
        var images = Path.Combine(root, "Images");
        var marker = Path.Combine(parent, "WinImageDupDelete.CacheUiTest.marker");
        Directory.CreateDirectory(images);
        try
        {
            File.WriteAllText(marker, root);
            var argument = "--cache-ui-test=" + token;
            Assert.Equal(Path.GetFullPath(root), CacheUiTestGuard.GetRoot([argument], parent));
            Assert.Throws<InvalidDataException>(() => CacheUiTestGuard.GetRoot([argument, argument], parent));
            Assert.Throws<InvalidDataException>(() => CacheUiTestGuard.GetRoot([$"--cache-ui-test={Guid.NewGuid():N}"], parent));
            File.WriteAllText(marker, Path.Combine(parent, "not-a-test-root"));
            Assert.Throws<InvalidDataException>(() => CacheUiTestGuard.GetRoot([argument], parent));
        }
        finally
        {
            File.Delete(marker);
            Directory.Delete(images);
            Directory.Delete(root);
            Directory.Delete(parent);
        }
    }
}
