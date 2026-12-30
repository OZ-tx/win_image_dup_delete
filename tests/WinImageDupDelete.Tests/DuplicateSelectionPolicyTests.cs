using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class DuplicateSelectionPolicyTests
{
    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(3, 2, true)]
    [InlineData(3, 3, false)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(1, 0, false)]
    public void LeavesAtLeastOneFile_ReturnsExpectedResult(int groupFileCount, int markedFileCount, bool expected)
    {
        Assert.Equal(expected, DuplicateSelectionPolicy.LeavesAtLeastOneFile(groupFileCount, markedFileCount));
    }
}
