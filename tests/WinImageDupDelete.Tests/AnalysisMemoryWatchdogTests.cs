using System.ComponentModel;
using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Tests;

public sealed class AnalysisMemoryWatchdogTests
{
    private const long MiB = 1024 * 1024;

    [Fact]
    public async Task BudgetAndAvailableMemoryAreCheckedAtExactBoundaries()
    {
        using var operation = new CancellationTokenSource();
        var snapshot = new MemorySnapshot(1024 * MiB - 1, 128 * MiB);
        await using var watchdog = new AnalysisMemoryWatchdog(1024 * MiB, () => snapshot, operation, TimeSpan.FromMinutes(1));
        Assert.Null(watchdog.CheckNow());
        Assert.False(operation.IsCancellationRequested);
        snapshot = snapshot with { PrivateBytes = 1024 * MiB };
        Assert.Equal(MemoryStopReason.LimitExceeded, watchdog.CheckNow()!.Reason);
        Assert.True(operation.IsCancellationRequested);
    }

    [Fact]
    public async Task LowAvailableMemoryCancelsOperation()
    {
        using var operation = new CancellationTokenSource();
        await using var watchdog = new AnalysisMemoryWatchdog(1024 * MiB,
            () => new MemorySnapshot(100 * MiB, 128 * MiB - 1), operation, TimeSpan.FromMinutes(1));
        Assert.Equal(MemoryStopReason.SystemMemoryLow, watchdog.CheckNow()!.Reason);
        Assert.True(operation.IsCancellationRequested);
    }

    [Fact]
    public async Task FailedMonitoringCancelsInsteadOfContinuingUnchecked()
    {
        using var operation = new CancellationTokenSource();
        await using var watchdog = new AnalysisMemoryWatchdog(1024 * MiB,
            () => throw new Win32Exception(5), operation, TimeSpan.FromMinutes(1));
        var failure = watchdog.CheckNow();
        Assert.Equal(MemoryStopReason.MonitoringFailed, failure!.Reason);
        Assert.False(string.IsNullOrEmpty(failure.Error));
        Assert.True(operation.IsCancellationRequested);
    }

    [Fact]
    public async Task MonitorCancelsOnLaterMemoryGrowth()
    {
        using var operation = new CancellationTokenSource();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = operation.Token.Register(() => cancelled.TrySetResult());
        var calls = 0;
        await using var watchdog = new AnalysisMemoryWatchdog(1024 * MiB, () =>
            Interlocked.Increment(ref calls) == 1
                ? new MemorySnapshot(200 * MiB, 1024 * MiB)
                : new MemorySnapshot(1024 * MiB, 1024 * MiB), operation, TimeSpan.FromMilliseconds(200));
        Assert.Null(watchdog.CheckNow());
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MemoryStopReason.LimitExceeded, watchdog.Failure!.Reason);
    }

    [Fact]
    public async Task ExistingCancellationDoesNotCreateAMemoryFailure()
    {
        using var operation = new CancellationTokenSource();
        operation.Cancel();
        await using var watchdog = new AnalysisMemoryWatchdog(1024 * MiB,
            () => throw new InvalidOperationException("Should not sample"), operation, TimeSpan.FromMinutes(1));
        Assert.Null(watchdog.CheckNow());
    }
}
