using Microsoft.UI.Xaml.Controls;
using WinImageDupDelete.Core.Configuration;
using WinImageDupDelete.Infrastructure.Analysis;
using WinImageDupDelete.Infrastructure.Storage;
using WinImageDupDelete.Infrastructure.System;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinImageDupDelete.App;

/// <summary>
/// The main content page displayed inside the application window.
/// Add your UI logic, event handlers, and data binding here.
/// </summary>
public sealed partial class MainPage : Page
{
    public MainPage()
    {
        InitializeComponent();

        var databasePath = LocalAppDataDatabasePath.GetDatabasePath();
        new SqliteAnalysisResultStore(databasePath).Initialize();
        DatabasePathText.Text = databasePath;

        var installedMemoryBytes = PhysicalMemoryProvider.TryGetInstalledMemoryBytes();
        var automaticLimitBytes = MemoryLimitPolicy.GetAutomaticLimitBytes(installedMemoryBytes);
        MemoryLimitStatusText.Text = automaticLimitBytes is long limitBytes
            ? $"初期値: 搭載メモリの10%（{FormatBytes(limitBytes)}）。設定可能な上限: 80%。"
            : "搭載メモリ量を取得できません。メモリ上限を手動設定するまでスキャンは開始できません。";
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
