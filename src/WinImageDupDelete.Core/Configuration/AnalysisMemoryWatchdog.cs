using System.ComponentModel;
using System.Security;

namespace WinImageDupDelete.Core.Configuration;

public sealed record MemorySnapshot(long PrivateBytes, long AvailablePhysicalBytes);

public enum MemoryStopReason
{
    LimitExceeded,
    SystemMemoryLow,
    MonitoringFailed
}

public sealed record MemoryStop(MemoryStopReason Reason, MemorySnapshot? Snapshot, string? Error);

public sealed class AnalysisMemoryWatchdog : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly long _limitBytes;
    private readonly long _minimumAvailableBytes;
    private readonly Func<MemorySnapshot> _readSnapshot;
    private readonly CancellationTokenSource _operation;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _monitor;
    private MemoryStop? _failure;

    public AnalysisMemoryWatchdog(long limitBytes, Func<MemorySnapshot> readSnapshot, CancellationTokenSource operation, TimeSpan interval)
    {
        MemoryLimitPolicy.ValidateManualLimitBytes(limitBytes);
        ArgumentNullException.ThrowIfNull(readSnapshot);
        ArgumentNullException.ThrowIfNull(operation);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }
        _limitBytes = limitBytes;
        _minimumAvailableBytes = Math.Clamp(limitBytes / 8, 32L * 1024 * 1024, 128L * 1024 * 1024);
        _readSnapshot = readSnapshot;
        _operation = operation;
        _monitor = MonitorAsync(interval);
    }

    public MemoryStop? Failure => Volatile.Read(ref _failure);

    public MemoryStop? CheckNow()
    {
        lock (_gate)
        {
            if (_failure is not null || _operation.IsCancellationRequested)
            {
                return _failure;
            }
            try
            {
                var snapshot = _readSnapshot();
                if (snapshot.PrivateBytes < 0 || snapshot.AvailablePhysicalBytes < 0)
                {
                    throw new InvalidOperationException("Memory readings must not be negative.");
                }
                if (snapshot.PrivateBytes >= _limitBytes)
                {
                    _failure = new MemoryStop(MemoryStopReason.LimitExceeded, snapshot, null);
                }
                else if (snapshot.AvailablePhysicalBytes < _minimumAvailableBytes)
                {
                    _failure = new MemoryStop(MemoryStopReason.SystemMemoryLow, snapshot, null);
                }
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or
                                               UnauthorizedAccessException or SecurityException or PlatformNotSupportedException)
            {
                _failure = new MemoryStop(MemoryStopReason.MonitoringFailed, null, exception.Message);
            }

            if (_failure is not null)
            {
                _operation.Cancel();
            }
            return _failure;
        }
    }

    private async Task MonitorAsync(TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                if (CheckNow() is not null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _monitor.ConfigureAwait(false);
        _stop.Dispose();
    }
}
