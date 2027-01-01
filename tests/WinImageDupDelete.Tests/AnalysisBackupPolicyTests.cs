using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Tests;

public sealed class AnalysisBackupPolicyTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsDue_DisabledOrNotYetDue_ReturnsFalse()
    {
        Assert.False(AnalysisBackupPolicy.IsDue(false, 7, null, Now));
        Assert.False(AnalysisBackupPolicy.IsDue(true, 7, Now.AddDays(-7).AddTicks(1), Now));
    }

    [Fact]
    public void IsDue_FirstRunAndIntervalBoundary_ReturnTrue()
    {
        Assert.True(AnalysisBackupPolicy.IsDue(true, 7, null, Now));
        Assert.True(AnalysisBackupPolicy.IsDue(true, 7, Now.AddDays(-7), Now));
        Assert.True(AnalysisBackupPolicy.IsDue(true, 7, Now.AddDays(-8), Now));
    }

    [Fact]
    public void IsDue_FutureLastSuccess_AllowsRecoveryFromClockRollback()
    {
        Assert.True(AnalysisBackupPolicy.IsDue(true, 7, Now.AddDays(1), Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3651)]
    public void IsDue_RejectsInvalidInterval(int interval)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AnalysisBackupPolicy.IsDue(true, interval, null, Now));
    }
}