using WinImageDupDelete.Core.Analysis;
using WinImageDupDelete.Infrastructure.Analysis;
using Xunit.Sdk;

namespace WinImageDupDelete.Tests;

public sealed class CudaPerceptualHashComputerTests
{
    [Fact]
    [Trait("Category", "RequiresCuda")]
    public void ComputeHashes_MatchesCpuBackendOnCudaDevice()
    {
        if (!CudaPerceptualHashComputer.TryCreate(out var cudaComputer, out var unavailableReason))
        {
            throw SkipException.ForSkip($"CUDA hardware is unavailable: {unavailableReason}");
        }

        using (cudaComputer!)
        {
            var images = new[]
            {
                CreateImage((x, y) => x < 16 ? (byte)0 : (byte)255),
                CreateImage((x, y) => y < 16 ? (byte)0 : (byte)255),
                CreateImage((x, y) => (x + y) % 2 == 0 ? (byte)32 : (byte)224),
                CreateImage((x, y) => (byte)((x * 7 + y * 11) % 256)),
                CreateRandomColorImage(104),
                CreateRandomImage(42),
                CreateRandomImage(991),
                CreateRandomImage(2026)
            };
            var expected = new CpuPerceptualHashComputer().ComputeHashes(images);
            var actual = cudaComputer!.ComputeHashes(images);

            Assert.Equal(expected, actual);
        }
    }

    private static byte[] CreateRandomImage(int seed)
    {
        var random = new Random(seed);
        return CreateImage((_, _) => (byte)random.Next(256));
    }

    private static byte[] CreateRandomColorImage(int seed)
    {
        var random = new Random(seed);
        var pixels = new byte[32 * 32 * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = (byte)random.Next(256);
            pixels[offset + 1] = (byte)random.Next(256);
            pixels[offset + 2] = (byte)random.Next(256);
            pixels[offset + 3] = 255;
        }

        return pixels;
    }

    private static byte[] CreateImage(Func<int, int, byte> luminanceAt)
    {
        var pixels = new byte[32 * 32 * 4];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var luminance = luminanceAt(x, y);
                var offset = ((y * 32) + x) * 4;
                pixels[offset] = luminance;
                pixels[offset + 1] = luminance;
                pixels[offset + 2] = luminance;
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }
}
