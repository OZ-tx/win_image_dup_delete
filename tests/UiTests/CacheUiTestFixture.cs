#if CACHE_UI_TEST
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;

namespace WinImageDupDelete.App;

public sealed partial class MainPage
{
    private void AttachCacheUiTest(string root)
    {
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started)
            {
                return;
            }
            started = true;
            var reportPath = Path.Combine(root, "result.txt");
            var report = "FAIL: test did not complete.";
            try
            {
                File.WriteAllText(Path.Combine(root, "process.pid"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                await WaitForCacheUiTestAsync(() => File.Exists(Path.Combine(root, "runner.ready")), "runner handshake");
                _selectedFolder = Path.Combine(root, "Images");
                _useCudaWhenAvailable = false;
                _similarityThresholdPercent = 84;
                _enableCpuOrbCropSearch = false;
                _enableCpuSsimComparison = false;
                _suppressThumbnailsSetting = true;
                var store = _analysisResultStore as SqliteAnalysisResultStore
                    ?? throw new InvalidOperationException("The isolated analysis database is unavailable.");
                var first = Path.Combine(_selectedFolder, "first.bmp");
                var second = Path.Combine(_selectedFolder, "second.bmp");
                var template = Path.Combine(root, "vertical.bmp");
                foreach (var path in new[] { first, second, template })
                {
                    if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException("The UI test input is invalid.");
                    }
                }

                var originalTime = File.GetLastWriteTimeUtc(second);
                var originalLength = new FileInfo(second).Length;
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && store.FindByPath(second)?.PerceptualHash is not null, "initial scan");
                if (_duplicateGroups.Count != 0 || _issues.Count != 0)
                {
                    throw new InvalidOperationException("The original images did not produce the expected initial result.");
                }

                var oldRecord = store.FindByPath(second)!;
                File.Copy(template, second, true);
                File.SetLastWriteTimeUtc(second, originalTime);
                if (new FileInfo(second).Length != originalLength || File.GetLastWriteTimeUtc(second) != originalTime)
                {
                    throw new InvalidOperationException("The test did not preserve the file metadata.");
                }

                _similarityThresholdPercent = 100;
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && _duplicateGroups.Count == 1, "exact scan");
                var afterExact = store.FindByPath(second)!;
                if (afterExact.Sha256 == oldRecord.Sha256 || afterExact.PerceptualHash is not null || _issues.Count != 0)
                {
                    throw new InvalidOperationException("The exact scan did not update and invalidate the changed cache entry.");
                }

                _similarityThresholdPercent = 84;
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && store.FindByPath(second)?.PerceptualHash is not null, "similarity scan");
                var firstRecord = store.FindByPath(first)!;
                var updated = store.FindByPath(second)!;
                if (updated.Sha256 != firstRecord.Sha256 || updated.PerceptualHash == oldRecord.PerceptualHash ||
                    updated.PerceptualHash != firstRecord.PerceptualHash || _issues.Count != 0)
                {
                    throw new InvalidOperationException("The changed image was not reanalyzed safely.");
                }

                DuplicateResultsScroll.StartBringIntoView();
                await WaitForCacheUiTestAsync(() => FindCacheUiTestCard() is not null, "result card");
                var card = FindCacheUiTestCard()!;
                var file = card.Tag as DuplicateFile ?? throw new InvalidOperationException("The result card has no file.");
                card.IsChecked = true;
                if (!_selectionState.IsSelected(file.Path) || MoveSelectedButton.IsEnabled)
                {
                    throw new InvalidOperationException("Diagnostic selection did not preserve the safety guard.");
                }

                report = "PASS: same-metadata change refreshed hashes, updated the exact group, and preserved diagnostic selection safety.";
            }
            catch (Exception exception)
            {
                report = $"FAIL: {exception}";
            }
            finally
            {
                try
                {
                    File.WriteAllText(reportPath, report);
                }
                finally
                {
                    ((App)Application.Current).MainWindow?.Close();
                }
            }
        };
    }

    private ToggleButton? FindCacheUiTestCard()
    {
        if (GroupResultsHost.TryGetElement(0) is not ContentPresenter { Content: Border { Child: StackPanel panel } })
        {
            return null;
        }
        if (panel.Children[1] is not ScrollViewer { Content: ItemsRepeater cards })
        {
            return null;
        }
        return (cards.TryGetElement(0) as ContentPresenter)?.Content as ToggleButton;
    }

    private static async Task WaitForCacheUiTestAsync(Func<bool> condition, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(100);
        }

        throw new TimeoutException($"Timed out during {stage}.");
    }
}
#endif
