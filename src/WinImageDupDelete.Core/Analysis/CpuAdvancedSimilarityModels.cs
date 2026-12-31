namespace WinImageDupDelete.Core.Analysis;

public sealed record CpuAdvancedSimilarityOptions(
    bool EnableOrbCropSearch,
    bool EnableSsimComparison);

public sealed record CpuAdvancedSimilarityResult(
    IReadOnlyList<SimilarImageGroup> Groups,
    IReadOnlyList<ScanIssue> Issues);
