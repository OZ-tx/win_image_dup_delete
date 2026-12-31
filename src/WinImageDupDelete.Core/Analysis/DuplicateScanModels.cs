namespace WinImageDupDelete.Core.Analysis;

public sealed record DuplicateFile(string Path, long SizeBytes, string Sha256);

public sealed record DuplicateGroup(string Sha256, long SizeBytes, IReadOnlyList<DuplicateFile> Files);

public sealed record ScanIssue(string Path, string Message);

public sealed record DuplicateScanProgress(
    string Stage,
    int Completed,
    int Total,
    int DiscoveredImageCount,
    int CandidateFileCount);

public sealed record DuplicateScanResult(
    string RootPath,
    int DiscoveredImageCount,
    int HashedFileCount,
    IReadOnlyList<string> ImagePaths,
    IReadOnlyList<DuplicateGroup> Groups,
    IReadOnlyList<ScanIssue> Issues);
