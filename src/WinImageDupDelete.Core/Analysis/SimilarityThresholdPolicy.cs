namespace WinImageDupDelete.Core.Analysis;

public static class SimilarityThresholdPolicy
{
    public static int GetMaximumHammingDistance(int minimumSimilarityPercent)
    {
        if (minimumSimilarityPercent is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumSimilarityPercent), "The similarity threshold must be between 1 and 100 percent.");
        }

        return ((201 - (2 * minimumSimilarityPercent)) * 64) / 200;
    }

    public static bool ShouldRunCpuFallback(int minimumSimilarityPercent)
    {
        if (minimumSimilarityPercent is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumSimilarityPercent), "The similarity threshold must be between 1 and 100 percent.");
        }

        return minimumSimilarityPercent < 100;
    }

    public static int GetSimilarityPercent(int hammingDistance)
    {
        if (hammingDistance is < 0 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(hammingDistance), "The Hamming distance must be between 0 and 64 bits.");
        }

        return (int)Math.Round((64 - hammingDistance) * 100d / 64, MidpointRounding.AwayFromZero);
    }
}
