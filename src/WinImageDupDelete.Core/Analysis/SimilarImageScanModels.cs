namespace WinImageDupDelete.Core.Analysis;

public sealed record SimilarImageMatch(DuplicateFile File, int BestSimilarityPercent);

public sealed record SimilarImageGroup(ulong PerceptualHash, IReadOnlyList<SimilarImageMatch> Files);

public sealed record AnalyzedSimilarImage(DuplicateFile File, ulong PerceptualHash)
{
    public DateTimeOffset? LastModifiedUtc { get; init; }
}

public sealed record SimilarImageScanProgress(int Completed, int Total, string Stage);

public sealed record SimilarImageScanResult(
    int AnalyzedFileCount,
    int SuccessfulFileCount,
    IReadOnlyList<AnalyzedSimilarImage> AnalyzedImages,
    IReadOnlyList<SimilarImageGroup> Groups,
    IReadOnlyList<ScanIssue> Issues);
