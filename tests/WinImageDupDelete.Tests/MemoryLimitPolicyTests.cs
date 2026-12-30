using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Tests;

public sealed class MemoryLimitPolicyTests
{
    [Fact]
    public void GetAutomaticLimitBytes_UsesTenPercentByDefault()
    {
        Assert.Equal(1_600, MemoryLimitPolicy.GetAutomaticLimitBytes(16_000));
    }

    [Fact]
    public void GetAutomaticLimitBytes_AllowsAtMostEightyPercent()
    {
        Assert.Equal(8_000, MemoryLimitPolicy.GetAutomaticLimitBytes(10_000, 80));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void GetAutomaticLimitBytes_ReturnsNullWhenInstalledMemoryIsUnavailable(long? installedMemoryBytes)
    {
        Assert.Null(MemoryLimitPolicy.GetAutomaticLimitBytes(installedMemoryBytes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(81)]
    public void GetAutomaticLimitBytes_RejectsPercentagesOutsideTheAllowedRange(int percentage)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MemoryLimitPolicy.GetAutomaticLimitBytes(10_000, percentage));
    }

    [Fact]
    public void ValidateManualLimitBytes_RejectsNonPositiveValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(0));
    }
}
