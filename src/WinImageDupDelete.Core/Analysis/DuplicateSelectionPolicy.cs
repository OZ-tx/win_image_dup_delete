namespace WinImageDupDelete.Core.Analysis;

public static class DuplicateSelectionPolicy
{
    public static bool LeavesAtLeastOneFile(int groupFileCount, int markedFileCount)
    {
        return groupFileCount >= 2 && markedFileCount >= 0 && markedFileCount < groupFileCount;
    }
}
