#if CACHE_UI_TEST
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using ApplicationDataCompositeValue = Windows.Storage.ApplicationDataCompositeValue;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Core.Configuration;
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

                var installedMemory = _installedMemoryBytes;
                _installedMemoryBytes = 16L * 1024 * Mebibyte;
                _testMemoryOptions = null;
                _memoryUsePercentage = true;
                _memorySettingValue = 10;
                LoadMemoryOptions();
                UpdateStartScanButton();
                if (_memoryLimitBytes != 16L * 1024 * Mebibyte / 10 || !StartScanButton.IsEnabled)
                {
                    throw new InvalidOperationException("The default memory target was not 10% of installed memory.");
                }

                var testWindow = ((App)Application.Current).MainWindow?.AppWindow
                    ?? throw new InvalidOperationException("The UI test window is unavailable.");
                var originalWindowSize = testWindow.Size;
                testWindow.Resize(new Windows.Graphics.SizeInt32(1000, 800));
                await WaitForCacheUiTestAsync(() => XamlRoot.Size.Height > 500, "large options window");
                OptionsButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "memory options dialog");
                var optionsDialog = FindDialog("オプション")!;
                var optionsScroll = optionsDialog.Content as ScrollViewer
                    ?? throw new InvalidOperationException("Options content is not scrollable.");
                var optionsPanel = (StackPanel)optionsScroll.Content;
                var previousMaximumHeight = optionsScroll.MaxHeight;
                testWindow.Resize(new Windows.Graphics.SizeInt32(1000, 480));
                await WaitForCacheUiTestAsync(() => optionsScroll.MaxHeight < previousMaximumHeight - 50, "resized options viewport");
                await WaitForCacheUiTestAsync(() => optionsScroll.ScrollableHeight > 0, "scrollable options content");
                await WaitForCacheUiTestAsync(() => FindOptionsVerticalScrollBar(optionsScroll) is { ActualWidth: > 0 } &&
                    optionsPanel.Children.OfType<Control>().Where(control => control is ComboBox or TextBox).All(control => control.ActualWidth > 0), "options input layout");
                AssertOptionsInputsClearOfScrollbar(optionsScroll, optionsPanel);
                var previousWidth = optionsPanel.ActualWidth;
                testWindow.Resize(new Windows.Graphics.SizeInt32(520, 480));
                await WaitForCacheUiTestAsync(() => optionsPanel.ActualWidth < previousWidth - 5, "narrow options layout");
                AssertOptionsInputsClearOfScrollbar(optionsScroll, optionsPanel);
                var narrowWidth = optionsPanel.ActualWidth;
                testWindow.Resize(new Windows.Graphics.SizeInt32(1000, 480));
                await WaitForCacheUiTestAsync(() => optionsPanel.ActualWidth > narrowWidth + 5, "restored options width");
                AssertOptionsInputsClearOfScrollbar(optionsScroll, optionsPanel);
                optionsScroll.ChangeView(null, optionsScroll.ScrollableHeight, null, true);
                await WaitForCacheUiTestAsync(() => optionsScroll.VerticalOffset > 0, "options scrolling");
                if (!optionsPanel.Children.OfType<TextBlock>().Any(text => text.Text.Contains(store.DatabasePath, StringComparison.OrdinalIgnoreCase)) ||
                    !optionsPanel.Children.OfType<TextBlock>().Any(text => text.Text.Contains("分析時のメモリ目標", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("The database path or memory status is missing from options.");
                }
                var memoryMode = optionsPanel.Children.OfType<ComboBox>().Single();
                var memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                var now = DateTimeOffset.UtcNow;
                var cachePath = Path.Combine(_selectedFolder, "temporary-cache.jpg");
                var backupMarker = Path.Combine(_backupService.BackupDirectory, "ui-test-backup.db");
                File.WriteAllText(backupMarker, "keep existing backup");
                store.Upsert(new AnalyzedFileRecord(cachePath, 1, now, "test", 1, now));
                memoryBoxes[0].Text = "19";
                InvokeDialogButton(optionsDialog, "分析キャッシュをすべて消去");
                await WaitForCacheUiTestAsync(() => HasDialogButton("分析キャッシュを消去しますか？", "キャンセル"), "cancel cache confirmation");
                InvokeDialogButton(FindDialog("分析キャッシュを消去しますか？")!, "キャンセル");
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "return to options after cancel");
                optionsDialog = FindDialog("オプション")!;
                optionsPanel = GetOptionsPanel(optionsDialog);
                await WaitForCacheUiTestAsync(() => ((ScrollViewer)optionsDialog.Content).VerticalOffset > 0, "return to cache settings after cancellation");
                memoryMode = optionsPanel.Children.OfType<ComboBox>().Single();
                memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                if (store.FindByPath(cachePath) is null || memoryBoxes[0].Text != "19" || _memorySettingValue != 10)
                {
                    throw new InvalidOperationException("Cancelling cache deletion changed the cache or unsaved memory settings.");
                }
                InvokeDialogButton(optionsDialog, "分析キャッシュをすべて消去");
                await WaitForCacheUiTestAsync(() => HasDialogButton("分析キャッシュを消去しますか？", "消去"), "confirm cache deletion");
                InvokeDialogButton(FindDialog("分析キャッシュを消去しますか？")!, "消去");
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "return to options after cache deletion");
                optionsDialog = FindDialog("オプション")!;
                optionsPanel = GetOptionsPanel(optionsDialog);
                await WaitForCacheUiTestAsync(() => ((ScrollViewer)optionsDialog.Content).VerticalOffset > 0, "return to cache result");
                memoryMode = optionsPanel.Children.OfType<ComboBox>().Single();
                memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                if (store.FindByPath(cachePath) is not null || File.ReadAllText(backupMarker) != "keep existing backup" ||
                    memoryBoxes[0].Text != "19" || _memorySettingValue != 10 ||
                    !optionsPanel.Children.OfType<InfoBar>().Any(info => info.IsOpen && info.Severity == InfoBarSeverity.Success))
                {
                    throw new InvalidOperationException("Cache deletion did not preserve unsaved options and report success.");
                }
                store.Upsert(new AnalyzedFileRecord(cachePath, 1, now, "test", 1, now));
                _analysisResultStore = new FailingDeleteStore();
                InvokeDialogButton(optionsDialog, "分析キャッシュをすべて消去");
                await WaitForCacheUiTestAsync(() => HasDialogButton("分析キャッシュを消去しますか？", "消去"), "confirm failing cache deletion");
                InvokeDialogButton(FindDialog("分析キャッシュを消去しますか？")!, "消去");
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "return to options after cache failure");
                optionsDialog = FindDialog("オプション")!;
                optionsPanel = GetOptionsPanel(optionsDialog);
                memoryMode = optionsPanel.Children.OfType<ComboBox>().Single();
                memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                if (_analysisResultStore is not null || store.FindByPath(cachePath) is null || memoryBoxes[0].Text != "19" ||
                    optionsPanel.Children.OfType<Button>().Single(button => (string?)button.Content == "分析キャッシュをすべて消去").IsEnabled ||
                    !optionsPanel.Children.OfType<InfoBar>().Any(info => info.IsOpen && info.Severity == InfoBarSeverity.Warning && info.Message.Contains("test failure", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("Cache failure was not reported safely in options.");
                }
                _analysisResultStore = store;
                _analysisCacheWarning = null;
                store.DeleteAll();
                File.Delete(backupMarker);
                optionsScroll = (ScrollViewer)optionsDialog.Content;
                await SetTextAndWaitAsync(memoryBoxes[0], "81");
                await WaitForCacheUiTestAsync(() => optionsScroll.ScrollableHeight > 0, "cache failure scroll range");
                await WaitForCacheUiTestAsync(() =>
                {
                    if (Math.Abs(optionsScroll.VerticalOffset - optionsScroll.ScrollableHeight) < 1)
                    {
                        return true;
                    }
                    optionsScroll.ChangeView(null, optionsScroll.ScrollableHeight, null, true);
                    return false;
                }, "scroll to bottom before validation");
                var previousOffset = optionsScroll.VerticalOffset;
                InvokeDialogButton(optionsDialog, "保存");
                await WaitForCacheUiTestAsync(() => optionsScroll.VerticalOffset < previousOffset, "scroll to memory validation");
                if (!_dialogOpen || optionsPanel.Children.OfType<TextBlock>().All(text => text.Visibility != Visibility.Visible || !text.Text.Contains("1～80", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("The memory percentage limit was not enforced.");
                }
                memoryMode.SelectedIndex = 1;
                await SetTextAndWaitAsync(memoryBoxes[1], "14000");
                InvokeDialogButton(optionsDialog, "保存");
                if (!_dialogOpen || optionsPanel.Children.OfType<TextBlock>().All(text => text.Visibility != Visibility.Visible || !text.Text.Contains("1～80", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("The 80% limit was not enforced for manual memory values.");
                }
                memoryMode.SelectedIndex = 0;
                await SetTextAndWaitAsync(memoryBoxes[0], "20");
                InvokeDialogButton(optionsDialog, "保存");
                await WaitForCacheUiTestAsync(() => !_dialogOpen, "save memory percentage");
                testWindow.Resize(originalWindowSize);
                if (_memoryLimitBytes != 16L * 1024 * Mebibyte / 5 || _testMemoryOptions is not ApplicationDataCompositeValue || _testBackupOptions is null)
                {
                    throw new InvalidOperationException("Memory and backup options were not saved to the isolated test settings.");
                }
                var savedMemoryOptions = _testMemoryOptions;
                _memorySettingValue = 10;
                LoadMemoryOptions();
                if (_memorySettingValue != 20 || _memoryLimitBytes != 16L * 1024 * Mebibyte / 5)
                {
                    throw new InvalidOperationException("Saved memory options were not restored.");
                }
                _testMemoryOptions = new ApplicationDataCompositeValue { ["Mode"] = "Percent", ["Value"] = 81L };
                LoadMemoryOptions();
                UpdateStartScanButton();
                if (_memoryLimitBytes is not null || StartScanButton.IsEnabled || StatusInfoBar.Severity != InfoBarSeverity.Warning)
                {
                    throw new InvalidOperationException("Invalid persisted memory settings did not block scanning with a warning.");
                }
                _testMemoryOptions = savedMemoryOptions;
                LoadMemoryOptions();
                UpdateStartScanButton();

                OptionsButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "reopen memory options");
                optionsDialog = FindDialog("オプション")!;
                optionsPanel = GetOptionsPanel(optionsDialog);
                memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                memoryBoxes[0].Text = "30";
                optionsDialog.Hide();
                await WaitForCacheUiTestAsync(() => !_dialogOpen, "cancel memory options");
                if (_memorySettingValue != 20)
                {
                    throw new InvalidOperationException("Cancelling options changed the memory setting.");
                }

                _installedMemoryBytes = null;
                _testMemoryOptions = null;
                LoadMemoryOptions();
                UpdateStartScanButton();
                if (_memoryLimitBytes is not null || StartScanButton.IsEnabled)
                {
                    throw new InvalidOperationException("Unknown installed memory did not require a manual setting.");
                }
                OptionsButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("オプション") is not null, "manual memory options");
                optionsDialog = FindDialog("オプション")!;
                optionsPanel = GetOptionsPanel(optionsDialog);
                memoryMode = optionsPanel.Children.OfType<ComboBox>().Single();
                memoryBoxes = optionsPanel.Children.OfType<TextBox>().ToArray();
                if (memoryMode.SelectedIndex != 1)
                {
                    throw new InvalidOperationException("Manual mode was not selected when installed memory was unknown.");
                }
                memoryBoxes[1].Text = "1024";
                InvokeDialogButton(optionsDialog, "保存");
                await WaitForCacheUiTestAsync(() => !_dialogOpen, "save manual memory limit");
                if (_memoryLimitBytes != 1024L * Mebibyte || !StartScanButton.IsEnabled)
                {
                    throw new InvalidOperationException("Manual memory limit did not enable scanning.");
                }

                _installedMemoryBytes = installedMemory ?? 16L * 1024 * Mebibyte;
                _testMemoryOptions = savedMemoryOptions;
                LoadMemoryOptions();

                AutoSelectionSettingsButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("自動選択設定") is not null, "automatic selection settings dialog");
                var settingsDialog = FindDialog("自動選択設定")!;
                var controls = ((StackPanel)settingsDialog.Content).Children.OfType<ComboBox>().ToArray();
                if (controls.Length != 4)
                {
                    throw new InvalidOperationException("The automatic selection settings dialog must contain four priorities.");
                }
                controls[0].SelectedIndex = 5;
                controls[1].SelectedIndex = 6;
                InvokeDialogButton(settingsDialog, "保存");
                if (!_dialogOpen || ((StackPanel)settingsDialog.Content).Children.OfType<TextBlock>().All(text => text.Visibility != Visibility.Visible || !text.Text.Contains("同じ項目", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("Duplicate criteria were not rejected in the dialog.");
                }
                controls[1].SelectedIndex = 0;
                controls[2].SelectedIndex = 2;
                InvokeDialogButton(settingsDialog, "保存");
                if (!_dialogOpen || ((StackPanel)settingsDialog.Content).Children.OfType<TextBlock>().All(text => text.Visibility != Visibility.Visible || !text.Text.Contains("空き", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException("A gap in priority order was not rejected in the dialog.");
                }
                controls[1].SelectedIndex = 2;
                controls[2].SelectedIndex = 0;
                controls[3].SelectedIndex = 0;
                InvokeDialogButton(settingsDialog, "保存");
                await WaitForCacheUiTestAsync(() => !_dialogOpen, "saving automatic selection settings");
                if (_testAutoSelectionPreferences is not string saved || saved != "LastModified:High;Resolution:Low" ||
                    !AutoSelectionSettingsSummaryText.Text.Contains("更新日時が新しい画像 → 解像度が低い画像", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The chosen priority order was not saved and shown.");
                }
                _autoSelectionPreferences = AutoSelectionPreferences.Default();
                LoadAutoSelectionPreferences();
                if (AutoSelectionPreferences.Serialize(_autoSelectionPreferences) != saved)
                {
                    throw new InvalidOperationException("Saved priorities were not restored.");
                }

                AutoSelectionSettingsButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("自動選択設定") is not null, "reopened automatic selection settings");
                settingsDialog = FindDialog("自動選択設定")!;
                controls = ((StackPanel)settingsDialog.Content).Children.OfType<ComboBox>().ToArray();
                if (controls[0].SelectedIndex != 5 || controls[1].SelectedIndex != 2 || controls[2].SelectedIndex != 0)
                {
                    throw new InvalidOperationException("Reopened dialog did not display saved priorities.");
                }
                controls[0].SelectedIndex = 1;
                settingsDialog.Hide();
                await WaitForCacheUiTestAsync(() => !_dialogOpen, "cancel automatic selection settings");
                if (AutoSelectionPreferences.Serialize(_autoSelectionPreferences) != saved)
                {
                    throw new InvalidOperationException("Cancelling settings changed the stored priorities.");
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
                if (IsAnalysisCacheException(new FormatException()) || IsAnalysisCacheException(new OverflowException()) ||
                    IsAnalysisCacheException(new OperationCanceledException()))
                {
                    throw new InvalidOperationException("Unrelated parsing failures or cancellation were classified as cache errors.");
                }
                var limits = MemoryLimitPolicy.CreateScanLimits(_memoryLimitBytes!.Value, Environment.ProcessorCount);
                foreach (var invalidHash in new[] { "not-hex", "10000000000000000" })
                {
                    using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()))
                    {
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = "UPDATE AnalyzedFiles SET PerceptualHash = $hash WHERE Path = $path;";
                        command.Parameters.AddWithValue("$hash", invalidHash);
                        command.Parameters.AddWithValue("$path", second);
                        if (command.ExecuteNonQuery() != 1)
                        {
                            throw new InvalidOperationException("The invalid cache fixture was not written.");
                        }
                    }

                    _analysisResultStore = store;
                    var exactFallback = await ScanDuplicatesWithCacheFallbackAsync(
                        _selectedFolder, new Progress<DuplicateScanProgress>(), CancellationToken.None, limits);
                    if (_analysisResultStore is not null || !StatusInfoBar.IsOpen || StatusInfoBar.Severity != InfoBarSeverity.Warning ||
                        !StatusInfoBar.Message.Contains(second, StringComparison.OrdinalIgnoreCase) ||
                        exactFallback.DiscoveredImageCount != 2 || exactFallback.HashedFileCount != 2 || exactFallback.Issues.Count != 0)
                    {
                        throw new InvalidOperationException("Malformed cache data did not trigger the exact scan fallback.");
                    }

                    _analysisResultStore = store;
                    var similarFallback = await ScanSimilarImagesWithCacheFallbackAsync(
                        [first, second], new Progress<SimilarImageScanProgress>(), CancellationToken.None, new CpuPerceptualHashComputer(), limits);
                    if (_analysisResultStore is not null || !StatusInfoBar.IsOpen || StatusInfoBar.Severity != InfoBarSeverity.Warning ||
                        !StatusInfoBar.Message.Contains(second, StringComparison.OrdinalIgnoreCase) ||
                        similarFallback.SuccessfulFileCount != 2 || similarFallback.Issues.Count != 0)
                    {
                        throw new InvalidOperationException("Malformed cache data did not trigger the similarity scan fallback.");
                    }

                    using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()))
                    {
                        connection.Open();
                        using var command = connection.CreateCommand();
                        command.CommandText = "SELECT PerceptualHash FROM AnalyzedFiles WHERE Path = $path;";
                        command.Parameters.AddWithValue("$path", second);
                        if (!string.Equals(command.ExecuteScalar() as string, invalidHash, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("The fallback unexpectedly changed the invalid cache record.");
                        }
                    }
                    store.Upsert(oldRecord);
                }
                _analysisResultStore = store;
                _analysisCacheWarning = null;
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
                _testAutoSelectionPreferences = "invalid";
                LoadAutoSelectionPreferences();
                UpdateMoveButtonState();
                if (!_invalidAutoSelectionPreferences || AutoSelectButton.IsEnabled || StatusInfoBar.Severity != InfoBarSeverity.Warning)
                {
                    throw new InvalidOperationException("Invalid persisted priorities did not disable automatic selection with a warning.");
                }
                _testAutoSelectionPreferences = saved;
                LoadAutoSelectionPreferences();
                UpdateMoveButtonState();
                if (_invalidAutoSelectionPreferences || !AutoSelectButton.IsEnabled)
                {
                    throw new InvalidOperationException("Restored priorities did not re-enable automatic selection.");
                }
                File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-2));
                File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddDays(-1));
                var metadata = await AutomaticSelectionMetadataReader.ReadAsync(_selectedFolder,
                    _duplicateGroups.SelectMany(group => group.Files), new Progress<(int, int)>(), CancellationToken.None);
                if (metadata.Issues.Count != 0 || metadata.Metadata.Count != 2 ||
                    metadata.Metadata.Values.Any(item => item.PixelCount != 64 * 64 || item.SizeBytes != originalLength ||
                        item.RelativeFolderDepth != 0 || item.LastModifiedUtc.Offset != TimeSpan.Zero))
                {
                    throw new InvalidOperationException("Automatic selection metadata did not match the test images.");
                }
                AutoSelectButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => FindDialog("削除候補の自動選択") is not null, "automatic selection confirmation");
                InvokeDialogButton(FindDialog("削除候補の自動選択")!, "マークを追加");
                await WaitForCacheUiTestAsync(() => !_dialogOpen && _scanCancellation is null && _selectionState.GetSelectedFiles().Count == 1, "automatic selection");
                if (_selectionState.GetSelectedFiles().Count != 1 || !_selectionState.IsSelected(first) || _selectionState.IsSelected(second) || _issues.Count != 0 ||
                    _fileSelections.Any(toggle => toggle.Tag is DuplicateFile visible &&
                        (toggle.IsChecked == true) != _selectionState.IsSelected(visible.Path)) ||
                    !File.Exists(first) || !File.Exists(second) || MoveSelectedButton.IsEnabled)
                {
                    throw new InvalidOperationException("Automatic selection did not synchronize cards or preserve files and diagnostic safety.");
                }

                var existing = _selectionState.GetSelectedFiles().Select(file => file.Path).ToArray();
                File.Delete(second);
                await RunAutomaticSelectionAsync(_autoSelectionPreferences);
                if (_issues.Count != 1 || !_issues[0].Path.Equals(second, StringComparison.OrdinalIgnoreCase) ||
                    !_selectionState.GetSelectedFiles().Select(file => file.Path).SequenceEqual(existing, StringComparer.OrdinalIgnoreCase) ||
                    StatusInfoBar.Severity != InfoBarSeverity.Warning)
                {
                    throw new InvalidOperationException("Missing image did not protect the group and preserve existing selections.");
                }
                File.Copy(first, second);
                _issues.Clear();
                File.WriteAllBytes(second, new byte[checked((int)originalLength)]);
                await RunAutomaticSelectionAsync(_autoSelectionPreferences);
                if (_issues.Count != 1 || !_issues[0].Path.Equals(second, StringComparison.OrdinalIgnoreCase) ||
                    !_selectionState.GetSelectedFiles().Select(file => file.Path).SequenceEqual(existing, StringComparer.OrdinalIgnoreCase) ||
                    StatusInfoBar.Severity != InfoBarSeverity.Warning)
                {
                    throw new InvalidOperationException("Invalid image data did not protect the group and preserve existing selections.");
                }
                File.Copy(first, second, true);
                _issues.Clear();
                RenderIssues();
                _selectionState = new DuplicateSelectionState(_duplicateGroups, _similarGroups);
                RenderGroups();
                await WaitForCacheUiTestAsync(() => FindCacheUiTestCard() is not null, "refreshed result card");
                var card = FindCacheUiTestCard()!;
                var file = card.Tag as DuplicateFile ?? throw new InvalidOperationException("The result card has no file.");
                card.IsChecked = true;
                if (!_selectionState.IsSelected(file.Path) || MoveSelectedButton.IsEnabled)
                {
                    throw new InvalidOperationException("Diagnostic selection did not preserve the safety guard.");
                }

                _testMemorySnapshot = () => new MemorySnapshot(_memoryLimitBytes!.Value, 8L * 1024 * Mebibyte);
                await RunAutomaticSelectionAsync(_autoSelectionPreferences);
                if (!_selectionState.IsSelected(file.Path) || _duplicateGroups.Count != 1 || StatusInfoBar.Severity != InfoBarSeverity.Warning)
                {
                    throw new InvalidOperationException("Memory rejection during automatic selection did not preserve the existing marks.");
                }
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && StatusInfoBar.Title.Contains("メモリ", StringComparison.Ordinal), "pre-scan memory stop");
                if (!_resultsPublished || !_selectionState.IsSelected(file.Path) || _duplicateGroups.Count != 1 ||
                    !AutoSelectButton.IsEnabled || !File.Exists(first) || !File.Exists(second))
                {
                    throw new InvalidOperationException("Pre-scan memory rejection did not preserve existing results and files.");
                }

                var sampleCount = 0;
                _testMemorySnapshot = () => Interlocked.Increment(ref sampleCount) == 1
                    ? new MemorySnapshot(128 * Mebibyte, 8L * 1024 * Mebibyte)
                    : new MemorySnapshot(_memoryLimitBytes!.Value, 8L * 1024 * Mebibyte);
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && ScanSummaryText.Text.Contains("メモリ", StringComparison.Ordinal), "in-scan memory stop");
                if (_duplicateGroups.Count != 0 || _selectionState.GetSelectedFiles().Count != 0 ||
                    !File.Exists(first) || !File.Exists(second) || store.FindByPath(second) is null)
                {
                    throw new InvalidOperationException("In-scan memory stop did not discard partial results and preserve files and cache.");
                }

                _testMemorySnapshot = () => new MemorySnapshot(128 * Mebibyte, 8L * 1024 * Mebibyte);
                _suppressThumbnailsSetting = false;
                _similarityThresholdPercent = 84;
                var staleCachePath = Path.Combine(_selectedFolder, "stale-cache.jpg");
                store.Upsert(new AnalyzedFileRecord(staleCachePath, 1, now, "test", 1, now));
                var similarityStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _testBeforeSimilarityAnalysis = async (groups, token) =>
                {
                    if (groups.Count != 1)
                    {
                        throw new InvalidOperationException("The exact scan did not produce the expected group before similarity analysis.");
                    }
                    similarityStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                };
                StartScanButton_Click(this, null!);
                await similarityStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
                if (_resultsPublished || _duplicateGroups.Count != 0 || AutoSelectButton.IsEnabled || MoveSelectedButton.IsEnabled)
                {
                    throw new InvalidOperationException("Exact scan results became available before similarity analysis completed.");
                }
                CancelScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && ScanSummaryText.Text == "スキャンをキャンセルしました。", "cancel during similarity analysis");
                AssertNoScanResults("similarity cancellation", staleCachePath);

                _testBeforeSimilarityAnalysis = (groups, _) => groups.Count == 1
                    ? Task.FromException(new NotSupportedException("Simulated similarity failure"))
                    : Task.FromException(new InvalidOperationException("The exact scan did not complete."));
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && ScanSummaryText.Text == "スキャンを完了できませんでした。", "similarity failure");
                AssertNoScanResults("similarity failure", staleCachePath);
                if (!StatusInfoBar.Message.Contains("Simulated similarity failure", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The similarity failure was not reported.");
                }

                _testBeforeSimilarityAnalysis = null;
                _testAfterResultRender = () => _scanCancellation!.Cancel();
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && ScanSummaryText.Text == "スキャンをキャンセルしました。", "cancel after rendering");
                AssertNoScanResults("cancellation after rendering", staleCachePath);

                _testAfterResultRender = () => throw new InvalidOperationException("Simulated rendering failure");
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && ScanSummaryText.Text == "スキャンを完了できませんでした。", "failure after rendering");
                AssertNoScanResults("failure after rendering", staleCachePath);

                _testAfterResultRender = null;
                var third = Path.Combine(_selectedFolder, "third.bmp");
                File.Copy(first, third);
                StartScanButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => _scanCancellation is null && _resultsPublished && _duplicateGroups.Count == 1 &&
                    _duplicateGroups[0].Files.Count == 3 && AutoSelectButton.IsEnabled, "successful result publication");
                if (store.FindByPath(staleCachePath) is not null)
                {
                    throw new InvalidOperationException("A successful scan did not remove the stale cache record.");
                }
                DuplicateResultsScroll.StartBringIntoView();
                await WaitForCacheUiTestAsync(() => FindCacheUiTestCard() is { IsEnabled: true }, "published result card");
                var publishedCard = FindCacheUiTestCard()!;
                publishedCard.IsChecked = true;
                if (_selectionState.GetSelectedFiles().Count != 1 || !MoveSelectedButton.IsEnabled || !File.Exists(first) || !File.Exists(second) || !File.Exists(third))
                {
                    throw new InvalidOperationException("Successful scan results could not be selected safely.");
                }

                _resultsPublished = false;
                SetScanningState(false);
                AutoSelectButton_Click(this, null!);
                MoveSelectedButton_Click(this, null!);
                publishedCard.IsChecked = false;
                if (AutoSelectButton.IsEnabled || MoveSelectedButton.IsEnabled || publishedCard.IsEnabled || publishedCard.IsChecked != true ||
                    _selectionState.GetSelectedFiles().Count != 1 || FindDialog("削除候補の自動選択") is not null || FindDialog("ファイルを整理しますか？") is not null)
                {
                    throw new InvalidOperationException("Unpublished results were accepted by a selection or organization entry point.");
                }
                _resultsPublished = true;
                SetScanningState(false);
                OperationModeComboBox.SelectedIndex = 1;
                _destinationFolder = root;
                UpdateMoveButtonState();
                var selectedPath = _selectionState.GetSelectedFiles().Single().Path;
                var destinationPath = Path.Combine(root, Path.GetFileName(selectedPath));
                MoveSelectedButton_Click(this, null!);
                await WaitForCacheUiTestAsync(() => HasDialogButton("ファイルを整理しますか？", "実行"), "confirm isolated folder move");
                InvokeDialogButton(FindDialog("ファイルを整理しますか？")!, "実行");
                await WaitForCacheUiTestAsync(() => !_isBusy && _resultsPublished && File.Exists(destinationPath) &&
                    _duplicateGroups.Count == 1 && _duplicateGroups[0].Files.Count == 2, "republish remaining results after folder move");
                if (File.Exists(selectedPath) || _selectionState.GetSelectedFiles().Count != 0 || !AutoSelectButton.IsEnabled)
                {
                    throw new InvalidOperationException("The remaining group was not safely republished after organization.");
                }
                DuplicateResultsScroll.StartBringIntoView();
                await WaitForCacheUiTestAsync(() => FindCacheUiTestCard() is { IsEnabled: true, Tag: DuplicateFile item } &&
                    _duplicateGroups[0].Files.Any(candidate => string.Equals(candidate.Path, item.Path, StringComparison.OrdinalIgnoreCase)), "remaining result card");
                var remainingCard = FindCacheUiTestCard()!;
                remainingCard.IsChecked = true;
                if (_selectionState.GetSelectedFiles().Count != 1 || !MoveSelectedButton.IsEnabled)
                {
                    throw new InvalidOperationException("The remaining group could not be selected after organization.");
                }

                report = "PASS: cancelled or failed scans discard unpublished results; published results and remaining groups are safely selectable.";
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

    private static StackPanel GetOptionsPanel(ContentDialog dialog) =>
        dialog.Content is ScrollViewer { Content: StackPanel panel }
            ? panel
            : throw new InvalidOperationException("The options dialog has no scrollable content panel.");

    private static ScrollBar? FindOptionsVerticalScrollBar(ScrollViewer viewer) =>
        FindVisual<ScrollBar>(viewer, bar =>
        {
            if (bar.Orientation != Orientation.Vertical)
            {
                return false;
            }
            for (var parent = VisualTreeHelper.GetParent(bar); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is ScrollViewer owner)
                {
                    return ReferenceEquals(owner, viewer);
                }
            }
            return false;
        });

    private static void AssertOptionsInputsClearOfScrollbar(ScrollViewer viewer, StackPanel panel)
    {
        var bar = FindOptionsVerticalScrollBar(viewer)
            ?? throw new InvalidOperationException("The options vertical scrollbar was not found.");
        var scrollbarBounds = bar.TransformToVisual(viewer).TransformBounds(new Windows.Foundation.Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
        foreach (var control in panel.Children.OfType<Control>().Where(control => control is ComboBox or TextBox))
        {
            var inputBounds = control.TransformToVisual(viewer).TransformBounds(new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
            if (inputBounds.Right + 2 > scrollbarBounds.Left)
            {
                throw new InvalidOperationException($"Options input overlaps the scrollbar: {control.GetType().Name}, input right={inputBounds.Right:F2}, scrollbar left={scrollbarBounds.Left:F2}.");
            }
        }
    }

    private bool HasDialogButton(string title, string label) =>
        FindDialog(title) is ContentDialog dialog &&
        FindVisual<Button>(dialog, item => item.Content is string text && text == label) is not null;

    private ContentDialog? FindDialog(string title)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
        {
            if (popup.Child is not null && FindVisual<ContentDialog>(popup.Child, item => (string?)item.Title == title) is ContentDialog dialog)
            {
                return dialog;
            }
        }
        return null;
    }

    private static void InvokeDialogButton(ContentDialog dialog, string label)
    {
        var button = FindVisual<Button>(dialog, item => item.Content is string text && text == label)
            ?? throw new InvalidOperationException($"The dialog button was not found: {label}.");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button)
            ?? throw new InvalidOperationException("The settings save button has no automation peer.");
        var invoke = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider
            ?? throw new InvalidOperationException("The settings save button does not support invocation.");
        invoke.Invoke();
    }

    private static T? FindVisual<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        if (root is T item && predicate(item))
        {
            return item;
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(root, index), predicate);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    private static async Task SetTextAndWaitAsync(TextBox box, string text)
    {
        if (box.Text == text)
        {
            return;
        }
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnTextChanged(object sender, TextChangedEventArgs args) => changed.TrySetResult();
        box.TextChanged += OnTextChanged;
        try
        {
            box.Text = text;
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            box.TextChanged -= OnTextChanged;
        }
    }

    private sealed class FailingDeleteStore : IAnalysisResultStore
    {
        public void Initialize() => throw new NotSupportedException();
        public AnalyzedFileRecord? FindByPath(string path) => throw new NotSupportedException();
        public IReadOnlyDictionary<string, AnalyzedFileRecord> FindByPaths(IReadOnlyCollection<string> paths) => throw new NotSupportedException();
        public void Upsert(AnalyzedFileRecord record) => throw new NotSupportedException();
        public void UpsertRange(IReadOnlyCollection<AnalyzedFileRecord> records) => throw new NotSupportedException();
        public int RemoveMissingUnderRoot(string rootPath, IReadOnlyCollection<string> currentPaths, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public int DeleteAll() => throw new IOException("Simulated test failure");
    }

    private void AssertNoScanResults(string stage, string staleCachePath)
    {
        if (_resultsPublished || _duplicateGroups.Count != 0 || _similarGroups.Count != 0 || _selectionState.GetSelectedFiles().Count != 0 ||
            AutoSelectButton.IsEnabled || MoveSelectedButton.IsEnabled ||
            GroupResultsHost.ItemsSource is not IReadOnlyList<DuplicateGroup> { Count: 0 } ||
            SimilarResultsHost.ItemsSource is not IReadOnlyList<SimilarImageGroup> { Count: 0 } ||
            NoDuplicateResultsText.Visibility != Visibility.Visible || NoSimilarResultsText.Visibility != Visibility.Visible)
        {
            throw new InvalidOperationException($"Unpublished scan results remain available after {stage}.");
        }
        if (_analysisResultStore?.FindByPath(staleCachePath) is null)
        {
            throw new InvalidOperationException($"The stale cache record was removed after {stage}.");
        }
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
