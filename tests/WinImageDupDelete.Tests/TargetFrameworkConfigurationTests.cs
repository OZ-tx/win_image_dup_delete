using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WinImageDupDelete.Tests;

public sealed class TargetFrameworkConfigurationTests
{
    [Theory]
    [InlineData(@"src\WinImageDupDelete.App\WinImageDupDelete.App.csproj", "net11.0-windows10.0.17763.0")]
    [InlineData(@"src\WinImageDupDelete.Core\WinImageDupDelete.Core.csproj", "net11.0")]
    [InlineData(@"src\WinImageDupDelete.Infrastructure\WinImageDupDelete.Infrastructure.csproj", "net11.0")]
    [InlineData(@"tests\WinImageDupDelete.Tests\WinImageDupDelete.Tests.csproj", "net11.0")]
    public void ProjectTargetsNetEleven(string relativePath, string expectedTarget)
    {
        var root = CacheUiSmokeTests.FindRepository();
        var project = XDocument.Load(Path.Combine(root, relativePath));
        Assert.Equal(expectedTarget, Assert.Single(project.Descendants("TargetFramework")).Value);
    }

    [Fact]
    public void GlobalJsonPinsNetElevenSdk()
    {
        var root = CacheUiSmokeTests.FindRepository();
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")));
        var version = settings.RootElement.GetProperty("sdk").GetProperty("version").GetString();
        Assert.True(Version.TryParse(version, out var sdk));
        Assert.Equal(11, sdk!.Major);
    }

    [Theory]
    [InlineData(@".github\workflows\ci.yml", 2)]
    [InlineData(@".github\workflows\publish.yml", 1)]
    public void DotnetWorkflowsInstallSdkFromGlobalJson(string relativePath, int expectedCount)
    {
        var root = CacheUiSmokeTests.FindRepository();
        var workflow = File.ReadAllText(Path.Combine(root, relativePath));
        var matches = Regex.Matches(workflow, @"(?m)^[ \t]+global-json-file:[ \t]*global\.json[ \t]*\r?$");
        Assert.Equal(expectedCount, matches.Count);
    }

    [Fact]
    public void PublishWorkflowUsesTheAppsNetElevenTarget()
    {
        var root = CacheUiSmokeTests.FindRepository();
        var workflow = File.ReadAllText(Path.Combine(root, @".github\workflows\publish.yml"));
        Assert.Contains("--framework net11.0-windows10.0.17763.0", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("--framework net10.0", workflow, StringComparison.Ordinal);
    }
}
