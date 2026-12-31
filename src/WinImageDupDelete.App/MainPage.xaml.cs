using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ILGPU.Runtime.Cuda;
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
    private const int DefaultSimilarityThresholdPercent = 84;
    private const int MinimumSimilarityThresholdPercent = 1;
    private const int MaximumSimilarityThresholdPercent = 100;
    private readonly DuplicateScanner _scanner = new();
    private readonly SimilarImageScanner _similarImageScanner = new();
    private readonly FileOrganizationService _organizationService = new();
    private readonly List<ToggleButton> _fileSelections = [];
    private readonly List<SelectionGroup> _selectionGroups = [];
    private readonly List<ScanIssue> _issues = [];
    private IReadOnlyList<DuplicateGroup> _duplicateGroups = [];
    private IReadOnlyList<SimilarImageGroup> _similarGroups = [];
    private int _similarityThresholdPercent = DefaultSimilarityThresholdPercent;
    private bool _useCudaWhenAvailable = true;
    private bool _enableCpuOrbCropSearch;
    private bool _enableCpuSsimComparison;
    private string? _selectedFolder;
    private string? _destinationFolder;
    private CancellationTokenSource? _scanCancellation;

    public MainPage()
    {
        InitializeComponent();

        var localSettings = ApplicationData.Current.LocalSettings.Values;
        if (localSettings["SimilarityThresholdPercent"] is int savedThresholdPercent &&
            savedThresholdPercent is >= MinimumSimilarityThresholdPercent and <= MaximumSimilarityThresholdPercent)
        {
            _similarityThresholdPercent = savedThresholdPercent;
        }
        else if (localSettings["SimilarityThreshold"] is int legacyHammingDistance && legacyHammingDistance is >= 1 and <= 24)
        {
            _similarityThresholdPercent = SimilarityThresholdPolicy.GetSimilarityPercent(legacyHammingDistance);
        }

        if (localSettings["UseCudaWhenAvailable"] is bool useCudaWhenAvailable)
        {
            _useCudaWhenAvailable = useCudaWhenAvailable;
        }

        _enableCpuOrbCropSearch = localSettings["CpuOrbCropSearchEnabled"] as bool? ?? false;
        _enableCpuSsimComparison = localSettings["CpuSsimComparisonEnabled"] as bool? ?? false;

        UpdateSimilaritySettingsButton();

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
            _similarGroups = [];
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

    private async void SimilaritySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var thresholdValue = new TextBlock
        {
            Text = $"最低類似度: {_similarityThresholdPercent}%",
            Margin = new Thickness(0, 0, 0, 4)
        };
        var thresholdSlider = new Slider
        {
            Minimum = MinimumSimilarityThresholdPercent,
            Maximum = MaximumSimilarityThresholdPercent,
            StepFrequency = 1,
            Value = _similarityThresholdPercent,
            Width = 360
        };
        thresholdSlider.ValueChanged += (_, args) =>
        {
            thresholdValue.Text = $"最低類似度: {(int)Math.Round(args.NewValue)}%（100%はpHash一致）";
        };

        var cudaToggle = new ToggleSwitch
        {
            Header = "CUDAが利用可能な場合に優先する",
            IsOn = _useCudaWhenAvailable
        };
        var cpuOptions = new StackPanel { Spacing = 8, Visibility = _useCudaWhenAvailable ? Visibility.Collapsed : Visibility.Visible };
        var orbToggle = new ToggleSwitch
        {
            Header = "CPU: ORB / Visual Vocabularyでトリミング候補を検索（RANSAC検証）",
            IsOn = _enableCpuOrbCropSearch
        };
        var ssimToggle = new ToggleSwitch
        {
            Header = "CPU: pHash候補をSSIMで詳細比較",
            IsOn = _enableCpuSsimComparison
        };
        cpuOptions.Children.Add(new TextBlock { Text = "CPUモードの追加分析", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        cpuOptions.Children.Add(orbToggle);
        cpuOptions.Children.Add(ssimToggle);
        cudaToggle.Toggled += (_, _) =>
        {
            cpuOptions.Visibility = cudaToggle.IsOn ? Visibility.Collapsed : Visibility.Visible;
        };
        var cudaStatus = new TextBlock
        {
            Text = "CUDAを無効にした場合やGPUを利用できない場合、しきい値が100%未満ならCPUでpHash類似度を計算します。100%ではpHash類似度計算を省略し、完全一致のみを扱います。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "類似度のしきい値（%）", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(thresholdValue);
        content.Children.Add(thresholdSlider);
        content.Children.Add(new TextBlock
        {
            Text = "100%はpHash（知覚ハッシュ）が一致する画像です。ファイル内容の完全一致とは異なります。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
        content.Children.Add(new TextBlock { Text = "CUDA", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(cudaToggle);
        content.Children.Add(cudaStatus);
        content.Children.Add(cpuOptions);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "類似画像設定",
            Content = content,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _similarityThresholdPercent = (int)Math.Round(thresholdSlider.Value);
        _useCudaWhenAvailable = cudaToggle.IsOn;
        _enableCpuOrbCropSearch = orbToggle.IsOn;
        _enableCpuSsimComparison = ssimToggle.IsOn;
        var settings = ApplicationData.Current.LocalSettings.Values;
        settings["SimilarityThresholdPercent"] = _similarityThresholdPercent;
        settings["UseCudaWhenAvailable"] = _useCudaWhenAvailable;
        settings["CpuOrbCropSearchEnabled"] = _enableCpuOrbCropSearch;
        settings["CpuSsimComparisonEnabled"] = _enableCpuSsimComparison;
        UpdateSimilaritySettingsButton();
    }

    private async void StartScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedFolder is null)
        {
            return;
        }

        _scanCancellation = new CancellationTokenSource();
        CudaPerceptualHashComputer? cudaComputer = null;
        string? cudaUnavailableReason = null;
        SetScanningState(true);
        _duplicateGroups = [];
        _similarGroups = [];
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

            SimilarImageScanResult? similarityResult = null;
            IPerceptualHashComputer? hashComputer = null;
            string? similarityBackendName = null;
            if (_useCudaWhenAvailable)
            {
                var cudaInitialization = await Task.Run(() =>
                {
                    var available = CudaPerceptualHashComputer.TryCreate(out var computer, out var reason);
                    return (Available: available, Computer: computer, Reason: reason);
                }, _scanCancellation.Token);
                cudaComputer = cudaInitialization.Computer;
                cudaUnavailableReason = cudaInitialization.Reason;
                if (cudaInitialization.Available)
                {
                    hashComputer = cudaComputer;
                }
            }

            if (hashComputer is null && SimilarityThresholdPolicy.ShouldRunCpuFallback(_similarityThresholdPercent))
            {
                hashComputer = new CpuPerceptualHashComputer();
            }

            var similarityProgress = new Progress<SimilarImageScanProgress>(UpdateSimilarityProgress);
            if (hashComputer is not null)
            {
                similarityBackendName = hashComputer.BackendName;
                try
                {
                    similarityResult = await _similarImageScanner.ScanAsync(
                        result.ImagePaths,
                        _similarityThresholdPercent,
                        ImagePixelDecoder.Decode32By32RgbaAsync,
                        similarityProgress,
                        _scanCancellation.Token,
                        hashComputer);
                }
                catch (Exception exception) when (
                    hashComputer is CudaPerceptualHashComputer &&
                    exception is CudaException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    cudaUnavailableReason = exception.Message;
                    cudaComputer.Dispose();
                    cudaComputer = null;
                    if (SimilarityThresholdPolicy.ShouldRunCpuFallback(_similarityThresholdPercent))
                    {
                        hashComputer = new CpuPerceptualHashComputer();
                        similarityBackendName = hashComputer.BackendName;
                        similarityResult = await _similarImageScanner.ScanAsync(
                            result.ImagePaths,
                            _similarityThresholdPercent,
                            ImagePixelDecoder.Decode32By32RgbaAsync,
                            similarityProgress,
                            _scanCancellation.Token,
                            hashComputer);
                    }
                }
            }

            if (similarityResult is not null)
            {
                var isCpuMode = hashComputer is CpuPerceptualHashComputer;
                var allowOptionalCpuAnalysis = isCpuMode &&
                    _similarityThresholdPercent < MaximumSimilarityThresholdPercent;
                var advancedAnalyzer = new CpuAdvancedSimilarityAnalyzer();
                var advancedResult = await advancedAnalyzer.AnalyzeAsync(
                    similarityResult.AnalyzedImages,
                    similarityResult.Groups,
                    _similarityThresholdPercent,
                    new CpuAdvancedSimilarityOptions(
                        allowOptionalCpuAnalysis && _enableCpuOrbCropSearch,
                        allowOptionalCpuAnalysis && _enableCpuSsimComparison),
                    _scanCancellation.Token,
                    similarityProgress);
                similarityResult = similarityResult with { Groups = advancedResult.Groups };
                _issues.AddRange(advancedResult.Issues);
            }

            _similarGroups = similarityResult?.Groups ?? [];
            _issues.AddRange(result.Issues);
            if (similarityResult is not null)
            {
                _issues.AddRange(similarityResult.Issues);
            }

            var similaritySummary = similarityResult is null
                ? $"類似解析未実行（最低類似度100%、{(_useCudaWhenAvailable ? "CUDA利用不可" : "CUDA無効")}）"
                : $"類似候補グループ {similarityResult.Groups.Count:N0} 件 / {similarityBackendName}";
            ScanSummaryText.Text =
                $"画像ファイル {result.DiscoveredImageCount:N0} 件、完全一致グループ {result.Groups.Count:N0} 件、" +
                $"{similaritySummary}、エラー {_issues.Count:N0} 件。";
            RenderGroups();
            RenderIssues();
            UpdateMoveButtonState();

            if (_issues.Count > 0)
            {
                ShowStatus(
                    "一部のファイルを確認できませんでした",
                    $"{_issues.Count:N0} 件のエラーがあります。確認できた候補は表示しています。詳細はエラー一覧を確認してください。",
                    InfoBarSeverity.Warning);
            }
            else if (similarityResult is null)
            {
                var reason = _useCudaWhenAvailable
                    ? $"CUDAを初期化できませんでした: {cudaUnavailableReason ?? "CUDAが利用できません。"}"
                    : "CUDA設定が無効です。";
                ShowStatus(
                    result.Groups.Count == 0 ? "完全一致は見つかりませんでした" : "完全一致スキャンが完了しました",
                    $"最低類似度が100%のためCPU類似度計算は省略しました。{reason} pHash類似候補は表示していません。",
                    InfoBarSeverity.Informational);
            }
            else if (result.Groups.Count == 0 && similarityResult.Groups.Count == 0)
            {
                ShowStatus("重複候補は見つかりませんでした", "選択フォルダー内に完全一致または設定したしきい値以内の類似候補はありません。", InfoBarSeverity.Success);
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
            try
            {
                cudaComputer?.Dispose();
            }
            catch (CudaException exception)
            {
                ShowStatus("CUDAリソースを解放できませんでした", exception.Message, InfoBarSeverity.Warning);
            }
            finally
            {
                _scanCancellation.Dispose();
                _scanCancellation = null;
                SetScanningState(false);
                ScanProgressBar.Visibility = Visibility.Collapsed;
            }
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
        _similarGroups = _similarGroups
            .Select(group => group with
            {
                Files = group.Files.Where(match => !movedPaths.Contains(match.File.Path)).ToArray()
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

    private void UpdateSimilarityProgress(SimilarImageScanProgress progress)
    {
        ScanProgressBar.IsIndeterminate = progress.Total == 0;
        ScanProgressBar.Value = progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        ScanSummaryText.Text = progress.Total == 0
            ? $"{progress.Stage}..."
            : $"{progress.Stage}: {progress.Completed:N0} / {progress.Total:N0} 件";
    }

    private void RenderGroups()
    {
        GroupResultsHost.Children.Clear();
        SimilarResultsHost.Children.Clear();
        _fileSelections.Clear();
        _selectionGroups.Clear();
        DuplicateGroupsHeading.Text = $"完全一致（{_duplicateGroups.Count:N0} グループ）";
        SimilarGroupsHeading.Text = $"類似画像候補（{_similarGroups.Count:N0} グループ、最低類似度 {_similarityThresholdPercent}%）";

        foreach (var group in _duplicateGroups)
        {
            AddSelectionGroup(
                GroupResultsHost,
                group.Files,
                $"{group.Files.Count:N0} 件 / {FormatBytes(group.SizeBytes)} / SHA-256 {group.Sha256}",
                null);
        }

        foreach (var group in _similarGroups)
        {
            var averageSimilarity = group.Files.Average(match => match.BestSimilarityPercent);
            AddSelectionGroup(
                SimilarResultsHost,
                group.Files.Select(match => match.File).ToArray(),
                $"{group.Files.Count:N0} 件 / 最良類似度の平均 {averageSimilarity:0}%（候補間の連結グループ。全ペアがしきい値内とは限りません）",
                group.Files.ToDictionary(match => match.File.Path, match => $"類似度目安 {match.BestSimilarityPercent}%", StringComparer.OrdinalIgnoreCase));
        }

        if (_duplicateGroups.Count == 0)
        {
            GroupResultsHost.Children.Add(new TextBlock { Text = "完全一致した画像はありません。" });
        }

        if (_similarGroups.Count == 0)
        {
            SimilarResultsHost.Children.Add(new TextBlock { Text = "設定したしきい値以内の類似候補はありません。" });
        }

        UpdateMoveButtonState();
    }

    private void AddSelectionGroup(
        Panel host,
        IReadOnlyList<DuplicateFile> files,
        string description,
        IReadOnlyDictionary<string, string>? fileDetails)
    {
        _selectionGroups.Add(new SelectionGroup(files));
        var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(4) };
        foreach (var file in files)
        {
            var detail = fileDetails is not null && fileDetails.TryGetValue(file.Path, out var value)
                ? value
                : null;
            cards.Children.Add(CreateFileCard(file, detail));
        }

        var groupContent = new StackPanel { Spacing = 8 };
        groupContent.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        groupContent.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = cards
        });
        host.Children.Add(new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = groupContent
        });
    }

    private ToggleButton CreateFileCard(DuplicateFile file, string? detail)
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
        if (detail is not null)
        {
            cardContent.Children.Add(new TextBlock { Text = detail, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        }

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
            var wouldEmptyAGroup = _selectionGroups.Any(group =>
            {
                if (!group.Paths.Contains(selectedFile.Path, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }

                var selectedPaths = _fileSelections
                    .Where(card => card.IsChecked == true)
                    .Select(card => ((DuplicateFile)card.Tag).Path)
                    .Append(selectedFile.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var selectedCount = group.Paths.Count(selectedPaths.Contains);
                return !DuplicateSelectionPolicy.LeavesAtLeastOneFile(group.Paths.Count, selectedCount);
            });
            if (wouldEmptyAGroup)
            {
                toggle.IsChecked = false;
                ShowStatus("最後の1ファイルは残してください", "各完全一致・類似候補グループから少なくとも1ファイルを残す必要があります。", InfoBarSeverity.Warning);
                return;
            }

            foreach (var duplicateToggle in _fileSelections.Where(card =>
                         string.Equals(((DuplicateFile)card.Tag).Path, selectedFile.Path, StringComparison.OrdinalIgnoreCase)))
            {
                if (!ReferenceEquals(duplicateToggle, toggle))
                {
                    duplicateToggle.IsChecked = true;
                }
            }
        }
        else
        {
            foreach (var duplicateToggle in _fileSelections.Where(card =>
                         !ReferenceEquals(card, toggle) &&
                         string.Equals(((DuplicateFile)card.Tag).Path, selectedFile.Path, StringComparison.OrdinalIgnoreCase)))
            {
                duplicateToggle.IsChecked = false;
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
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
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
        return _selectionGroups.All(group =>
        {
            var markedCount = group.Paths.Count(selectedPaths.Contains);
            return DuplicateSelectionPolicy.LeavesAtLeastOneFile(group.Paths.Count, markedCount);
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
        SimilaritySettingsButton.IsEnabled = !isScanning;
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

    private void UpdateSimilaritySettingsButton()
    {
        SimilaritySettingsButton.Content = $"類似画像設定...（最低 {_similarityThresholdPercent}%）";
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

    private sealed record SelectionGroup(IReadOnlyList<string> Paths)
    {
        public SelectionGroup(IReadOnlyList<DuplicateFile> files)
            : this(files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
        {
        }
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
