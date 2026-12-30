namespace WinImageDupDelete.Core.Analysis;

public interface IAnalysisResultStore
{
    void Initialize();

    AnalyzedFileRecord? FindByPath(string path);

    void Upsert(AnalyzedFileRecord record);
}
