using WinImageDupDelete.Infrastructure.System;

namespace WinImageDupDelete.Tests;

public sealed class PhysicalMemoryProviderTests
{
    [Fact]
    public void GetCurrentSnapshot_ReportsProcessAndAvailableMemoryOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(PhysicalMemoryProvider.GetCurrentSnapshot);
            return;
        }
        var snapshot = PhysicalMemoryProvider.GetCurrentSnapshot();
        Assert.True(snapshot.PrivateBytes > 0);
        Assert.True(snapshot.AvailablePhysicalBytes > 0);
        var installed = PhysicalMemoryProvider.TryGetInstalledMemoryBytes();
        if (installed is > 0)
        {
            Assert.InRange(snapshot.AvailablePhysicalBytes, 1, installed.Value);
        }
    }
}
