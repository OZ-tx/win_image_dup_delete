using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using WinImageDupDelete.Core.Configuration;

namespace WinImageDupDelete.Infrastructure.System;

public static class PhysicalMemoryProvider
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    public static long? TryGetInstalledMemoryBytes()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Installed physical memory detection requires Windows.");
        }

        if (!GetPhysicallyInstalledSystemMemory(out var totalMemoryInKilobytes) || totalMemoryInKilobytes == 0 ||
            totalMemoryInKilobytes > (ulong)(long.MaxValue / 1024))
        {
            return null;
        }

        return (long)totalMemoryInKilobytes * 1024;
    }

    public static MemorySnapshot GetCurrentSnapshot()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Physical memory monitoring requires Windows.");
        }
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (status.AvailablePhysical > long.MaxValue)
        {
            throw new InvalidOperationException("The available physical memory value is out of range.");
        }
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new MemorySnapshot(process.PrivateMemorySize64, (long)status.AvailablePhysical);
    }
}
