using System.Runtime.InteropServices;

namespace WinImageDupDelete.Infrastructure.System;

public static class PhysicalMemoryProvider
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    public static long? TryGetInstalledMemoryBytes()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Installed physical memory detection requires Windows.");
        }

        if (!GetPhysicallyInstalledSystemMemory(out var totalMemoryInKilobytes) ||
            totalMemoryInKilobytes > (ulong)(long.MaxValue / 1024))
        {
            return null;
        }

        return (long)totalMemoryInKilobytes * 1024;
    }
}
