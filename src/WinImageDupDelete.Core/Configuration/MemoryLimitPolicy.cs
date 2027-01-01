namespace WinImageDupDelete.Core.Configuration;

public sealed record ScanResourceLimits(int HashConcurrency, int SimilarConcurrency, int HashBufferBytes, int SimilarBatchSize)
{
    public void Validate()
    {
        if (HashConcurrency is < 1 or > 4 || SimilarConcurrency is < 1 or > 2 ||
            HashBufferBytes is < 16 * 1024 or > 128 * 1024 || SimilarBatchSize is < 1 or > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(ScanResourceLimits), "Scan resource limits are outside the supported ranges.");
        }
    }
}

public static class MemoryLimitPolicy
{
    public const int DefaultPercentage = 10;
    public const int MaximumPercentage = 80;

    public static long? GetAutomaticLimitBytes(long? installedMemoryBytes, int percentage = DefaultPercentage)
    {
        if (percentage is < 1 or > MaximumPercentage)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percentage),
                $"The memory limit percentage must be between 1 and {MaximumPercentage}.");
        }

        if (installedMemoryBytes is null or <= 0)
        {
            return null;
        }

        var memoryBytes = installedMemoryBytes.Value;
        return (memoryBytes / 100 * percentage) + (memoryBytes % 100 * percentage / 100);
    }

    public static long ValidateManualLimitBytes(long limitBytes)
    {
        if (limitBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limitBytes), "The memory limit must be greater than zero.");
        }

        return limitBytes;
    }

    public static long ValidateManualLimitBytes(long limitBytes, long? installedMemoryBytes)
    {
        ValidateManualLimitBytes(limitBytes);

        if (installedMemoryBytes is null)
        {
            return limitBytes;
        }

        if (installedMemoryBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(installedMemoryBytes), "Installed memory must be greater than zero.");
        }

        var minimum = installedMemoryBytes.Value / 100 + (installedMemoryBytes.Value % 100 == 0 ? 0 : 1);
        var maximum = GetAutomaticLimitBytes(installedMemoryBytes, MaximumPercentage)!.Value;
        if (limitBytes < minimum || limitBytes > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(limitBytes), "The memory limit must be between 1% and 80% of installed memory.");
        }

        return limitBytes;
    }

    public static long GetAdvancedFeatureCacheBudgetBytes(long limitBytes)
    {
        ValidateManualLimitBytes(limitBytes);
        return Math.Min(limitBytes / 32, 64L * 1024 * 1024);
    }

    public static ScanResourceLimits CreateScanLimits(long limitBytes, int processorCount)
    {
        ValidateManualLimitBytes(limitBytes);
        if (processorCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(processorCount), "The processor count must be greater than zero.");
        }

        const long mebibyte = 1024L * 1024;
        var limits = limitBytes switch
        {
            < 256 * mebibyte => new ScanResourceLimits(1, 1, 16 * 1024, 1),
            < 512 * mebibyte => new ScanResourceLimits(1, 1, 32 * 1024, 4),
            < 1024 * mebibyte => new ScanResourceLimits(2, 1, 64 * 1024, 8),
            _ => new ScanResourceLimits(4, 2, 128 * 1024, 32)
        };

        return limits with
        {
            HashConcurrency = Math.Min(limits.HashConcurrency, processorCount),
            SimilarConcurrency = Math.Min(limits.SimilarConcurrency, processorCount)
        };
    }
}
