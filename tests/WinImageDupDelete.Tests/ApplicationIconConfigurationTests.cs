using System.Xml.Linq;

namespace WinImageDupDelete.Tests;

public sealed class ApplicationIconConfigurationTests
{
    [Fact]
    public void ApplicationIcon_IsWhitespaceFreeAndPointsToExistingIcon()
    {
        var projectDirectory = Path.Combine(CacheUiSmokeTests.FindRepository(), "src", "WinImageDupDelete.App");
        var project = XDocument.Load(Path.Combine(projectDirectory, "WinImageDupDelete.App.csproj"));
        var icon = Assert.Single(project.Descendants("ApplicationIcon"));

        Assert.Equal(@"Assets\AppIcon.ico", icon.Value);
        var iconPath = Path.Combine(projectDirectory, icon.Value);
        Assert.True(File.Exists(iconPath), $"Application icon is missing: {iconPath}");
        using var reader = new BinaryReader(File.OpenRead(iconPath));
        Assert.Equal((ushort)0, reader.ReadUInt16());
        Assert.Equal((ushort)1, reader.ReadUInt16());
        Assert.True(reader.ReadUInt16() > 0, "The icon must contain at least one image.");
    }
}
