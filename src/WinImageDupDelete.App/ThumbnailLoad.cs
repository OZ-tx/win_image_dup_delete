namespace WinImageDupDelete.App;

// Created, started, and cancelled on the UI thread.
internal sealed class ThumbnailLoad
{
    private CancellationTokenSource? _cancellation = new();
    private bool _started;

    public async Task RunAsync(Func<CancellationToken, Task> load)
    {
        if (_started || _cancellation is null)
        {
            return;
        }

        _started = true;
        var cancellation = _cancellation;
        try
        {
            await load(cancellation.Token);
        }
        finally
        {
            _cancellation = null;
            cancellation.Dispose();
        }
    }

    public void Cancel()
    {
        if (_cancellation is null)
        {
            return;
        }

        if (_started)
        {
            _cancellation.Cancel();
        }
        else
        {
            _cancellation.Dispose();
            _cancellation = null;
        }
    }
}