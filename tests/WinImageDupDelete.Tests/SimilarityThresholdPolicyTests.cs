using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class SimilarityThresholdPolicyTests
{
    [Theory]
    [InlineData(100, 0)]
    [InlineData(99, 0)]
    [InlineData(97, 2)]
    [InlineData(84, 10)]
    [InlineData(1, 63)]
    public void GetMaximumHammingDistance_MapsPercentThresholdToDistance(int percent, int expectedDistance)
    {
        Assert.Equal(expectedDistance, SimilarityThresholdPolicy.GetMaximumHammingDistance(percent));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void GetMaximumHammingDistance_RejectsPercentOutsideRange(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SimilarityThresholdPolicy.GetMaximumHammingDistance(percent));
    }

    [Fact]
    public void PercentThresholdMatchesTheDisplayedRoundedSimilarityForEveryDistance()
    {
        for (var distance = 0; distance <= 64; distance++)
        {
            var displayedPercent = SimilarityThresholdPolicy.GetSimilarityPercent(distance);
            for (var thresholdPercent = 1; thresholdPercent <= 100; thresholdPercent++)
            {
                var isWithinThreshold = distance <= SimilarityThresholdPolicy.GetMaximumHammingDistance(thresholdPercent);
                Assert.Equal(displayedPercent >= thresholdPercent, isWithinThreshold);
            }
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(99, true)]
    [InlineData(100, false)]
    public void ShouldRunCpuFallback_IsFalseOnlyAtOneHundredPercent(int percent, bool expected)
    {
        Assert.Equal(expected, SimilarityThresholdPolicy.ShouldRunCpuFallback(percent));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 98)]
    [InlineData(10, 84)]
    [InlineData(64, 0)]
    public void GetSimilarityPercent_MapsHammingDistanceToRoundedPercent(int distance, int expectedPercent)
    {
        Assert.Equal(expectedPercent, SimilarityThresholdPolicy.GetSimilarityPercent(distance));
    }
}
