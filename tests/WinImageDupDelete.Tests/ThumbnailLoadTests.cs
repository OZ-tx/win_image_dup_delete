using WinImageDupDelete.App;

namespace WinImageDupDelete.Tests;

public sealed class ThumbnailLoadTests
{
    [Fact]
    public async Task CancelBeforeStart_PreventsLoad()
    {
        var load = new ThumbnailLoad();
        var started = false;
        load.Cancel();
        load.Cancel();

        await load.RunAsync(_ => { started = true; return Task.CompletedTask; });

        Assert.False(started);
    }

    [Fact]
    public async Task CancelWhileRunning_NotifiesTheLoadAndAllowsCleanup()
    {
        var load = new ThumbnailLoad();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;
        var running = load.RunAsync(token => { observedToken = token; return completion.Task; });

        Assert.False(observedToken.IsCancellationRequested);
        load.Cancel();
        Assert.True(observedToken.IsCancellationRequested);
        completion.SetResult();
        await running;
        load.Cancel();
    }

    [Fact]
    public async Task RepeatedStart_OnlyRunsOnce()
    {
        var load = new ThumbnailLoad();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var first = load.RunAsync(_ => { count++; return completion.Task; });
        await load.RunAsync(_ => { count++; return Task.CompletedTask; });
        completion.SetResult();
        await first;
        await load.RunAsync(_ => { count++; return Task.CompletedTask; });

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task CancelWhileWaiting_CancelsPendingWork()
    {
        var load = new ThumbnailLoad();
        using var gate = new SemaphoreSlim(0, 1);
        var running = load.RunAsync(token => gate.WaitAsync(token));

        load.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        load.Cancel();
    }

    [Fact]
    public async Task FailedLoad_CleansUpAndCannotRestart()
    {
        var load = new ThumbnailLoad();
        var started = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => load.RunAsync(_ =>
        {
            started++;
            throw new InvalidOperationException("failed");
        }));
        load.Cancel();
        await load.RunAsync(_ => { started++; return Task.CompletedTask; });

        Assert.Equal(1, started);
    }
}