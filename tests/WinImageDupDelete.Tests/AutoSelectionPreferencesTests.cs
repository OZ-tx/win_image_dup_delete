using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class AutoSelectionPreferencesTests
{
    [Fact]
    public void SerializationRoundTripsOrderedDirectionsAndSubset()
    {
        var preferences = new[]
        {
            new AutoSelectionPreference(AutoSelectionCriterion.LastModified, true),
            new AutoSelectionPreference(AutoSelectionCriterion.Resolution, false),
            new AutoSelectionPreference(AutoSelectionCriterion.FolderDepth, true)
        };
        var encoded = AutoSelectionPreferences.Serialize(preferences);
        Assert.Equal("LastModified:High;Resolution:Low;FolderDepth:High", encoded);
        Assert.Equal(preferences, AutoSelectionPreferences.Parse(encoded));
    }

    [Fact]
    public void DefaultPreferencesPreserveOriginalOrderAndDirections()
    {
        Assert.Equal("Resolution:High;FileSize:High;LastModified:High;FolderDepth:Low",
            AutoSelectionPreferences.Serialize(AutoSelectionPreferences.Default()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Resolution")]
    [InlineData("Resolution:High;")]
    [InlineData("Resolution:High;Resolution:Low")]
    [InlineData("0:High")]
    [InlineData("resolution:High")]
    [InlineData("Resolution:True")]
    [InlineData("Resolution:High;FileSize:High;LastModified:High;FolderDepth:Low;Resolution:Low")]
    public void MalformedStoredPreferencesAreRejected(string value)
    {
        Assert.Throws<ArgumentException>(() => AutoSelectionPreferences.Parse(value));
    }

    [Fact]
    public void NullValuesAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => AutoSelectionPreferences.Parse(null!));
        Assert.Throws<ArgumentNullException>(() => AutoSelectionPreferences.Serialize(null!));
    }
}
