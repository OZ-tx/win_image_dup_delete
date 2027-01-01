namespace WinImageDupDelete.Core.Configuration;

public static class AnalysisBackupPolicy
{
    public const int DefaultIntervalDays = 7;
    public const int MinimumIntervalDays = 1;
    public const int MaximumIntervalDays = 3650;

    public static bool IsDue(bool enabled, int intervalDays, DateTimeOffset? lastSuccessUtc, DateTimeOffset nowUtc)
    {
        if (intervalDays is < MinimumIntervalDays or > MaximumIntervalDays)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalDays));
        }

        return enabled && (lastSuccessUtc is null || lastSuccessUtc > nowUtc ||
            nowUtc - lastSuccessUtc >= TimeSpan.FromDays(intervalDays));
    }
}