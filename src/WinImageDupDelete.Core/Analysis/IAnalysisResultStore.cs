namespace WinImageDupDelete.Core.Analysis;

public interface IAnalysisResultStore
{
    void Initialize();

    AnalyzedFileRecord? FindByPath(string path);

    IReadOnlyDictionary<string, AnalyzedFileRecord> FindByPaths(IReadOnlyCollection<string> paths);

    void Upsert(AnalyzedFileRecord record);

    void UpsertRange(IReadOnlyCollection<AnalyzedFileRecord> records);

    int RemoveMissingUnderRoot(string rootPath, IReadOnlyCollection<string> currentPaths, CancellationToken cancellationToken = default);

    int DeleteAll();
}
