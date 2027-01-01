namespace WinImageDupDelete.Core.Analysis;

public sealed record CpuAdvancedSimilarityOptions(
    bool EnableOrbCropSearch,
    bool EnableSsimComparison)
{
    public long FeatureCacheBudgetBytes { get; init; } = 16L * 1024 * 1024;
}

public sealed record CpuAdvancedSimilarityResult(
    IReadOnlyList<SimilarImageGroup> Groups,
    IReadOnlyList<ScanIssue> Issues);
