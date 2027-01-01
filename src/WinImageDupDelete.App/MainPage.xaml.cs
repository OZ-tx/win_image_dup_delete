using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Data.Sqlite;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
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
    private const string BackupOptionsKey = "AnalysisBackupOptions";
    private const string BackupLastSuccessKey = "AnalysisBackupLastSuccessUtcTicks";
    private const string MemoryOptionsKey = "AnalysisMemoryOptions";
    private const long Mebibyte = 1024L * 1024;
    private const string AutoSelectionPreferencesKey = "AutoSelectionPreferences";
    private static readonly (string Label, AutoSelectionPreference Preference)[] AutoSelectionChoices =
    [
        ("解像度が高い画像", new(AutoSelectionCriterion.Resolution, true)),
        ("解像度が低い画像", new(AutoSelectionCriterion.Resolution, false)),
        ("ファイルサイズが大きい画像", new(AutoSelectionCriterion.FileSize, true)),
        ("ファイルサイズが小さい画像", new(AutoSelectionCriterion.FileSize, false)),
        ("更新日時が新しい画像", new(AutoSelectionCriterion.LastModified, true)),
        ("更新日時が古い画像", new(AutoSelectionCriterion.LastModified, false)),
        ("フォルダー階層が浅い画像", new(AutoSelectionCriterion.FolderDepth, false)),
        ("フォルダー階層が深い画像", new(AutoSelectionCriterion.FolderDepth, true))
    ];
    private readonly DuplicateScanner _scanner = new();
    private readonly SimilarImageScanner _similarImageScanner = new();
    private readonly FileOrganizationService _organizationService = new();
    private readonly SqliteAnalysisBackupService _backupService;
    private readonly string _analysisDatabasePath;
    private readonly DispatcherQueueTimer _backupTimer;
    private IAnalysisResultStore? _analysisResultStore;
    private string? _analysisCacheWarning;
    private readonly List<ToggleButton> _fileSelections = [];
    private readonly Dictionary<ToggleButton, ThumbnailLoad> _thumbnailLoads = [];
    private readonly SemaphoreSlim _thumbnailGate = new(4, 4);
    private readonly List<ScanIssue> _issues = [];
    private IReadOnlyList<DuplicateGroup> _duplicateGroups = [];
    private IReadOnlyList<SimilarImageGroup> _similarGroups = [];
    private DuplicateSelectionState _selectionState = new([], []);
    private bool _resultsPublished;
    private AutoSelectionPreference[] _autoSelectionPreferences = AutoSelectionPreferences.Default();
    private bool _invalidAutoSelectionPreferences;
#if CACHE_UI_TEST
    private object? _testAutoSelectionPreferences;
#endif
    private bool _updatingSelection;
    private int _similarityThresholdPercent = DefaultSimilarityThresholdPercent;
    private bool _useCudaWhenAvailable = true;
    private bool _enableCpuOrbCropSearch;
    private bool _enableCpuSsimComparison;
    private string? _selectedFolder;
    private string? _destinationFolder;
    private CancellationTokenSource? _scanCancellation;
    private readonly Dictionary<string, double> _groupScrollOffsets = new(StringComparer.Ordinal);
    private long _resultGeneration;
    private bool _isBusy;
    private bool _dialogOpen;
    private bool _backupEnabled;
    private bool _backupInProgress;
    private int _backupIntervalDays = AnalysisBackupPolicy.DefaultIntervalDays;
    private DateTimeOffset? _lastSuccessfulBackupUtc;
    private DateTimeOffset? _lastBackupFailureUtc;
    private bool _invalidBackupLastSuccess;
    private long? _installedMemoryBytes;
    private long? _memoryLimitBytes;
    private bool _memoryUsePercentage = true;
    private long _memorySettingValue = MemoryLimitPolicy.DefaultPercentage;
#if CACHE_UI_TEST
    private object? _testMemoryOptions;
    private object? _testBackupOptions;
    private Func<MemorySnapshot>? _testMemorySnapshot;
    private Func<IReadOnlyList<DuplicateGroup>, CancellationToken, Task>? _testBeforeSimilarityAnalysis;
    private Action? _testAfterResultRender;
#endif
#if DEBUG
    private string? _lastDisplayedSimilarityStage;
    private bool _suppressThumbnailsSetting;
#endif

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

#if CACHE_UI_TEST
        var cacheUiTestRoot = CacheUiTestGuard.GetRoot(Environment.GetCommandLineArgs(), Path.GetTempPath());
        var databasePath = Path.Combine(cacheUiTestRoot, "analysis.db");
#else
        var databasePath = LocalAppDataDatabasePath.GetDatabasePath();
#endif
        _analysisDatabasePath = databasePath;
        var analysisResultStore = new SqliteAnalysisResultStore(databasePath);
        _backupService = new SqliteAnalysisBackupService(databasePath);
        try
        {
            analysisResultStore.Initialize();
            _analysisResultStore = analysisResultStore;
        }
        catch (Exception exception) when (IsAnalysisCacheException(exception))
        {
            _analysisCacheWarning = exception.Message;
            ShowStatus("分析DBを利用できません", $"キャッシュを無効にして続行します。{exception.Message}", InfoBarSeverity.Warning);
        }

#if !CACHE_UI_TEST
        LoadBackupSettings();
#endif
        _backupTimer = DispatcherQueue.CreateTimer();
        _backupTimer.Interval = TimeSpan.FromMinutes(1);
        _backupTimer.Tick += BackupTimer_Tick;
        Loaded += MainPage_Loaded;
        Unloaded += MainPage_Unloaded;

        _installedMemoryBytes = PhysicalMemoryProvider.TryGetInstalledMemoryBytes();
        LoadMemoryOptions();
        LoadAutoSelectionPreferences();
#if CACHE_UI_TEST
        AttachCacheUiTest(cacheUiTestRoot);
#endif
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
            if (_isBusy)
            {
                ShowStatus("処理中です", "現在の処理が完了してからフォルダーを選択してください。", InfoBarSeverity.Warning);
                return;
            }

            _selectedFolder = folder.Path;
            SelectedFolderText.Text = _selectedFolder;
            UpdateStartScanButton();
            ClearScanResults();
            _issues.Clear();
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
            if (_isBusy)
            {
                ShowStatus("処理中です", "現在の処理が完了してから移動先を選択してください。", InfoBarSeverity.Warning);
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

    private void LoadBackupSettings()
    {
        var settings = ApplicationData.Current.LocalSettings.Values;
        var warnings = new List<string>();
        if (settings.TryGetValue(BackupOptionsKey, out var savedOptions))
        {
            if (savedOptions is ApplicationDataCompositeValue options &&
                options.TryGetValue("Enabled", out var enabledValue) && enabledValue is bool enabled &&
                options.TryGetValue("IntervalDays", out var intervalValue) && intervalValue is int interval &&
                interval is >= AnalysisBackupPolicy.MinimumIntervalDays and <= AnalysisBackupPolicy.MaximumIntervalDays)
            {
                _backupEnabled = enabled;
                _backupIntervalDays = interval;
            }
            else
            {
                warnings.Add("バックアップ設定が不正なため自動バックアップを無効にしました。オプションで再設定してください。");
            }
        }

        if (settings.TryGetValue(BackupLastSuccessKey, out var savedLastSuccess))
        {
            if (savedLastSuccess is long ticks && ticks >= DateTimeOffset.MinValue.Ticks && ticks <= DateTimeOffset.MaxValue.Ticks)
            {
                _lastSuccessfulBackupUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            }
            else
            {
                _backupEnabled = false;
                _invalidBackupLastSuccess = true;
                warnings.Add("前回のバックアップ日時が不正なため自動バックアップを無効にしました。再設定すると新しいバックアップを作成します。");
            }
        }

        if (warnings.Count > 0)
        {
            if (_analysisCacheWarning is not null)
            {
                warnings.Add($"分析DBを利用できません: {_analysisCacheWarning}");
            }
            ShowStatus("バックアップ設定を確認してください", string.Join(" ", warnings), InfoBarSeverity.Warning);
        }
    }

    private async void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        _backupTimer.Start();
        await TryRunScheduledBackupAsync();
    }

    private void MainPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _backupTimer.Stop();
    }

    private async void BackupTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        await TryRunScheduledBackupAsync();
    }

    private async Task TryRunScheduledBackupAsync()
    {
        if (!_backupEnabled || _isBusy || _dialogOpen || _backupInProgress)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!AnalysisBackupPolicy.IsDue(true, _backupIntervalDays, _lastSuccessfulBackupUtc, now) ||
            (_lastBackupFailureUtc is DateTimeOffset failedAt && now >= failedAt && now - failedAt < TimeSpan.FromHours(1)))
        {
            return;
        }

        if (_analysisResultStore is null)
        {
            _lastBackupFailureUtc = now;
            ShowStatus("分析DBをバックアップできません", "分析DBが利用できないため、バックアップを延期しました。", InfoBarSeverity.Warning);
            return;
        }

        _backupInProgress = true;
        SetScanningState(true);
        ShowStatus("分析DBをバックアップ中", "完了するまでスキャンと整理をお待ちください。", InfoBarSeverity.Informational);
        string? backupPath = null;
        try
        {
            backupPath = await Task.Run(() => _backupService.CreateBackup(now));
            var completedAt = DateTimeOffset.UtcNow;
            ApplicationData.Current.LocalSettings.Values[BackupLastSuccessKey] = completedAt.UtcDateTime.Ticks;
            _lastSuccessfulBackupUtc = completedAt;
            _lastBackupFailureUtc = null;
            ShowStatus("分析DBをバックアップしました", $"保存先: {backupPath}", InfoBarSeverity.Success);
        }
        catch (Exception exception) when (IsAnalysisCacheException(exception) || exception is COMException or SecurityException)
        {
            _lastBackupFailureUtc = DateTimeOffset.UtcNow;
            var message = backupPath is null
                ? exception.Message
                : $"バックアップは {backupPath} に作成されましたが、日時を保存できませんでした: {exception.Message}";
            ShowStatus("分析DBをバックアップできませんでした", message, InfoBarSeverity.Warning);
        }
        finally
        {
            _backupInProgress = false;
            SetScanningState(false);
        }
    }

    private async Task<ContentDialogResult> ShowTrackedDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen)
        {
            throw new InvalidOperationException("別のダイアログが開いています。");
        }

        _dialogOpen = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<(string Title, string Message, InfoBarSeverity Severity)?> ClearAnalysisCacheAsync()
    {
        if (_isBusy)
        {
            return ("処理中です", "現在の処理が完了してからキャッシュを消去してください。", InfoBarSeverity.Warning);
        }
        if (_analysisResultStore is null)
        {
            return ("分析DBを利用できません", _analysisCacheWarning ?? "キャッシュを消去できません。", InfoBarSeverity.Warning);
        }

        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "分析キャッシュを消去しますか？",
            Content = "現在の分析DBからSHA-256とpHashをすべて削除します。バックアップファイルは削除されません。次回スキャンでは再分析します。",
            PrimaryButtonText = "消去",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowTrackedDialogAsync(confirmation) != ContentDialogResult.Primary)
        {
            return null;
        }
        if (_isBusy)
        {
            return ("処理中です", "現在の処理が完了してからキャッシュを消去してください。", InfoBarSeverity.Warning);
        }
        if (_analysisResultStore is not { } store)
        {
            return ("分析DBを利用できません", _analysisCacheWarning ?? "キャッシュを消去できません。", InfoBarSeverity.Warning);
        }

        SetScanningState(true);
        try
        {
            var removedCount = await Task.Run(store.DeleteAll);
            _analysisCacheWarning = null;
            return ("分析キャッシュを消去しました", $"{removedCount:N0} 件の記録を削除しました。", InfoBarSeverity.Success);
        }
        catch (Exception exception) when (IsAnalysisCacheException(exception))
        {
            DisableAnalysisCache(exception);
            return ("分析DBを利用できません", $"キャッシュを無効にしました。{exception.Message}", InfoBarSeverity.Warning);
        }
        finally
        {
            SetScanningState(false);
        }
    }

    private void LoadMemoryOptions()
    {
#if CACHE_UI_TEST
        var stored = _testMemoryOptions;
#else
        ApplicationData.Current.LocalSettings.Values.TryGetValue(MemoryOptionsKey, out var stored);
#endif
        string? error = null;
        if (stored is null && _installedMemoryBytes is null)
        {
            _memoryUsePercentage = false;
            _memorySettingValue = 0;
        }
        else if (stored is not null)
        {
            if (stored is ApplicationDataCompositeValue options &&
                options.TryGetValue("Mode", out var mode) && mode is string modeName &&
                options.TryGetValue("Value", out var rawValue) && rawValue is long savedValue &&
                (modeName == "Percent" || modeName == "MiB"))
            {
                _memoryUsePercentage = modeName == "Percent";
                _memorySettingValue = savedValue;
            }
            else
            {
                error = "保存されたメモリ設定が不正です。オプションで再設定してください。";
            }
        }

        if (error is null && TryCalculateMemoryLimit(_memoryUsePercentage, _memorySettingValue, out var limit, out error))
        {
            _memoryLimitBytes = limit;
        }
        else
        {
            _memoryLimitBytes = null;
            var previousMessage = StatusInfoBar.IsOpen ? $"{StatusInfoBar.Message} " : string.Empty;
            ShowStatus("メモリ設定を確認してください", $"{previousMessage}{error} スキャンするにはオプションで設定してください。", InfoBarSeverity.Warning);
        }
    }

    private bool TryCalculateMemoryLimit(bool usePercentage, long value, out long limit, out string? error)
    {
        limit = 0;
        error = null;
        try
        {
            if (usePercentage)
            {
                if (_installedMemoryBytes is null)
                {
                    error = "搭載メモリを取得できないため、MiB単位で手動設定してください。";
                    return false;
                }
                if (value is < 1 or > MemoryLimitPolicy.MaximumPercentage)
                {
                    error = $"割合は1～{MemoryLimitPolicy.MaximumPercentage}%で指定してください。";
                    return false;
                }
                limit = MemoryLimitPolicy.GetAutomaticLimitBytes(_installedMemoryBytes, (int)value)!.Value;
            }
            else
            {
                if (value <= 0 || value > long.MaxValue / Mebibyte)
                {
                    error = "手動上限は正のMiB単位の整数で指定してください。";
                    return false;
                }
                limit = MemoryLimitPolicy.ValidateManualLimitBytes(value * Mebibyte, _installedMemoryBytes);
            }
            if (limit <= 0)
            {
                error = "メモリ上限を計算できません。";
                return false;
            }
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            error = "手動上限は搭載メモリの1～80%に収めてください。";
            return false;
        }
    }

    private string GetMemoryStatus()
    {
        return _memoryLimitBytes is long limit
            ? $"分析時のメモリ目標: {FormatBytes(limit)}（{(_memoryUsePercentage ? $"搭載量の{_memorySettingValue}%" : $"手動 {_memorySettingValue:N0} MiB")}）。プロセス全体の専有メモリを監視します。"
            : "メモリ上限が未設定または不正です。オプションで設定するまでスキャンできません。";
    }

    private void UpdateStartScanButton()
    {
        StartScanButton.IsEnabled = !_isBusy && _selectedFolder is not null && _memoryLimitBytes is > 0;
    }

    private async void OptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            ShowStatus("処理中です", "現在の処理が完了してからオプションを変更してください。", InfoBarSeverity.Warning);
            return;
        }
        var memoryMode = new ComboBox { Header = "メモリ目標の指定方法", HorizontalAlignment = HorizontalAlignment.Stretch };
        memoryMode.Items.Add(new ComboBoxItem { Content = "搭載メモリに対する割合", IsEnabled = _installedMemoryBytes is not null });
        memoryMode.Items.Add(new ComboBoxItem { Content = "手動（MiB）" });
        memoryMode.SelectedIndex = _memoryUsePercentage && _installedMemoryBytes is not null ? 0 : 1;
        var percentageBox = new TextBox
        {
            Header = "搭載メモリに対する割合（1～80%）",
            Text = (_memoryUsePercentage ? _memorySettingValue : MemoryLimitPolicy.DefaultPercentage).ToString(CultureInfo.InvariantCulture),
            IsEnabled = memoryMode.SelectedIndex == 0
        };
        var manualValue = !_memoryUsePercentage ? _memorySettingValue : (_memoryLimitBytes ?? 0) / Mebibyte;
        var manualBox = new TextBox
        {
            Header = "手動メモリ目標（MiB）",
            Text = manualValue > 0 ? manualValue.ToString(CultureInfo.InvariantCulture) : string.Empty,
            IsEnabled = memoryMode.SelectedIndex == 1
        };
        var memoryValidation = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        memoryMode.SelectionChanged += (_, _) =>
        {
            percentageBox.IsEnabled = memoryMode.SelectedIndex == 0;
            manualBox.IsEnabled = memoryMode.SelectedIndex == 1;
            memoryValidation.Visibility = Visibility.Collapsed;
        };
        percentageBox.TextChanged += (_, _) => memoryValidation.Visibility = Visibility.Collapsed;
        manualBox.TextChanged += (_, _) => memoryValidation.Visibility = Visibility.Collapsed;
        var backupToggle = new ToggleSwitch
        {
            Header = "分析DBの自動バックアップ",
            IsOn = _backupEnabled
        };
        var intervalBox = new TextBox
        {
            Header = "取得間隔（日）",
            Text = _backupIntervalDays.ToString(CultureInfo.InvariantCulture),
            IsEnabled = _backupEnabled
        };
        var validationMessage = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        backupToggle.Toggled += (_, _) =>
        {
            intervalBox.IsEnabled = backupToggle.IsOn;
            if (!backupToggle.IsOn)
            {
                validationMessage.Visibility = Visibility.Collapsed;
            }
        };
        intervalBox.TextChanged += (_, _) => validationMessage.Visibility = Visibility.Collapsed;
#if DEBUG
        var thumbnailToggle = new ToggleSwitch
        {
            Header = "サムネイルを無効化",
            IsOn = _suppressThumbnailsSetting
        };
#endif
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "メモリ設定", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(memoryMode);
        content.Children.Add(percentageBox);
        content.Children.Add(manualBox);
        content.Children.Add(memoryValidation);
        content.Children.Add(new TextBlock { Text = GetMemoryStatus(), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = _installedMemoryBytes is long installed
                ? $"搭載メモリ: {FormatBytes(installed)}。初期値は10%、最大80%です。目標を超えるか空きメモリが不足すると分析を中止します。目標はプロセス全体の専有メモリであり、一時的な超過は防げません。"
                : "搭載メモリを取得できないためMiBで指定してください。搭載量の80%以内かは自動確認できません。目標を超えるか空きメモリが不足すると分析を中止します。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
        content.Children.Add(new TextBlock { Text = "バックアップ設定", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(backupToggle);
        content.Children.Add(intervalBox);
        content.Children.Add(validationMessage);
        content.Children.Add(new TextBlock
        {
            Text = $"保存先: {_backupService.BackupDirectory}\n前回の成功: {(_lastSuccessfulBackupUtc is DateTimeOffset last ? last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "なし")}\nバックアップには画像のパスが含まれます。アプリ稼働中に取得し、自動削除しません。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
        content.Children.Add(new TextBlock { Text = "分析キャッシュ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = $"分析DB: {_analysisDatabasePath}", TextWrapping = TextWrapping.Wrap });
        var clearCacheButton = new Button
        {
            Content = "分析キャッシュをすべて消去",
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = _analysisResultStore is not null
        };
        content.Children.Add(clearCacheButton);
        var cacheStatus = new InfoBar
        {
            IsOpen = _analysisResultStore is null,
            IsClosable = true,
            Title = "分析DBを利用できません",
            Message = _analysisCacheWarning ?? "キャッシュを消去できません。",
            Severity = InfoBarSeverity.Warning
        };
        content.Children.Add(cacheStatus);
#if DEBUG
        content.Children.Add(new TextBlock { Text = "デバッグ設定", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(thumbnailToggle);
        content.Children.Add(new TextBlock
        {
            Text = "設定は次回スキャンから適用されます。サムネイルを無効にしたスキャン結果ではファイル整理を実行できません。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
#endif

        var root = XamlRoot;
        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 24, 0),
            MaxHeight = Math.Max(1, Math.Min(700, root.Size.Height * 0.6))
        };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "オプション",
            Content = scroll,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary
        };
        var clearRequested = false;
        FrameworkElement? returnTarget = null;
        clearCacheButton.Click += (_, _) =>
        {
            cacheStatus.IsOpen = false;
            clearRequested = true;
            dialog.Hide();
        };
        dialog.Opened += (_, _) =>
        {
            if (returnTarget is { } target)
            {
                returnTarget = null;
                target.StartBringIntoView();
            }
        };
        var selectedInterval = _backupIntervalDays;
        var selectedMemoryMode = _memoryUsePercentage;
        var selectedMemoryValue = _memorySettingValue;
        var selectedMemoryLimit = _memoryLimitBytes ?? 0;
        void ShowValidation(TextBlock message, string text)
        {
            message.Text = text;
            message.Visibility = Visibility.Visible;
            void OnLayoutUpdated(object? sender, object args)
            {
                message.LayoutUpdated -= OnLayoutUpdated;
                if (message.Visibility == Visibility.Visible)
                {
                    message.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
            }
            message.LayoutUpdated += OnLayoutUpdated;
            message.InvalidateMeasure();
        }
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var usePercentage = memoryMode.SelectedIndex == 0;
            var memoryText = usePercentage ? percentageBox.Text : manualBox.Text;
            if (memoryMode.SelectedIndex is < 0 or > 1 ||
                !long.TryParse(memoryText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                ShowValidation(memoryValidation, "メモリ目標を整数で入力してください。");
                args.Cancel = true;
                return;
            }
            if (!TryCalculateMemoryLimit(usePercentage, value, out var limit, out var memoryError))
            {
                ShowValidation(memoryValidation, memoryError ?? "メモリ目標を確認してください。");
                args.Cancel = true;
                return;
            }
            selectedMemoryMode = usePercentage;
            selectedMemoryValue = value;
            selectedMemoryLimit = limit;
            if (!backupToggle.IsOn)
            {
                return;
            }
            if (!int.TryParse(intervalBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) ||
                days is < AnalysisBackupPolicy.MinimumIntervalDays or > AnalysisBackupPolicy.MaximumIntervalDays)
            {
                ShowValidation(validationMessage, $"取得間隔は {AnalysisBackupPolicy.MinimumIntervalDays}～{AnalysisBackupPolicy.MaximumIntervalDays} 日の整数で入力してください。");
                args.Cancel = true;
                return;
            }
            selectedInterval = days;
        };
        void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            scroll.MaxHeight = Math.Max(1, Math.Min(700, sender.Size.Height * 0.6));
        }
        root.Changed += Root_Changed;
        try
        {
            while (true)
            {
                var result = await ShowTrackedDialogAsync(dialog);
                if (!clearRequested)
                {
                    if (result != ContentDialogResult.Primary)
                    {
                        return;
                    }
                    break;
                }

                clearRequested = false;
                var outcome = await ClearAnalysisCacheAsync();
                clearCacheButton.IsEnabled = !_isBusy && _analysisResultStore is not null;
                if (outcome is { } status)
                {
                    cacheStatus.Title = status.Title;
                    cacheStatus.Message = status.Message;
                    cacheStatus.Severity = status.Severity;
                    cacheStatus.IsOpen = true;
                    ShowStatus(status.Title, status.Message, status.Severity);
                    returnTarget = cacheStatus;
                }
                else
                {
                    returnTarget = clearCacheButton;
                }
            }
        }
        finally
        {
            root.Changed -= Root_Changed;
        }
        if (_isBusy)
        {
            ShowStatus("処理中です", "現在の処理が完了してからオプションを変更してください。", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            var memoryOptions = new ApplicationDataCompositeValue
            {
                ["Mode"] = selectedMemoryMode ? "Percent" : "MiB",
                ["Value"] = selectedMemoryValue
            };
#if CACHE_UI_TEST
            _testMemoryOptions = memoryOptions;
#else
            ApplicationData.Current.LocalSettings.Values[MemoryOptionsKey] = memoryOptions;
#endif
            _memoryUsePercentage = selectedMemoryMode;
            _memorySettingValue = selectedMemoryValue;
            _memoryLimitBytes = selectedMemoryLimit;
            UpdateStartScanButton();
            UpdateMoveButtonState();
            var backupOptions = new ApplicationDataCompositeValue
            {
                ["Enabled"] = backupToggle.IsOn,
                ["IntervalDays"] = selectedInterval
            };
#if CACHE_UI_TEST
            _testBackupOptions = backupOptions;
#else
            ApplicationData.Current.LocalSettings.Values[BackupOptionsKey] = backupOptions;
#endif
            if (_invalidBackupLastSuccess)
            {
#if !CACHE_UI_TEST
                ApplicationData.Current.LocalSettings.Values.Remove(BackupLastSuccessKey);
#endif
                _invalidBackupLastSuccess = false;
            }
            _backupEnabled = backupToggle.IsOn;
            _backupIntervalDays = selectedInterval;
            _lastBackupFailureUtc = null;
#if DEBUG
            _suppressThumbnailsSetting = thumbnailToggle.IsOn;
#endif
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException or SecurityException)
        {
            ShowStatus("オプションを保存できませんでした", $"一部の設定が保存された可能性があります。オプションを再確認してください。{exception.Message}", InfoBarSeverity.Error);
            return;
        }

        await TryRunScheduledBackupAsync();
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
        if (await ShowTrackedDialogAsync(dialog) != ContentDialogResult.Primary)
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
        if (_isBusy)
        {
            ShowStatus("処理中です", "現在の処理が完了してからスキャンしてください。", InfoBarSeverity.Warning);
            return;
        }
        if (_selectedFolder is null)
        {
            return;
        }
        if (_memoryLimitBytes is not long memoryLimit)
        {
            ShowStatus("メモリ目標を設定してください", "オプションで有効なメモリ目標を保存してからスキャンしてください。", InfoBarSeverity.Warning);
            return;
        }

        _scanCancellation = new CancellationTokenSource();
        SetScanningState(true);
        var watchdog = new AnalysisMemoryWatchdog(memoryLimit, ReadAnalysisMemory, _scanCancellation, TimeSpan.FromMilliseconds(200));
        if (watchdog.CheckNow() is MemoryStop initialStop)
        {
            await watchdog.DisposeAsync();
            _scanCancellation.Dispose();
            _scanCancellation = null;
            SetScanningState(false);
            ShowMemoryStop(initialStop, memoryLimit);
            return;
        }
        var watchdogDisposed = false;
        var resourceLimits = MemoryLimitPolicy.CreateScanLimits(memoryLimit, Environment.ProcessorCount);
#if DEBUG
        _lastDisplayedSimilarityStage = null;
        ScanDiagnostics.ConfigureThumbnails(_suppressThumbnailsSetting);
        ScanDiagnostics.Record("スキャン開始", $"threshold={_similarityThresholdPercent}% cuda={_useCudaWhenAvailable} orb={_enableCpuOrbCropSearch} ssim={_enableCpuSsimComparison}");
#endif
        CudaPerceptualHashComputer? cudaComputer = null;
        string? cudaUnavailableReason = null;
        ClearScanResults();
        _issues.Clear();
        RenderIssues();
        StatusInfoBar.IsOpen = false;
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        ScanSummaryText.Text = "フォルダーを列挙しています...";

        try
        {
            if (_analysisResultStore is not null)
            {
                _analysisCacheWarning = null;
            }

            IProgress<DuplicateScanProgress> progress = new Progress<DuplicateScanProgress>(UpdateProgress);
#if DEBUG
            progress = ScanDiagnostics.TrackProgress(progress, item => item.Stage);
#endif
            var result = await ScanDuplicatesWithCacheFallbackAsync(_selectedFolder, progress, _scanCancellation.Token, resourceLimits);
#if DEBUG
            ScanDiagnostics.Record("完全一致スキャン完了", $"images={result.DiscoveredImageCount} groups={result.Groups.Count} issues={result.Issues.Count}");
#endif
            var duplicateGroups = result.Groups;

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

            IProgress<SimilarImageScanProgress> similarityProgress = new Progress<SimilarImageScanProgress>(UpdateSimilarityProgress);
#if DEBUG
            similarityProgress = ScanDiagnostics.TrackProgress(similarityProgress, item => item.Stage);
#endif
            if (hashComputer is not null)
            {
                similarityBackendName = hashComputer.BackendName;
#if CACHE_UI_TEST
                if (_testBeforeSimilarityAnalysis is { } beforeSimilarity)
                {
                    await beforeSimilarity(result.Groups, _scanCancellation.Token);
                }
#endif
                try
                {
                    similarityResult = await ScanSimilarImagesWithCacheFallbackAsync(
                        result.ImagePaths,
                        similarityProgress,
                        _scanCancellation.Token,
                        hashComputer,
                        resourceLimits);
                }
                catch (Exception exception) when (
                    hashComputer is CudaPerceptualHashComputer cudaHashComputer &&
                    exception is CudaException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    cudaUnavailableReason = exception.Message;
                    cudaHashComputer.Dispose();
                    cudaComputer = null;
                    if (SimilarityThresholdPolicy.ShouldRunCpuFallback(_similarityThresholdPercent))
                    {
                        hashComputer = new CpuPerceptualHashComputer();
                        similarityBackendName = hashComputer.BackendName;
                        similarityResult = await ScanSimilarImagesWithCacheFallbackAsync(
                            result.ImagePaths,
                            similarityProgress,
                            _scanCancellation.Token,
                            hashComputer,
                            resourceLimits);
                    }
                }
            }

            if (similarityResult is not null &&
                _similarityThresholdPercent < MaximumSimilarityThresholdPercent)
            {
#if DEBUG
                ScanDiagnostics.Record("CPU詳細分析開始", $"images={similarityResult.AnalyzedImages.Count} phashGroups={similarityResult.Groups.Count}");
#endif
                var isCpuMode = hashComputer is CpuPerceptualHashComputer;
                var allowOptionalCpuAnalysis = isCpuMode;
                var advancedAnalyzer = new CpuAdvancedSimilarityAnalyzer();
                var advancedResult = await advancedAnalyzer.AnalyzeAsync(
                    similarityResult.AnalyzedImages,
                    similarityResult.Groups,
                    _similarityThresholdPercent,
                    new CpuAdvancedSimilarityOptions(
                        allowOptionalCpuAnalysis && _enableCpuOrbCropSearch,
                        allowOptionalCpuAnalysis && _enableCpuSsimComparison)
                    {
                        FeatureCacheBudgetBytes = MemoryLimitPolicy.GetAdvancedFeatureCacheBudgetBytes(memoryLimit)
                    },
                    _scanCancellation.Token,
                    similarityProgress);
#if DEBUG
                ScanDiagnostics.Record("CPU詳細分析完了", $"groups={advancedResult.Groups.Count} issues={advancedResult.Issues.Count}");
#endif
                similarityResult = similarityResult with { Groups = advancedResult.Groups };
                _issues.AddRange(advancedResult.Issues);
            }

            var similarGroups = similarityResult?.Groups ?? [];
            var selectionState = new DuplicateSelectionState(duplicateGroups, similarGroups);
            _issues.AddRange(result.Issues);
            if (similarityResult is not null)
            {
                _issues.AddRange(similarityResult.Issues);
            }

            watchdog.CheckNow();
            _scanCancellation.Token.ThrowIfCancellationRequested();
            var similaritySummary = similarityResult is null
                ? $"類似解析未実行（最低類似度100%、{(_useCudaWhenAvailable ? "CUDA利用不可" : "CUDA無効")}）"
                : $"類似候補グループ {similarityResult.Groups.Count:N0} 件 / {similarityBackendName}";
            ScanSummaryText.Text =
                $"画像ファイル {result.DiscoveredImageCount:N0} 件、完全一致グループ {result.Groups.Count:N0} 件、" +
                $"{similaritySummary}、エラー {_issues.Count:N0} 件。";
            _duplicateGroups = duplicateGroups;
            _similarGroups = similarGroups;
            _selectionState = selectionState;
#if DEBUG
            ScanDiagnostics.Record("スキャン結果描画開始");
#endif
            RenderGroups();
            RenderIssues();
            UpdateMoveButtonState();
#if CACHE_UI_TEST
            _testAfterResultRender?.Invoke();
#endif
            watchdog.CheckNow();
            _scanCancellation.Token.ThrowIfCancellationRequested();
            if (_analysisResultStore is not null && _issues.Count == 0)
            {
                try
                {
                    _analysisResultStore.RemoveMissingUnderRoot(result.RootPath, result.ImagePaths, _scanCancellation.Token);
                }
                catch (Exception exception) when (IsAnalysisCacheException(exception))
                {
                    DisableAnalysisCache(exception);
                }
            }
            watchdog.CheckNow();
            _scanCancellation.Token.ThrowIfCancellationRequested();
            await watchdog.DisposeAsync();
            watchdogDisposed = true;
            _scanCancellation.Token.ThrowIfCancellationRequested();
            _resultsPublished = true;
#if DEBUG
            ScanDiagnostics.Record("スキャン結果描画完了");
#endif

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

            if (_analysisCacheWarning is not null)
            {
                ShowStatus("分析DBを利用できません", $"キャッシュなしでスキャンしました。{_analysisCacheWarning}", InfoBarSeverity.Warning);
            }
        }
        catch (OperationCanceledException)
        {
#if DEBUG
            ScanDiagnostics.Record("スキャンキャンセル");
#endif
            ClearScanResults();
            if (watchdog.Failure is MemoryStop stop)
            {
                ScanSummaryText.Text = "メモリの状態によりスキャンを中止しました。";
                ShowMemoryStop(stop, memoryLimit);
            }
            else
            {
                ScanSummaryText.Text = "スキャンをキャンセルしました。";
                ShowStatus("スキャンをキャンセルしました", "ファイルの移動や削除は行っていません。", InfoBarSeverity.Informational);
            }
        }
        catch (Exception exception)
        {
#if DEBUG
            ScanDiagnostics.Record("スキャン失敗", $"exceptionType={exception.GetType().FullName}");
#endif
            ClearScanResults();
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
                if (!watchdogDisposed)
                {
                    await watchdog.DisposeAsync();
                }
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

    private void LoadAutoSelectionPreferences()
    {
#if CACHE_UI_TEST
        var stored = _testAutoSelectionPreferences;
#else
        ApplicationData.Current.LocalSettings.Values.TryGetValue(AutoSelectionPreferencesKey, out var stored);
#endif
        if (stored is null)
        {
            _autoSelectionPreferences = AutoSelectionPreferences.Default();
            _invalidAutoSelectionPreferences = false;
        }
        else
        {
            try
            {
                _autoSelectionPreferences = AutoSelectionPreferences.Parse(stored as string ?? throw new ArgumentException("保存された設定の形式が不正です。"));
                _invalidAutoSelectionPreferences = false;
            }
            catch (ArgumentException)
            {
                _invalidAutoSelectionPreferences = true;
                var previousMessage = StatusInfoBar.IsOpen ? $"{StatusInfoBar.Message} " : string.Empty;
                ShowStatus("自動選択設定を確認してください", $"{previousMessage}保存された設定が不正です。自動選択設定を開いて保存し直してください。", InfoBarSeverity.Warning);
            }
        }
        UpdateAutoSelectionSummary();
    }

    private void SaveAutoSelectionPreferences(AutoSelectionPreference[] preferences)
    {
        var encoded = AutoSelectionPreferences.Serialize(preferences);
#if CACHE_UI_TEST
        _testAutoSelectionPreferences = encoded;
#else
        ApplicationData.Current.LocalSettings.Values[AutoSelectionPreferencesKey] = encoded;
#endif
        _autoSelectionPreferences = preferences.ToArray();
        _invalidAutoSelectionPreferences = false;
        UpdateAutoSelectionSummary();
        UpdateMoveButtonState();
    }

    private void UpdateAutoSelectionSummary()
    {
        AutoSelectionSettingsSummaryText.Text = _invalidAutoSelectionPreferences
            ? "自動選択設定が不正です。設定を保存し直してください。"
            : $"優先して残す画像: {string.Join(" → ", _autoSelectionPreferences.Select(preference => AutoSelectionChoices.Single(choice => choice.Preference == preference).Label))}。同じ場合はパス順。";
    }

    private async void AutoSelectionSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            ShowStatus("処理中です", "現在の処理が完了してから自動選択設定を変更してください。", InfoBarSeverity.Warning);
            return;
        }

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "残したい画像を優先順に指定します。同じ条件が複数ある場合は次の条件で比較します。",
            TextWrapping = TextWrapping.Wrap
        });
        var boxes = new List<ComboBox>();
        for (var index = 0; index < 4; index++)
        {
            var box = new ComboBox { Header = $"第 {index + 1} 優先", HorizontalAlignment = HorizontalAlignment.Stretch };
            box.Items.Add("指定しない");
            foreach (var choice in AutoSelectionChoices)
            {
                box.Items.Add(choice.Label);
            }
            box.SelectedIndex = index < _autoSelectionPreferences.Length
                ? Array.FindIndex(AutoSelectionChoices, choice => choice.Preference == _autoSelectionPreferences[index]) + 1
                : 0;
            boxes.Add(box);
            content.Children.Add(box);
        }
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        content.Children.Add(error);
        content.Children.Add(new TextBlock
        {
            Text = "1項目以上を上から順に指定してください。同じ項目は重複できません。指定した条件がすべて同じ場合はパス順で決めます。",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "自動選択設定",
            Content = content,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        AutoSelectionPreference[]? selectedPreferences = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var selected = new List<AutoSelectionPreference>();
            var seen = new HashSet<AutoSelectionCriterion>();
            var hasGap = false;
            foreach (var box in boxes)
            {
                if (box.SelectedIndex == 0)
                {
                    hasGap = true;
                    continue;
                }
                if (box.SelectedIndex < 1 || box.SelectedIndex > AutoSelectionChoices.Length || hasGap)
                {
                    error.Text = "優先順位に空きを作らず、上から順に指定してください。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                var preference = AutoSelectionChoices[box.SelectedIndex - 1].Preference;
                if (!seen.Add(preference.Criterion))
                {
                    error.Text = "同じ項目を複数の優先順位に指定できません。";
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }
                selected.Add(preference);
            }
            if (selected.Count == 0)
            {
                error.Text = "少なくとも1項目を指定してください。";
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            selectedPreferences = selected.ToArray();
        };
        if (await ShowTrackedDialogAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }
        if (_isBusy || selectedPreferences is null)
        {
            ShowStatus("設定を保存できません", "処理状態と選択した条件を確認してください。", InfoBarSeverity.Warning);
            return;
        }
        try
        {
            SaveAutoSelectionPreferences(selectedPreferences);
            ShowStatus("自動選択設定を保存しました", "次回の自動選択から指定した優先順位を適用します。既存のマークは変更していません。", InfoBarSeverity.Informational);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            ShowStatus("自動選択設定を保存できませんでした", exception.Message, InfoBarSeverity.Error);
        }
    }

    private async void AutoSelectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_resultsPublished || _invalidAutoSelectionPreferences || _memoryLimitBytes is null || _selectedFolder is null || (_duplicateGroups.Count == 0 && _similarGroups.Count == 0))
        {
            ShowStatus("自動選択を開始できません", "自動選択設定、スキャン結果と処理状態を確認してください。", InfoBarSeverity.Warning);
            return;
        }

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = AutoSelectionSettingsSummaryText.Text,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "既存のマークは維持して追加します。重複グループの安全条件を優先するため、常に最良の画像が残るとは限りません。情報を取得できない画像を含むグループは見送って通知します。選択後に画像を必ず確認してください。この操作では削除・移動しません。",
            TextWrapping = TextWrapping.Wrap
        });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "削除候補の自動選択",
            Content = content,
            PrimaryButtonText = "マークを追加",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowTrackedDialogAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }
        if (_isBusy || !_resultsPublished || _invalidAutoSelectionPreferences || _selectedFolder is null)
        {
            ShowStatus("自動選択を開始できません", "現在の処理が完了してから再実行してください。", InfoBarSeverity.Warning);
            return;
        }

        await RunAutomaticSelectionAsync(_autoSelectionPreferences.ToArray());
    }

    private async Task RunAutomaticSelectionAsync(IReadOnlyList<AutoSelectionPreference> preferences)
    {
        if (_isBusy || !_resultsPublished || _selectedFolder is null || _memoryLimitBytes is null)
        {
            throw new InvalidOperationException("自動選択を開始できる状態ではありません。");
        }

        var root = _selectedFolder;
        var memoryLimit = _memoryLimitBytes.Value;
        var resourceLimits = MemoryLimitPolicy.CreateScanLimits(memoryLimit, Environment.ProcessorCount);
        var selected = _selectionState.GetSelectedFiles();
        var previousSummary = ScanSummaryText.Text;
        var cancellation = new CancellationTokenSource();
        var selectionApplied = false;
        _scanCancellation = cancellation;
        SetScanningState(true);
        var watchdog = new AnalysisMemoryWatchdog(memoryLimit, ReadAnalysisMemory, cancellation, TimeSpan.FromMilliseconds(200));
        if (watchdog.CheckNow() is MemoryStop initialStop)
        {
            await watchdog.DisposeAsync();
            _scanCancellation = null;
            cancellation.Dispose();
            SetScanningState(false);
            ShowMemoryStop(initialStop, memoryLimit);
            return;
        }
        var watchdogDisposed = false;
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        ScanSummaryText.Text = "自動選択用の画像情報を確認しています...";
        var lastReported = 0;
        var progress = new Progress<(int Completed, int Total)>(value =>
        {
            if (!ReferenceEquals(_scanCancellation, cancellation) || value.Completed < lastReported)
            {
                return;
            }
            lastReported = value.Completed;
            ScanProgressBar.IsIndeterminate = value.Total == 0;
            ScanProgressBar.Value = value.Total == 0 ? 0 : value.Completed * 100d / value.Total;
            ScanSummaryText.Text = $"自動選択用の画像情報を確認中: {value.Completed:N0} / {value.Total:N0} 件";
        });

        try
        {
            var files = _duplicateGroups.SelectMany(group => group.Files)
                .Concat(_similarGroups.SelectMany(group => group.Files.Select(match => match.File))).ToArray();
            var result = await Task.Run(async () =>
            {
                var metadata = await AutomaticSelectionMetadataReader.ReadAsync(root, files, progress, cancellation.Token, resourceLimits.HashConcurrency);
                var plan = AutomaticSelectionPlanner.Create(_duplicateGroups, _similarGroups, selected, metadata.Metadata, preferences, cancellation.Token);
                return (metadata, plan);
            }, cancellation.Token);
            watchdog.CheckNow();
            cancellation.Token.ThrowIfCancellationRequested();
            await watchdog.DisposeAsync();
            watchdogDisposed = true;
            cancellation.Token.ThrowIfCancellationRequested();
            _selectionState = result.plan.SelectionState;
            selectionApplied = true;
            _updatingSelection = true;
            try
            {
                foreach (var card in _fileSelections.ToArray())
                {
                    if (card.Tag is DuplicateFile file)
                    {
                        card.IsChecked = _selectionState.IsSelected(file.Path);
                    }
                }
            }
            finally
            {
                _updatingSelection = false;
            }

            _issues.AddRange(result.metadata.Issues);
            RenderIssues();
            if (result.metadata.Issues.Count > 0)
            {
                ShowStatus("一部のグループを自動選択できませんでした",
                    $"{result.plan.AddedCount:N0} 件を追加し、情報を取得できない画像を含む {result.plan.SkippedGroupCount:N0} グループを見送りました。詳細はエラー一覧を確認してください。",
                    InfoBarSeverity.Warning);
            }
            else
            {
                ShowStatus("自動選択が完了しました",
                    $"{result.plan.AddedCount:N0} 件のマークを追加しました。画像と選択内容を確認・変更してから整理してください。",
                    InfoBarSeverity.Informational);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (watchdog.Failure is MemoryStop stop)
            {
                ShowMemoryStop(stop, memoryLimit);
            }
            else
            {
                ShowStatus("自動選択をキャンセルしました", "選択状態は変更していません。", InfoBarSeverity.Informational);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException or
                                          InvalidOperationException or ArgumentException or NotSupportedException or SecurityException or OverflowException)
        {
            var message = selectionApplied ? "選択状態を確認してください。" : "選択状態は変更していません。";
            ShowStatus("自動選択に失敗しました", $"{message}{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            if (!watchdogDisposed)
            {
                await watchdog.DisposeAsync();
            }
            _scanCancellation = null;
            cancellation.Dispose();
            ScanSummaryText.Text = previousSummary;
            ScanProgressBar.Visibility = Visibility.Collapsed;
            SetScanningState(false);
        }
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
        if (_isBusy)
        {
            ShowStatus("処理中です", "現在の処理が完了してから整理してください。", InfoBarSeverity.Warning);
            return;
        }
        if (!_resultsPublished)
        {
            ShowStatus("整理を開始できません", "完了したスキャン結果を確認してください。", InfoBarSeverity.Warning);
            return;
        }
        var selectedFiles = _selectionState.GetSelectedFiles();
        if (selectedFiles.Count == 0)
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
            Content = $"選択した {selectedFiles.Count:N0} 件を{operationName}します。各ファイルの内容を再確認してから処理します。",
            PrimaryButtonText = "実行",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowTrackedDialogAsync(confirmation) != ContentDialogResult.Primary)
        {
            return;
        }
        if (_isBusy || !_resultsPublished)
        {
            ShowStatus("整理を開始できません", "処理状態とスキャン結果を確認してください。", InfoBarSeverity.Warning);
            return;
        }

        _resultsPublished = false;
        SetScanningState(true);
        var movedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var operationErrors = new List<ScanIssue>();
        try
        {
            for (var index = 0; index < selectedFiles.Count; index++)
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

                ScanSummaryText.Text = $"整理処理中: {index + 1:N0} / {selectedFiles.Count:N0} 件";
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
        _selectionState = new DuplicateSelectionState(_duplicateGroups, _similarGroups);
        ResetResultViews();
        _issues.AddRange(operationErrors);
        RenderGroups();
        RenderIssues();
        _resultsPublished = true;
        foreach (var toggle in _fileSelections.ToArray())
        {
            toggle.IsEnabled = !_isBusy;
        }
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

    private async Task<DuplicateScanResult> ScanDuplicatesWithCacheFallbackAsync(
        string rootPath,
        IProgress<DuplicateScanProgress> progress,
        CancellationToken cancellationToken,
        ScanResourceLimits resourceLimits)
    {
        try
        {
            return await Task.Run(() => _scanner.ScanAsync(rootPath, progress, cancellationToken, _analysisResultStore, resourceLimits), cancellationToken);
        }
        catch (Exception exception) when (_analysisResultStore is not null && IsAnalysisCacheException(exception))
        {
            DisableAnalysisCache(exception);
            return await Task.Run(() => _scanner.ScanAsync(rootPath, progress, cancellationToken, resourceLimits: resourceLimits), cancellationToken);
        }
    }

    private async Task<SimilarImageScanResult> ScanSimilarImagesWithCacheFallbackAsync(
        IReadOnlyList<string> imagePaths,
        IProgress<SimilarImageScanProgress> progress,
        CancellationToken cancellationToken,
        IPerceptualHashComputer hashComputer,
        ScanResourceLimits resourceLimits)
    {
        try
        {
            return await Task.Run(() => _similarImageScanner.ScanAsync(
                imagePaths,
                _similarityThresholdPercent,
                ImagePixelDecoder.Decode32By32RgbaAsync,
                progress,
                cancellationToken,
                hashComputer,
                _analysisResultStore,
                resourceLimits), cancellationToken);
        }
        catch (Exception exception) when (_analysisResultStore is not null && IsAnalysisCacheException(exception))
        {
            DisableAnalysisCache(exception);
            return await Task.Run(() => _similarImageScanner.ScanAsync(
                imagePaths,
                _similarityThresholdPercent,
                ImagePixelDecoder.Decode32By32RgbaAsync,
                progress,
                cancellationToken,
                hashComputer,
                resourceLimits: resourceLimits), cancellationToken);
        }
    }

    private void DisableAnalysisCache(Exception exception)
    {
        _analysisResultStore = null;
        _analysisCacheWarning = exception.Message;
        ShowStatus("分析DBを利用できません", $"キャッシュなしで続行します。{exception.Message}", InfoBarSeverity.Warning);
    }

    private static bool IsAnalysisCacheException(Exception exception)
    {
        return exception is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or AnalysisCacheDataException;
    }

    private async Task<Windows.Storage.StorageFolder?> PickFolderAsync()
    {
        if (_isBusy)
        {
            throw new InvalidOperationException("現在の処理が完了してからフォルダーを選択してください。");
        }
        if (_dialogOpen)
        {
            throw new InvalidOperationException("別のダイアログが開いています。");
        }

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var app = (App)Application.Current;
        if (app.MainWindow is null)
        {
            throw new InvalidOperationException("アプリのメインウィンドウが利用できません。");
        }

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
        _dialogOpen = true;
        try
        {
            return await picker.PickSingleFolderAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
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
#if DEBUG
        if (_lastDisplayedSimilarityStage != progress.Stage)
        {
            _lastDisplayedSimilarityStage = progress.Stage;
            ScanDiagnostics.Record($"進捗をUIへ反映: {progress.Stage}");
        }
#endif
        ScanProgressBar.IsIndeterminate = progress.Total == 0;
        ScanProgressBar.Value = progress.Total == 0 ? 0 : progress.Completed * 100d / progress.Total;
        ScanSummaryText.Text = progress.Total == 0
            ? $"{progress.Stage}..."
            : $"{progress.Stage}: {progress.Completed:N0} / {progress.Total:N0} 件";
    }

    private void ClearScanResults()
    {
        _resultsPublished = false;
        _duplicateGroups = [];
        _similarGroups = [];
        _selectionState = new DuplicateSelectionState([], []);
        ResetResultViews();
        RenderGroups();
    }

    private void ResetResultViews()
    {
        _resultGeneration++;
        _groupScrollOffsets.Clear();
        DuplicateResultsScroll.ChangeView(null, 0, null, true);
        SimilarResultsScroll.ChangeView(null, 0, null, true);
    }

    private void RenderGroups()
    {
#if DEBUG
        ScanDiagnostics.Record("グループUI生成開始", $"duplicateGroups={_duplicateGroups.Count} duplicateCards={_duplicateGroups.Sum(group => (long)group.Files.Count)} similarGroups={_similarGroups.Count} similarCards={_similarGroups.Sum(group => (long)group.Files.Count)}");
#endif
        GroupResultsHost.ItemsSource = null;
        SimilarResultsHost.ItemsSource = null;
        foreach (var card in _fileSelections.ToArray())
        {
            ReleaseCard(card);
        }
        DuplicateGroupsHeading.Text = $"完全一致（{_duplicateGroups.Count:N0} グループ）";
        SimilarGroupsHeading.Text = $"類似画像候補（{_similarGroups.Count:N0} グループ、最低類似度 {_similarityThresholdPercent}%）";
        NoDuplicateResultsText.Visibility = _duplicateGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoSimilarResultsText.Visibility = _similarGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DuplicateResultsScroll.Visibility = _duplicateGroups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SimilarResultsScroll.Visibility = _similarGroups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        GroupResultsHost.ItemsSource = _duplicateGroups.ToArray();
        SimilarResultsHost.ItemsSource = _similarGroups.ToArray();
        UpdateMoveButtonState();
#if DEBUG
        ScanDiagnostics.Record("グループ表示データ設定完了", $"duplicateGroups={_duplicateGroups.Count} similarGroups={_similarGroups.Count}");
#endif
    }

    private void ResultGroup_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        var presenter = (ContentPresenter)args.Element;
        var isExact = ReferenceEquals(sender, GroupResultsHost);
        if (!isExact && !ReferenceEquals(sender, SimilarResultsHost))
        {
            throw new InvalidOperationException("Unknown result group list.");
        }
        var realizedGroup = new RealizedGroup($"{(isExact ? "exact" : "similar")}:{args.Index}", _resultGeneration);
        presenter.Tag = realizedGroup;
        if (isExact)
        {
            var group = _duplicateGroups[args.Index];
            presenter.Content = CreateSelectionGroup(
                group.Files.ToArray(),
                index => group.Files[index],
                _ => null,
                $"グループ {args.Index + 1:N0} / {group.Files.Count:N0} 件 / {FormatBytes(group.SizeBytes)} / SHA-256 {group.Sha256}",
                realizedGroup);
        }
        else
        {
            var group = _similarGroups[args.Index];
            var averageSimilarity = group.Files.Average(match => match.BestSimilarityPercent);
            presenter.Content = CreateSelectionGroup(
                group.Files.ToArray(),
                index => group.Files[index].File,
                index => $"類似度目安 {group.Files[index].BestSimilarityPercent}%",
                $"グループ {args.Index + 1:N0} / {group.Files.Count:N0} 件 / 最良類似度の平均 {averageSimilarity:0}%（候補間の連結グループ。全ペアがしきい値内とは限りません）",
                realizedGroup);
        }
    }

    private void ResultGroup_ElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        var presenter = (ContentPresenter)args.Element;
        if (presenter.Tag is RealizedGroup realizedGroup)
        {
            if (realizedGroup.Generation == _resultGeneration && !realizedGroup.IsRestoring && realizedGroup.CardScroll is not null)
            {
                _groupScrollOffsets[realizedGroup.Key] = realizedGroup.CardScroll.HorizontalOffset;
            }
            if (realizedGroup.CardScroll is not null && realizedGroup.RestoreHandler is not null)
            {
                realizedGroup.CardScroll.LayoutUpdated -= realizedGroup.RestoreHandler;
                realizedGroup.RestoreHandler = null;
            }
            realizedGroup.IsActive = false;
            foreach (var card in realizedGroup.Cards.ToArray())
            {
                ReleaseCard(card);
            }
            realizedGroup.Cards.Clear();
        }
        presenter.Content = null;
        presenter.Tag = null;
    }

    private Border CreateSelectionGroup(
        object items,
        Func<int, DuplicateFile> fileAt,
        Func<int, string?> detailAt,
        string description,
        RealizedGroup realizedGroup)
    {
        var cards = new ItemsRepeater
        {
            ItemTemplate = (DataTemplate)Resources["VirtualizedResultTemplate"],
            Layout = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 12 },
            Margin = new Thickness(4)
        };
        cards.ElementPrepared += (_, args) =>
        {
            var presenter = (ContentPresenter)args.Element;
            if (!realizedGroup.IsActive)
            {
                return;
            }
            var card = CreateFileCard(fileAt(args.Index), detailAt(args.Index));
            realizedGroup.Cards.Add(card);
            presenter.Content = card;
        };
        cards.ElementClearing += (_, args) =>
        {
            var presenter = (ContentPresenter)args.Element;
            if (presenter.Content is ToggleButton card)
            {
                realizedGroup.Cards.Remove(card);
                ReleaseCard(card);
            }
            presenter.Content = null;
        };
        cards.ItemsSource = items;
        var groupContent = new StackPanel { Spacing = 8 };
        groupContent.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        var cardScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = cards
        };
        realizedGroup.CardScroll = cardScroll;
        if (_groupScrollOffsets.TryGetValue(realizedGroup.Key, out var savedOffset) && savedOffset > 0)
        {
            realizedGroup.IsRestoring = true;
            EventHandler<object>? restore = null;
            restore = (_, _) =>
            {
                if (!realizedGroup.IsActive)
                {
                    cardScroll.LayoutUpdated -= restore;
                    realizedGroup.RestoreHandler = null;
                    return;
                }
                if (cardScroll.ViewportWidth <= 0 || cardScroll.ExtentWidth <= 0)
                {
                    return;
                }

                cardScroll.LayoutUpdated -= restore;
                realizedGroup.RestoreHandler = null;
                realizedGroup.IsRestoring = false;
                cardScroll.ChangeView(Math.Min(savedOffset, cardScroll.ScrollableWidth), null, null, true);
            };
            realizedGroup.RestoreHandler = restore;
            cardScroll.LayoutUpdated += restore;
        }
        cardScroll.ViewChanged += (_, _) =>
        {
            if (realizedGroup.IsActive && !realizedGroup.IsRestoring && realizedGroup.Generation == _resultGeneration)
            {
                _groupScrollOffsets[realizedGroup.Key] = cardScroll.HorizontalOffset;
            }
        };
        groupContent.Children.Add(cardScroll);
        return new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = groupContent
        };
    }

    private void ReleaseCard(ToggleButton card)
    {
        _fileSelections.Remove(card);
        if (_thumbnailLoads.Remove(card, out var load))
        {
            load.Cancel();
        }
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
#if DEBUG
        var suppressThumbnail = ScanDiagnostics.SuppressThumbnails;
        if (suppressThumbnail)
        {
            placeholder.Text = "診断モード: プレビューを無効化しています";
        }
#else
        var suppressThumbnail = false;
#endif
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
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsEnabled = !_isBusy && _resultsPublished
        };
        if (!suppressThumbnail)
        {
            var load = new ThumbnailLoad();
            _thumbnailLoads.Add(toggle, load);
            image.Loaded += async (_, _) => await load.RunAsync(token => LoadThumbnailAsync(file, image, placeholder, token));
        }
        var isSelected = _selectionState.IsSelected(file.Path);
        toggle.IsChecked = isSelected;
        SetCardMarkedState(toggle, cardBorder, selectionLabel, isSelected);
        toggle.Checked += (_, _) => SetCardMarkedState(toggle, cardBorder, selectionLabel, true);
        toggle.Unchecked += (_, _) => SetCardMarkedState(toggle, cardBorder, selectionLabel, false);
        toggle.Checked += (sender, args) => FileSelection_Changed(sender, args, selectionLabel);
        toggle.Unchecked += (sender, args) => FileSelection_Changed(sender, args, selectionLabel);
        _fileSelections.Add(toggle);
        return toggle;
    }

    private async Task LoadThumbnailAsync(DuplicateFile file, Image image, TextBlock placeholder, CancellationToken cancellationToken)
    {
        var entered = false;
#if DEBUG
        ScanDiagnostics.ThumbnailStarted();
        var thumbnailSucceeded = false;
        var thumbnailCancelled = false;
#endif
        try
        {
            await _thumbnailGate.WaitAsync(cancellationToken);
            entered = true;
            var storageFile = await StorageFile.GetFileFromPathAsync(file.Path);
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = await storageFile.OpenReadAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var bitmap = new BitmapImage { DecodePixelWidth = 320 };
            await bitmap.SetSourceAsync(stream);
            cancellationToken.ThrowIfCancellationRequested();
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
#if DEBUG
            thumbnailSucceeded = true;
#endif
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
#if DEBUG
            thumbnailCancelled = true;
#endif
        }
        catch (Exception exception)
        {
            placeholder.Text = $"プレビューを表示できません\n{exception.Message}";
        }
        finally
        {
            if (entered)
            {
                _thumbnailGate.Release();
            }
#if DEBUG
            ScanDiagnostics.ThumbnailFinished(thumbnailSucceeded, thumbnailCancelled);
#endif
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

    private void FileSelection_Changed(object sender, RoutedEventArgs e, TextBlock selectionLabel)
    {
        if (_updatingSelection || sender is not ToggleButton { Tag: DuplicateFile selectedFile } toggle)
        {
            return;
        }

        var requested = toggle.IsChecked == true;
        var current = _selectionState.IsSelected(selectedFile.Path);
        if (current == requested)
        {
            return;
        }
        if (_isBusy || !_resultsPublished)
        {
            _updatingSelection = true;
            try
            {
                toggle.IsChecked = current;
            }
            finally
            {
                _updatingSelection = false;
            }
            ShowStatus("画像を選択できませんでした", "完了したスキャン結果を確認してください。", InfoBarSeverity.Warning);
            return;
        }

        if (!_selectionState.TryToggleSelection(selectedFile.Path, out var blockingGroups))
        {
            _updatingSelection = true;
            try
            {
                toggle.IsChecked = !requested;
            }
            finally
            {
                _updatingSelection = false;
            }
            selectionLabel.Text = "選択できません。上部の警告を確認";
            if (blockingGroups.Count == 0)
            {
                ShowStatus("画像を選択できませんでした", "選択情報と表示が一致しません。再スキャンしてください。", InfoBarSeverity.Error);
            }
            else
            {
                var groupNames = blockingGroups.Select(group =>
                    $"{(group.Kind == SelectionGroupKind.Exact ? "完全一致" : "類似画像")}グループ {group.GroupNumber:N0}");
                ShowStatus("最後の1ファイルは残してください", $"{string.Join("、", groupNames)} で全件が選択されるため、このカードは選べません。該当グループに1件以上残してください。", InfoBarSeverity.Warning);
            }
            return;
        }

        _updatingSelection = true;
        try
        {
            foreach (var duplicateToggle in _fileSelections.Where(card =>
                         !ReferenceEquals(card, toggle) &&
                         string.Equals(((DuplicateFile)card.Tag).Path, selectedFile.Path, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                duplicateToggle.IsChecked = requested;
            }
        }
        finally
        {
            _updatingSelection = false;
        }
        UpdateMoveButtonState();
    }

    private void UpdateMoveButtonState()
    {
        if (MoveSelectedButton is null)
        {
            return;
        }

        var selectedFiles = _selectionState.GetSelectedFiles();
        AutoSelectButton.IsEnabled = !_isBusy && _resultsPublished && !_invalidAutoSelectionPreferences && _memoryLimitBytes is not null && _scanCancellation is null && (_duplicateGroups.Count > 0 || _similarGroups.Count > 0);
        MarkedFilesSummaryText.Text = selectedFiles.Count == 0
            ? "整理対象はありません。画像カードをクリックして対象をマークしてください。"
            : $"整理対象: {selectedFiles.Count:N0} 件（各グループに残すファイルがあることを確認してください）";
        var targetSelected = OperationModeComboBox.SelectedIndex != 1 || !string.IsNullOrWhiteSpace(_destinationFolder);
#if DEBUG
        if (ScanDiagnostics.SuppressThumbnails)
        {
            MarkedFilesSummaryText.Text = "診断モード: プレビュー無効のためファイルの整理は実行できません。";
            MoveSelectedButton.IsEnabled = false;
            return;
        }
#endif
        MoveSelectedButton.IsEnabled = _scanCancellation is null &&
            !_isBusy && _resultsPublished && selectedFiles.Count > 0 && targetSelected;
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

        IssuesExpander.Header = $"スキャン・自動選択・整理時のエラー（{_issues.Count:N0} 件）";
    }

    private void SetScanningState(bool isScanning)
    {
        _isBusy = isScanning;
        ChooseFolderButton.IsEnabled = !isScanning;
        UpdateStartScanButton();
        CancelScanButton.IsEnabled = isScanning && _scanCancellation is not null;
        OperationModeComboBox.IsEnabled = !isScanning;
        ChooseDestinationButton.IsEnabled = !isScanning && OperationModeComboBox.SelectedIndex == 1;
        SimilaritySettingsButton.IsEnabled = !isScanning;
        AutoSelectionSettingsButton.IsEnabled = !isScanning;
        OptionsButton.IsEnabled = !isScanning;
        foreach (var toggle in _fileSelections.ToArray())
        {
            toggle.IsEnabled = !isScanning && _resultsPublished;
        }

        if (isScanning)
        {
            AutoSelectButton.IsEnabled = false;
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

    private void ShowMemoryStop(MemoryStop stop, long limitBytes)
    {
        var message = stop.Reason switch
        {
            MemoryStopReason.LimitExceeded => $"プロセスの専有メモリ {FormatBytes(stop.Snapshot!.PrivateBytes)} が目標 {FormatBytes(limitBytes)} に達しました。上限を見直すか、対象を分けてください。",
            MemoryStopReason.SystemMemoryLow => $"利用可能な物理メモリが {FormatBytes(stop.Snapshot!.AvailablePhysicalBytes)} まで減少しました。他のアプリを閉じてから再実行してください。",
            MemoryStopReason.MonitoringFailed => $"メモリを監視できません: {stop.Error}",
            _ => throw new ArgumentOutOfRangeException(nameof(stop))
        };
        ShowStatus("メモリの状態により分析を中止しました", $"{message} ファイルの削除・移動は行っていません。", InfoBarSeverity.Warning);
    }

    private MemorySnapshot ReadAnalysisMemory()
    {
#if CACHE_UI_TEST
        if (_testMemorySnapshot is not null)
        {
            return _testMemorySnapshot();
        }
#endif
        return PhysicalMemoryProvider.GetCurrentSnapshot();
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

    private sealed class RealizedGroup(string key, long generation)
    {
        public string Key { get; } = key;
        public long Generation { get; } = generation;
        public bool IsActive { get; set; } = true;
        public bool IsRestoring { get; set; }
        public ScrollViewer? CardScroll { get; set; }
        public EventHandler<object>? RestoreHandler { get; set; }
        public HashSet<ToggleButton> Cards { get; } = [];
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
