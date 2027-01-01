using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinImageDupDelete.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class CacheUiFactAttribute : FactAttribute
{
    public CacheUiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WIN_IMAGE_DUP_RUN_UI_TESTS") != "1")
            Skip = "Set WIN_IMAGE_DUP_RUN_UI_TESTS=1 to opt in to the interactive MSIX UI test.";
        else if (!OperatingSystem.IsWindows())
            Skip = "The cache UI test requires Windows.";
        else if (!Environment.UserInteractive)
            Skip = "The cache UI test requires an interactive desktop.";
    }
}

public sealed class CacheUiSmokeTests
{
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(15);

    [CacheUiFact]
    public async Task ChangedContentWithSameSizeAndTimestamp_RebuildsCache()
    {
        string repo = FindRepository();
        string project = Path.Combine(repo, "src", "WinImageDupDelete.App", "WinImageDupDelete.App.csproj");
        string targets = Path.Combine(repo, "tests", "UiTests", "CacheUiTest.targets");
        string token = Guid.NewGuid().ToString("N");
        string root = Path.Combine(Path.GetTempPath(), "WinImageDupDelete-CacheUi-" + token);
        string images = Path.Combine(root, "Images");
        string backups = Path.Combine(root, "Backups");
        string marker = Path.Combine(Path.GetTempPath(), "WinImageDupDelete.CacheUiTest.marker");
        string pidPath = Path.Combine(root, "process.pid");
        string readyPath = Path.Combine(root, "runner.ready");
        string reportPath = Path.Combine(root, "result.txt");
        string dbPath = Path.Combine(root, "analysis.db");
        string backupMarker = Path.Combine(backups, "ui-test-backup.db");
        string first = Path.Combine(images, "first.bmp");
        string second = Path.Combine(images, "second.bmp");
        string third = Path.Combine(images, "third.bmp");
        string movedFirst = Path.Combine(root, "first.bmp");
        string movedSecond = Path.Combine(root, "second.bmp");
        string movedThird = Path.Combine(root, "third.bmp");
        string vertical = Path.Combine(root, "vertical.bmp");
        var errors = new List<string>();
        var processes = new List<Command>();
        FileStream? markerHandle = null;
        SafeFileHandle? rootHandle = null;
        SafeFileHandle? imagesHandle = null;
        SafeFileHandle? backupsHandle = null;
        FileIdentity markerIdentity = default;
        bool ownsRoot = false, ownsImages = false, ownsBackups = false, ownsMarker = false, restoreBuild = false;
        bool markerIdentityKnown = false, markerWritten = false;
        bool runStarted = false, appVerified = false;
        Process? app = null;
        DateTime appStart = default, launchTime = default;
        Command? runner = null;

        try
        {
            if (!File.Exists(targets)) throw new FileNotFoundException("The UI test targets fixture is required.", targets);
            AssertNoApp();
            CreateOwnedDirectory(root);
            ownsRoot = true;
            rootHandle = OpenDirectory(root);
            CreateOwnedDirectory(images);
            ownsImages = true;
            imagesHandle = OpenDirectory(images);
            CreateOwnedDirectory(backups);
            ownsBackups = true;
            backupsHandle = OpenDirectory(backups);
            WriteBmp(vertical, vertical: true);
            File.Copy(vertical, first, overwrite: false);
            WriteBmp(second, vertical: false);
            if (new FileInfo(first).Length != new FileInfo(second).Length)
                throw new InvalidOperationException("The generated BMP sizes differ.");

            using (var created = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                ownsMarker = true;
                markerIdentity = GetIdentity(created.SafeFileHandle);
                markerIdentityKnown = true;
                byte[] bytes = Encoding.UTF8.GetBytes(root);
                created.Write(bytes);
                created.Flush(flushToDisk: true);
                markerWritten = true;
            }
            markerHandle = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
            VerifyMarker(markerHandle, markerIdentity, root);

            restoreBuild = true;
            Command build = Start(repo, "build", project, "--configuration", "Debug", "--no-restore",
                "-p:CustomAfterMicrosoftCommonTargets=" + targets, "-p:PublishReadyToRun=false", "-nodeReuse:false");
            processes.Add(build);
            await RequireSuccess(build, BuildTimeout, "Test-mode build");
            AssertNoApp();
            VerifyMarkerPath(marker, markerHandle, markerIdentity, root);

            launchTime = DateTime.UtcNow;
            runner = Start(repo, "run", "--project", project, "--configuration", "Debug", "--no-build",
                "--launch-profile", "WinImageDupDelete.App (Package)",
                "-p:CustomAfterMicrosoftCommonTargets=" + targets, "-p:WinAppRunDevTools=off",
                "-p:PublishReadyToRun=false", "-p:WinAppLaunchArgs=--cache-ui-test=" + token);
            processes.Add(runner);
            runStarted = true;
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < RunTimeout)
            {
                if (!appVerified)
                {
                    app = TryReadApp(pidPath, launchTime, out appStart);
                    if (app is not null)
                    {
                        appVerified = true;
                        VerifyMarkerPath(marker, markerHandle, markerIdentity, root);
                        using var ready = new FileStream(readyPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    }
                }
                if (runner.Process.HasExited && runner.Process.ExitCode != 0)
                    throw new InvalidOperationException(await runner.Describe("dotnet run failed"));
                if (appVerified && app!.HasExited && runner.Process.HasExited && File.Exists(reportPath)) break;
                await Task.Delay(200);
            }
            if (!appVerified || !app!.HasExited || !runner.Process.HasExited || !File.Exists(reportPath))
                throw new TimeoutException("Timed out waiting for the verified app, dotnet run, and report.");
            await RequireSuccess(runner, TimeSpan.Zero, "dotnet run");
            string report = await File.ReadAllTextAsync(reportPath);
            if (!report.StartsWith("PASS", StringComparison.Ordinal))
                throw new InvalidOperationException("Cache UI report did not pass: " + report);
        }
        catch (Exception ex)
        {
            errors.Add(ex.ToString());
        }
        finally
        {
            if (runStarted)
            {
                try
                {
                    if (!appVerified)
                    {
                        app = TryReadApp(pidPath, launchTime, out appStart);
                        appVerified = app is not null;
                    }
                    if (appVerified && app is not null && !app.HasExited)
                    {
                        if (app.ProcessName != "WinImageDupDelete.App" || app.StartTime.ToUniversalTime() != appStart)
                            throw new InvalidOperationException("The app PID no longer identifies the verified process.");
                        app.CloseMainWindow();
                        if (!await WaitForExit(app, CloseTimeout))
                            errors.Add("The verified app did not exit after CloseMainWindow; it was not forcibly stopped.");
                    }
                    if (runner is not null && !runner.Process.HasExited)
                        await WaitForExit(runner.Process, CloseTimeout);
                }
                catch (Exception ex) { errors.Add("Graceful shutdown failed: " + ex); }
            }

            bool active = processes.Any(command => !command.Process.HasExited)
                || (appVerified && app is not null && !app.HasExited)
                || (runStarted && !appVerified);
            if (ownsRoot && rootHandle is null || ownsImages && imagesHandle is null || ownsBackups && backupsHandle is null)
            {
                active = true;
                errors.Add("The owned directory could not be locked; artifacts were retained for safety.");
            }
            if (active)
            {
                errors.Add($"A test process may still be running or could not be verified; artifacts at {root} and marker {marker} were retained, and normal build restoration was skipped.");
            }
            else
            {
                if (ownsMarker)
                {
                    try
                    {
                        if (!markerIdentityKnown) throw new IOException("Marker identity is unknown; marker retained.");
                        DeleteOwnedMarker(marker, markerHandle, markerIdentity, root, markerWritten);
                    }
                    catch (Exception ex) { errors.Add("Marker cleanup failed: " + ex); }
                }
                markerHandle?.Dispose();
                markerHandle = null;
                if (ownsRoot)
                {
                    foreach (string path in new[] { first, second, third, movedFirst, movedSecond, movedThird, vertical, backupMarker, pidPath, readyPath, reportPath,
                        dbPath, dbPath + "-wal", dbPath + "-shm", dbPath + "-journal" })
                    {
                        try { File.Delete(path); }
                        catch (Exception ex) { errors.Add("Cleanup failed for " + path + ": " + ex.Message); }
                    }
                    imagesHandle?.Dispose();
                    imagesHandle = null;
                    if (ownsImages)
                    {
                        try { Directory.Delete(images, recursive: false); }
                        catch (Exception ex) { errors.Add("Images directory cleanup failed: " + ex.Message); }
                    }
                    backupsHandle?.Dispose();
                    backupsHandle = null;
                    if (ownsBackups)
                    {
                        try { Directory.Delete(backups, recursive: false); }
                        catch (Exception ex) { errors.Add("Backups directory cleanup failed: " + ex.Message); }
                    }
                    rootHandle?.Dispose();
                    rootHandle = null;
                    try { Directory.Delete(root, recursive: false); }
                    catch (Exception ex) { errors.Add("Test directory cleanup failed: " + ex.Message); }
                }
                if (restoreBuild)
                {
                    try
                    {
                        Command normal = Start(repo, "build", project, "--configuration", "Debug", "--no-restore",
                            "-p:PublishReadyToRun=false", "-nodeReuse:false");
                        processes.Add(normal);
                        await RequireSuccess(normal, BuildTimeout, "Normal Debug build");
                    }
                    catch (Exception ex) { errors.Add("Normal build restoration failed: " + ex); }
                }
            }
            markerHandle?.Dispose();
            imagesHandle?.Dispose();
            backupsHandle?.Dispose();
            rootHandle?.Dispose();
            app?.Dispose();
            foreach (Command command in processes)
                if (command.Process.HasExited) command.Process.Dispose();
        }
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, errors));
    }

    internal static string FindRepository()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "src", "WinImageDupDelete.App", "WinImageDupDelete.App.csproj")))
                    return dir.FullName;
        throw new DirectoryNotFoundException("Could not find the repository root.");
    }

    private static void AssertNoApp()
    {
        Process[] existing = Process.GetProcessesByName("WinImageDupDelete.App");
        try
        {
            if (existing.Length != 0) throw new InvalidOperationException("WinImageDupDelete.App is already running; it will not be touched.");
        }
        finally { foreach (Process process in existing) process.Dispose(); }
    }

    private static Process? TryReadApp(string pidPath, DateTime launchTime, out DateTime start)
    {
        start = default;
        string text;
        try { text = File.ReadAllText(pidPath).Trim(); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (IOException) { return null; }
        if (text.Length == 0) return null;
        if (!int.TryParse(text, out int pid) || pid <= 0) throw new InvalidOperationException("Invalid test app PID: " + text);
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { throw new InvalidOperationException("The reported app exited before its PID could be verified."); }
        try
        {
            start = process.StartTime.ToUniversalTime();
            if (process.ProcessName != "WinImageDupDelete.App" || start < launchTime)
                throw new InvalidOperationException("The reported PID is not an app started by this test.");
            return process;
        }
        catch { process.Dispose(); throw; }
    }

    private static void WriteBmp(string path, bool vertical)
    {
        const int width = 64, height = 64, stride = (width * 3 + 3) & ~3;
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0x4D42); writer.Write(54 + stride * height); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(width); writer.Write(height); writer.Write((ushort)1); writer.Write((ushort)24);
        writer.Write(0); writer.Write(stride * height); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte color = (vertical ? x : y) < 32 ? (byte)0 : (byte)255;
                writer.Write(color); writer.Write(color); writer.Write(color);
            }
            for (int padding = width * 3; padding < stride; padding++) writer.Write((byte)0);
        }
    }

    private static Command Start(string repo, params string[] arguments)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repo,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start dotnet.");
        return new Command(process, process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
    }

    private static async Task<bool> WaitForExit(Process process, TimeSpan timeout)
    {
        if (process.HasExited) return true;
        using var cancellation = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(cancellation.Token); return true; }
        catch (OperationCanceledException) { return process.HasExited; }
    }

    private static async Task RequireSuccess(Command command, TimeSpan timeout, string operation)
    {
        if (!await WaitForExit(command.Process, timeout)) throw new TimeoutException(operation + " timed out; the process was not forcibly stopped.");
        if (command.Process.ExitCode != 0) throw new InvalidOperationException(await command.Describe(operation + " failed"));
    }

    private sealed record Command(Process Process, Task<string> Output, Task<string> Error)
    {
        public async Task<string> Describe(string message) =>
            $"{message} (exit {Process.ExitCode}).\nstdout:\n{await Output}\nstderr:\n{await Error}";
    }

    private static void CreateOwnedDirectory(string path)
    {
        if (!CreateDirectory(path, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not exclusively create " + path);
    }

    private static SafeFileHandle OpenDirectory(string path)
    {
        SafeFileHandle handle = CreateFile(path, 0x80, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(error, "Could not lock directory " + path); }
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { handle.Dispose(); throw new IOException("Directory is a reparse point: " + path); }
        return handle;
    }

    private static FileIdentity GetIdentity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out FileInformation info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new FileIdentity(info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
    }

    private static void VerifyMarker(FileStream handle, FileIdentity identity, string root)
    {
        if (GetIdentity(handle.SafeFileHandle) != identity) throw new IOException("The marker was replaced.");
        handle.Position = 0;
        using var reader = new StreamReader(handle, Encoding.UTF8, true, 1024, leaveOpen: true);
        if (reader.ReadToEnd() != root) throw new IOException("The marker content changed.");
    }

    private static void VerifyMarkerPath(string path, FileStream handle, FileIdentity identity, string root)
    {
        VerifyMarker(handle, identity, root);
        using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        VerifyMarker(current, identity, root);
    }

    private static void DeleteOwnedMarker(string path, FileStream? handle, FileIdentity identity, string root, bool markerWritten)
    {
        handle ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (GetIdentity(handle.SafeFileHandle) != identity) throw new IOException("The marker was replaced.");
            if (markerWritten) VerifyMarker(handle, identity, root);
        }
        catch { handle.Dispose(); throw; }
        // Release the read lock before opening with DELETE access. Identity is
        // checked again on the deletion handle so a replacement is never deleted.
        handle.Dispose();
        using SafeFileHandle deletion = CreateFile(path, 0x00010000, 5, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (deletion.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot open the marker for deletion.");
        if (GetIdentity(deletion) != identity) throw new IOException("The marker was replaced; refusing to delete it.");
        var disposition = new FileDisposition { DeleteFile = true };
        if (!SetFileInformationByHandle(deletion, 4, ref disposition, (uint)Marshal.SizeOf<FileDisposition>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot delete the owned marker.");
    }

    private readonly record struct FileIdentity(uint Volume, uint High, uint Low);
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerialNumber, SizeHigh, SizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileDisposition { [MarshalAs(UnmanagedType.U1)] public bool DeleteFile; }
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr securityAttributes, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref FileDisposition information, uint size);
}
