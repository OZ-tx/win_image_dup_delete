using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Tests;

public sealed class MemoryLimitPolicyTests
{
    [Theory]
    [InlineData(1L, 0L)]
    [InlineData(1024L, 32L)]
    [InlineData(2147483648L, 67108864L)]
    [InlineData(long.MaxValue, 67108864L)]
    public void GetAdvancedFeatureCacheBudgetBytes_UsesFractionWithCeiling(long limit, long expected)
    {
        Assert.Equal(expected, MemoryLimitPolicy.GetAdvancedFeatureCacheBudgetBytes(limit));
    }

    [Fact]
    public void GetAdvancedFeatureCacheBudgetBytes_RejectsInvalidLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.GetAdvancedFeatureCacheBudgetBytes(0));
    }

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

    [Theory]
    [InlineData(1L, 1, 1, 16384, 1)]
    [InlineData(268435455L, 1, 1, 16384, 1)]
    [InlineData(268435456L, 1, 1, 32768, 4)]
    [InlineData(536870911L, 1, 1, 32768, 4)]
    [InlineData(536870912L, 2, 1, 65536, 8)]
    [InlineData(1073741823L, 2, 1, 65536, 8)]
    [InlineData(1073741824L, 4, 2, 131072, 32)]
    [InlineData(long.MaxValue, 4, 2, 131072, 32)]
    public void CreateScanLimits_UsesBudgetTiers(long budget, int hash, int similar, int buffer, int batch)
    {
        Assert.Equal(new ScanResourceLimits(hash, similar, buffer, batch), MemoryLimitPolicy.CreateScanLimits(budget, 8));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 2, 2)]
    [InlineData(3, 3, 2)]
    [InlineData(int.MaxValue, 4, 2)]
    public void CreateScanLimits_CapsEachConcurrencyByProcessorCount(int processors, int hash, int similar)
    {
        Assert.Equal(new ScanResourceLimits(hash, similar, 131072, 32), MemoryLimitPolicy.CreateScanLimits(1073741824, processors));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void CreateScanLimits_RejectsNonPositiveBudgets(long budget)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.CreateScanLimits(budget, 1));
        Assert.Equal("limitBytes", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void CreateScanLimits_RejectsNonPositiveProcessorCounts(int processors)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.CreateScanLimits(1, processors));
        Assert.Equal("processorCount", exception.ParamName);
    }

    [Theory]
    [InlineData(0, 1, 16384, 1)]
    [InlineData(5, 1, 16384, 1)]
    [InlineData(1, 0, 16384, 1)]
    [InlineData(1, 3, 16384, 1)]
    [InlineData(1, 1, 16383, 1)]
    [InlineData(1, 1, 131073, 1)]
    [InlineData(1, 1, 16384, 0)]
    [InlineData(1, 1, 16384, 33)]
    public void ScanResourceLimits_RejectsOutOfRangeValues(int hash, int similar, int buffer, int batch)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScanResourceLimits(hash, similar, buffer, batch).Validate());
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(long.MaxValue)]
    public void ValidateManualLimitBytes_WithoutInstalledMemoryAcceptsAnyPositiveLimit(long limit)
    {
        Assert.Equal(limit, MemoryLimitPolicy.ValidateManualLimitBytes(limit));
        Assert.Equal(limit, MemoryLimitPolicy.ValidateManualLimitBytes(limit, null));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void ValidateManualLimitBytes_RejectsNonPositiveLimitsForBothOverloads(long limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(limit, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(limit, 100));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void ValidateManualLimitBytes_RejectsNonPositiveKnownInstalledMemory(long installed)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(1, installed));
        Assert.Equal("installedMemoryBytes", exception.ParamName);
    }

    [Theory]
    [InlineData(1L, 99L)]
    [InlineData(79L, 99L)]
    [InlineData(2L, 199L)]
    [InlineData(159L, 199L)]
    [InlineData(92233720368547759L, long.MaxValue)]
    [InlineData(7378697629483820645L, long.MaxValue)]
    public void ValidateManualLimitBytes_AcceptsRoundedInclusiveBoundaries(long limit, long installed)
    {
        Assert.Equal(limit, MemoryLimitPolicy.ValidateManualLimitBytes(limit, installed));
    }

    [Theory]
    [InlineData(1L, 1L)]
    [InlineData(80L, 99L)]
    [InlineData(1L, 200L)]
    [InlineData(1L, 199L)]
    [InlineData(161L, 200L)]
    [InlineData(92233720368547758L, long.MaxValue)]
    [InlineData(7378697629483820646L, long.MaxValue)]
    public void ValidateManualLimitBytes_RejectsOutsideRoundedBoundaries(long limit, long installed)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => MemoryLimitPolicy.ValidateManualLimitBytes(limit, installed));
        Assert.Equal("limitBytes", exception.ParamName);
    }

    [Fact]
    public void GetAutomaticLimitBytes_HandlesLongMaxValueWithoutOverflow()
    {
        Assert.Equal(7378697629483820645L, MemoryLimitPolicy.GetAutomaticLimitBytes(long.MaxValue, 80));
        Assert.Equal(92233720368547758L, MemoryLimitPolicy.GetAutomaticLimitBytes(long.MaxValue, 1));
    }
}
