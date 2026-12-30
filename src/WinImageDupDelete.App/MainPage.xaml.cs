using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Core.Configuration;
using WinImageDupDelete.Infrastructure.Analysis;
using WinImageDupDelete.Infrastructure.Organization;
using WinImageDupDelete.Infrastructure.Storage;
using WinImageDupDelete.Infrastructure.System;

namespace WinImageDupDelete.App;

public sealed partial class MainPage : Page
{
    private readonly DuplicateScanner _scanner = new();
    private readonly FileOrganizationService _organizationService = new();
    private readonly List<ToggleButton> _fileSelections = [];
    private readonly List<ScanIssue> _issues = [];
    private IReadOnlyList<DuplicateGroup> _duplicateGroups = [];
    private string? _selectedFolder;
    private string? _destinationFolder;
    private CancellationTokenSource? _scanCancellation;

    public MainPage()
    {
        InitializeComponent();

        var databasePath = LocalAppDataDatabasePath.GetDatabasePath();
        new SqliteAnalysisResultStore(databasePath).Initialize();
        DatabasePathText.Text = $"分析DB: {databasePath}";

        var installedMemoryBytes = PhysicalMemoryProvider.TryGetInstalledMemoryBytes();
        var automaticLimitBytes = MemoryLimitPolicy.GetAutomaticLimitBytes(installedMemoryBytes);
        MemoryLimitStatusText.Text = automaticLimitBytes is long limitBytes
            ? $"メモリ上限の初期値: 搭載メモリの10%（{FormatBytes(limitBytes)}）。設定可能な上限: 80%。"
            : "搭載メモリ量を取得できません。手動でメモリ上限を設定するまでスキャンは開始できません。";
    }

    private async void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await PickFolderAsync();
            if (folder is null)
            {
                return;
            }

            _selectedFolder = folder.Path;
            SelectedFolderText.Text = _selectedFolder;
            StartScanButton.IsEnabled = true;
            _duplicateGroups = [];
            _issues.Clear();
            RenderGroups();
            RenderIssues();
            ScanSummaryText.Text = string.Empty;
            UpdateMoveButtonState();
            StatusInfoBar.IsOpen = false;
        }
        catch (Exception exception)
        {
            ShowStatus("フォルダーを選択できませんでした", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async void ChooseDestinationButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await PickFolderAsync();
            if (folder is null)
            {
                return;
            }

            _destinationFolder = folder.Path;
            DestinationFolderText.Text = _destinationFolder;
            UpdateMoveButtonState();
        }
        catch (Exception exception)
        {
            ShowStatus("移動先を選択できませんでした", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async void StartScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null)
        {
            return;
        }

        _scanCancellation = new CancellationTokenSource();
        SetScanningState(true);
        _duplicateGroups = [];
        _issues.Clear();
        RenderGroups();
        RenderIssues();
        StatusInfoBar.IsOpen = false;
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        ScanSummaryText.Text = "フォルダーを列挙しています...";

        try
        {
            var progress = new Progress<DuplicateScanProgress>(UpdateProgress);
            var result = await _scanner.ScanAsync(_selectedFolder, progress, _scanCancellation.Token);
            _duplicateGroups = result.Groups;
            _issues.AddRange(result.Issues);
            ScanSummaryText.Text =
                $"画像ファイル {result.DiscoveredImageCount:N0} 件、ハッシュ計算 {result.HashedFileCount:N0} 件、" +
                $"重複グループ {result.Groups.Count:N0} 件、エラー {result.Issues.Count:N0} 件。";
            RenderGroups();
            RenderIssues();
            UpdateMoveButtonState();

            if (result.Issues.Count > 0)
            {
                ShowStatus(
                    "一部のファイルを確認できませんでした",
                    $"{result.Issues.Count:N0} 件のエラーがあります。確認できた重複候補は表示しています。詳細はエラー一覧を確認してください。",
                    InfoBarSeverity.Warning);
            }
            else if (result.Groups.Count == 0)
            {
                ShowStatus("重複は見つかりませんでした", "選択フォルダー内に完全一致する画像ファイルはありません。", InfoBarSeverity.Success);
            }
            else
            {
                ShowStatus("スキャンが完了しました", "整理するファイルの画像カードをクリックしてマークしてください。", InfoBarSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            ScanSummaryText.Text = "スキャンをキャンセルしました。";
            ShowStatus("スキャンをキャンセルしました", "ファイルの移動や削除は行っていません。", InfoBarSeverity.Informational);
        }
        catch (Exception exception)
        {
            ScanSummaryText.Text = "スキャンを完了できませんでした。";
            ShowStatus("スキャンに失敗しました", exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _scanCancellation.Dispose();
            _scanCancellation = null;
            SetScanningState(false);
            ScanProgressBar.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelScanButton_Click(object sender, RoutedEventArgs e)
    {
        _scanCancellation?.Cancel();
    }

    private void OperationModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChooseDestinationButton is null)
        {
            return;
        }

        var moveToFolder = OperationModeComboBox.SelectedIndex == 1;
        ChooseDestinationButton.IsEnabled = moveToFolder && _scanCancellation is null;
        UpdateMoveButtonState();
    }

    private async void MoveSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedFiles = _fileSelections
            .Where(toggle => toggle.IsChecked == true)
            .Select(toggle => (DuplicateFile)toggle.Tag)
            .ToArray();
        if (selectedFiles.Length == 0 || !SelectionLeavesOneFilePerGroup(selectedFiles))
        {
            ShowStatus("整理対象を確認してください", "各重複グループから少なくとも1ファイルを残してください。", InfoBarSeverity.Warning);
            return;
        }

        var moveToFolder = OperationModeComboBox.SelectedIndex == 1;
        if (moveToFolder && string.IsNullOrWhiteSpace(_destinationFolder))
        {
            ShowStatus("移動先を選択してください", "指定フォルダーへの移動を選択した場合は、移動先を選ぶ必要があります。", InfoBarSeverity.Warning);
            return;
        }

        if (moveToFolder && _selectedFolder is not null && IsSameOrChildFolder(_selectedFolder, _destinationFolder!))
        {
            ShowStatus("移動先を変更してください", "スキャン対象フォルダー内への移動はできません。別のフォルダーを選択してください。", InfoBarSeverity.Warning);
            return;
        }

        var operationName = moveToFolder ? $"'{_destinationFolder}' へ移動" : "Windowsのごみ箱へ移動";
        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "ファイルを整理しますか？",
            Content = $"選択した {selectedFiles.Length:N0} 件を{operationName}します。各ファイルの内容を再確認してから処理します。",
            PrimaryButtonText = "実行",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        SetScanningState(true);
        var movedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var operationErrors = new List<ScanIssue>();
        try
        {
            for (var index = 0; index < selectedFiles.Length; index++)
            {
                var file = selectedFiles[index];
                try
                {
                    await Task.Run(() =>
                    {
                        if (moveToFolder)
                        {
                            _organizationService.MoveToFolder(file, _destinationFolder!);
                        }
                        else
                        {
                            _organizationService.MoveToRecycleBin(file);
                        }
                    });
                    movedPaths.Add(file.Path);
                }
                catch (Exception exception)
                {
                    operationErrors.Add(new ScanIssue(file.Path, exception.Message));
                }

                ScanSummaryText.Text = $"整理処理中: {index + 1:N0} / {selectedFiles.Length:N0} 件";
            }
        }
        finally
        {
            SetScanningState(false);
        }

        _duplicateGroups = _duplicateGroups
            .Select(group => group with
            {
                Files = group.Files.Where(file => !movedPaths.Contains(file.Path)).ToArray()
            })
            .Where(group => group.Files.Count > 1)
            .ToArray();
        _issues.AddRange(operationErrors);
        RenderGroups();
        RenderIssues();
        UpdateMoveButtonState();
        ScanSummaryText.Text = $"整理成功 {movedPaths.Count:N0} 件、失敗 {operationErrors.Count:N0} 件。";

        if (operationErrors.Count == 0)
        {
            ShowStatus("整理が完了しました", $"{movedPaths.Count:N0} 件を{operationName}しました。", InfoBarSeverity.Success);
        }
        else
        {
            ShowStatus("一部のファイルを整理できませんでした", "失敗した項目と理由をエラー一覧で確認してください。", InfoBarSeverity.Warning);
        }
    }

    private async Task<Windows.Storage.StorageFolder?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var app = (App)Application.Current;
        if (app.MainWindow is null)
        {
            throw new InvalidOperationException("アプリのメインウィンドウが利用できません。");
        }

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
        return await picker.PickSingleFolderAsync();
    }

    private void UpdateProgress(DuplicateScanProgress progress)
    {
        ScanProgressBar.IsIndeterminate = progress.Total == 0;
        ScanProgressBar.Value = progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        ScanSummaryText.Text = progress.Total == 0
            ? $"{progress.Stage}: 画像ファイル {progress.DiscoveredImageCount:N0} 件を確認中..."
            : $"{progress.Stage}: {progress.Completed:N0} / {progress.Total:N0} 件（同一サイズ候補 {progress.CandidateFileCount:N0} 件）";
    }

    private void RenderGroups()
    {
        GroupResultsHost.Children.Clear();
        _fileSelections.Clear();
        DuplicateGroupsHeading.Text = $"重複候補（{_duplicateGroups.Count:N0} グループ）";

        foreach (var group in _duplicateGroups)
        {
            var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(4) };
            foreach (var file in group.Files)
            {
                cards.Children.Add(CreateFileCard(file));
            }

            var groupContent = new StackPanel { Spacing = 8 };
            groupContent.Children.Add(new TextBlock
            {
                Text = $"{group.Files.Count:N0} 件 / {FormatBytes(group.SizeBytes)} / SHA-256 {group.Sha256}",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.8
            });
            groupContent.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = cards
            });

            GroupResultsHost.Children.Add(new Border
            {
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Child = groupContent
            });
        }

        if (_duplicateGroups.Count == 0)
        {
            GroupResultsHost.Children.Add(new TextBlock { Text = "スキャン後、完全一致した画像のサムネイルがここに表示されます。" });
        }

        UpdateMoveButtonState();
    }

    private ToggleButton CreateFileCard(DuplicateFile file)
    {
        var preview = new Grid
        {
            Height = 150,
            Background = new SolidColorBrush(Colors.Transparent)
        };
        var image = new Image
        {
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var placeholder = new TextBlock
        {
            Text = "画像を読み込んでいます...",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 190
        };
        image.Loaded += async (_, _) => await LoadThumbnailAsync(file, image, placeholder);
        preview.Children.Add(image);
        preview.Children.Add(placeholder);

        var fileName = new TextBlock
        {
            Text = Path.GetFileName(file.Path),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 42
        };
        var filePath = new TextBlock
        {
            Text = file.Path,
            FontSize = 12,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 38
        };
        var selectionLabel = new TextBlock
        {
            Text = "クリックして整理対象にする",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };

        var cardContent = new StackPanel { Spacing = 6 };
        cardContent.Children.Add(preview);
        cardContent.Children.Add(fileName);
        cardContent.Children.Add(filePath);
        cardContent.Children.Add(new TextBlock { Text = FormatBytes(file.SizeBytes), Opacity = 0.75 });
        cardContent.Children.Add(selectionLabel);
        ToolTipService.SetToolTip(filePath, file.Path);
        var cardBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Child = cardContent
        };

        var toggle = new ToggleButton
        {
            Content = cardBorder,
            Tag = file,
            Width = 240,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        toggle.Checked += (_, _) => SetCardMarkedState(toggle, cardBorder, selectionLabel, true);
        toggle.Unchecked += (_, _) => SetCardMarkedState(toggle, cardBorder, selectionLabel, false);
        toggle.Checked += FileSelection_Changed;
        toggle.Unchecked += FileSelection_Changed;
        _fileSelections.Add(toggle);
        return toggle;
    }

    private async Task LoadThumbnailAsync(DuplicateFile file, Image image, TextBlock placeholder)
    {
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(file.Path);
            using var stream = await storageFile.OpenReadAsync();
            var bitmap = new BitmapImage { DecodePixelWidth = 320 };
            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception)
        {
            placeholder.Text = $"プレビューを表示できません\n{exception.Message}";
        }
    }

    private static void SetCardMarkedState(ToggleButton toggle, Border border, TextBlock label, bool isMarked)
    {
        border.BorderBrush = isMarked
            ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
            : new SolidColorBrush(Colors.Transparent);
        label.Text = isMarked ? "整理対象にマーク済み" : "クリックして整理対象にする";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            toggle,
            isMarked ? "整理対象にマーク済み" : "整理対象ではありません");
    }

    private void FileSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: DuplicateFile selectedFile } toggle)
        {
            return;
        }

        if (toggle.IsChecked == true)
        {
            var group = _duplicateGroups.FirstOrDefault(candidate => candidate.Files.Any(file => file.Path == selectedFile.Path));
            if (group is not null)
            {
                var markedInGroup = _fileSelections.Count(card =>
                    card.IsChecked == true && group.Files.Any(file => file.Path == ((DuplicateFile)card.Tag).Path));
                if (!DuplicateSelectionPolicy.LeavesAtLeastOneFile(group.Files.Count, markedInGroup))
                {
                    toggle.IsChecked = false;
                    ShowStatus("最後の1ファイルは残してください", "各重複グループから少なくとも1ファイルを残す必要があります。", InfoBarSeverity.Warning);
                }
            }
        }

        UpdateMoveButtonState();
    }

    private void UpdateMoveButtonState()
    {
        if (MoveSelectedButton is null)
        {
            return;
        }

        var selectedFiles = _fileSelections
            .Where(toggle => toggle.IsChecked == true)
            .Select(toggle => (DuplicateFile)toggle.Tag)
            .ToArray();
        MarkedFilesSummaryText.Text = selectedFiles.Length == 0
            ? "整理対象はありません。画像カードをクリックして対象をマークしてください。"
            : $"整理対象: {selectedFiles.Length:N0} 件（各グループに残すファイルがあることを確認してください）";
        var targetSelected = OperationModeComboBox.SelectedIndex != 1 || !string.IsNullOrWhiteSpace(_destinationFolder);
        MoveSelectedButton.IsEnabled = _scanCancellation is null &&
            selectedFiles.Length > 0 &&
            targetSelected &&
            SelectionLeavesOneFilePerGroup(selectedFiles);
    }

    private bool SelectionLeavesOneFilePerGroup(IReadOnlyCollection<DuplicateFile> selectedFiles)
    {
        var selectedPaths = selectedFiles.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _duplicateGroups.All(group =>
        {
            var markedCount = group.Files.Count(file => selectedPaths.Contains(file.Path));
            return DuplicateSelectionPolicy.LeavesAtLeastOneFile(group.Files.Count, markedCount);
        });
    }

    private void RenderIssues()
    {
        IssuesList.Items.Clear();
        foreach (var issue in _issues)
        {
            IssuesList.Items.Add(new TextBlock
            {
                Text = $"{issue.Path}: {issue.Message}",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            });
        }

        IssuesExpander.Header = $"スキャン・整理時のエラー（{_issues.Count:N0} 件）";
    }

    private void SetScanningState(bool isScanning)
    {
        ChooseFolderButton.IsEnabled = !isScanning;
        StartScanButton.IsEnabled = !isScanning && _selectedFolder is not null;
        CancelScanButton.IsEnabled = isScanning && _scanCancellation is not null;
        OperationModeComboBox.IsEnabled = !isScanning;
        ChooseDestinationButton.IsEnabled = !isScanning && OperationModeComboBox.SelectedIndex == 1;
        foreach (var toggle in _fileSelections)
        {
            toggle.IsEnabled = !isScanning;
        }

        if (isScanning)
        {
            MoveSelectedButton.IsEnabled = false;
        }
        else
        {
            UpdateMoveButtonState();
        }
    }

    private void ShowStatus(string title, string message, InfoBarSeverity severity)
    {
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.Severity = severity;
        StatusInfoBar.IsOpen = true;
    }

    private static bool IsSameOrChildFolder(string parentFolder, string candidateFolder)
    {
        var relativePath = Path.GetRelativePath(Path.GetFullPath(parentFolder), Path.GetFullPath(candidateFolder));
        return relativePath == "." ||
               (!Path.IsPathRooted(relativePath) &&
                relativePath != ".." &&
                !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.##} {units[unit]}";
    }
}
