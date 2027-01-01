#if DEBUG
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WinImageDupDelete.App;

internal static class ScanDiagnostics
{
    private const string LayoutExceptionName = "Microsoft.UI.Xaml.LayoutCycleException";
    private static long _sequence;
    private static string _lastStage = "アプリ起動前";
    private static int _thumbnailsStarted;
    private static int _thumbnailsSucceeded;
    private static int _thumbnailsFailed;
    private static int _thumbnailsCancelled;
    [ThreadStatic]
    private static bool _reportingException;

    public static bool SuppressThumbnails { get; private set; }

    public static void Initialize()
    {
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        Record("診断開始");
    }

    public static void ConfigureThumbnails(bool suppressThumbnails)
    {
        SuppressThumbnails = suppressThumbnails;
        Record("サムネイル診断設定", $"suppressThumbnails={SuppressThumbnails}");
    }

    public static IProgress<T> TrackProgress<T>(IProgress<T> progress, Func<T, string> getStage) =>
        new TrackedProgress<T>(progress, getStage);

    public static void Record(string stage, string? details = null)
    {
        Volatile.Write(ref _lastStage, stage);
        Write($"{stage}{(details is null ? string.Empty : $" | {details}")}");
    }

    public static void RecordLayoutException(string source, Exception exception)
    {
        if (exception.GetType().FullName != LayoutExceptionName || _reportingException)
        {
            return;
        }

        _reportingException = true;
        try
        {
            Write($"{source} | 直近の段階: {Volatile.Read(ref _lastStage)} | {ThumbnailCounts()} | {exception}");
            Write($"例外通知時の現在のスタック（発生元とは限りません）: {Environment.StackTrace}");
        }
        finally
        {
            _reportingException = false;
        }
    }

    public static void ThumbnailStarted()
    {
        var started = Interlocked.Increment(ref _thumbnailsStarted);
        if (started == 1 || started % 100 == 0)
        {
            Write($"サムネイル読み込み開始 | {ThumbnailCounts()}");
        }
    }

    public static void ThumbnailFinished(bool succeeded, bool cancelled)
    {
        var finished = cancelled
            ? Interlocked.Increment(ref _thumbnailsCancelled)
            : succeeded
                ? Interlocked.Increment(ref _thumbnailsSucceeded)
                : Interlocked.Increment(ref _thumbnailsFailed);
        if (finished == 1 || finished % 100 == 0)
        {
            Write($"サムネイル読み込み{(cancelled ? "中止" : succeeded ? "成功" : "失敗")} | {ThumbnailCounts()}");
        }
    }

    private static string ThumbnailCounts() =>
        $"thumbnailStarted={Volatile.Read(ref _thumbnailsStarted)} thumbnailSucceeded={Volatile.Read(ref _thumbnailsSucceeded)} thumbnailFailed={Volatile.Read(ref _thumbnailsFailed)} thumbnailCancelled={Volatile.Read(ref _thumbnailsCancelled)}";

    private static void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs args) =>
        RecordLayoutException("FirstChanceException", args.Exception);

    private static void Write(string message)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        Debug.WriteLine($"[ScanDiag #{sequence} {DateTimeOffset.UtcNow:O} thread={Environment.CurrentManagedThreadId}] {message}");
    }

    private sealed class TrackedProgress<T>(IProgress<T> progress, Func<T, string> getStage) : IProgress<T>
    {
        private string? _lastReportedStage;

        public void Report(T value)
        {
            var stage = getStage(value);
            if (Interlocked.Exchange(ref _lastReportedStage, stage) != stage)
            {
                Record($"進捗通知: {stage}");
            }

            progress.Report(value);
        }
    }
}
#endif