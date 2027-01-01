namespace WinImageDupDelete.Core.Analysis;

public sealed record AnalyzedFileRecord(
    string Path,
    long FileSize,
    DateTimeOffset LastModifiedUtc,
    string? Sha256,
    int AnalysisMethodVersion,
    DateTimeOffset AnalyzedAtUtc,
    ulong? PerceptualHash = null);
