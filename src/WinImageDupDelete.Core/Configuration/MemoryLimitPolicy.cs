namespace WinImageDupDelete.Core.Configuration;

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
}
