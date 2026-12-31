using System.Numerics;

namespace WinImageDupDelete.Core.Analysis;

public static class PerceptualHash
{
    private const int TransformSize = 32;
    private const int HashSize = 8;

    public static ulong Compute(ReadOnlySpan<byte> rgbaPixels, int width, int height)
    {
        if (width != TransformSize || height != TransformSize)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Pixel data must be {TransformSize}x{TransformSize}.");
        }

        if (rgbaPixels.Length != width * height * 4)
        {
            throw new ArgumentException("The RGBA pixel data length does not match the specified dimensions.", nameof(rgbaPixels));
        }

        Span<double> coefficients = stackalloc double[HashSize * HashSize];
        for (var v = 0; v < HashSize; v++)
        {
            for (var u = 0; u < HashSize; u++)
            {
                var coefficient = 0d;
                for (var y = 0; y < TransformSize; y++)
                {
                    var verticalCosine = Math.Cos(((2 * y + 1) * v * Math.PI) / (2 * TransformSize));
                    for (var x = 0; x < TransformSize; x++)
                    {
                        var pixelOffset = ((y * TransformSize) + x) * 4;
                        var luminance = (0.299 * rgbaPixels[pixelOffset]) +
                                        (0.587 * rgbaPixels[pixelOffset + 1]) +
                                        (0.114 * rgbaPixels[pixelOffset + 2]);
                        coefficient += luminance * Math.Cos(((2 * x + 1) * u * Math.PI) / (2 * TransformSize)) * verticalCosine;
                    }
                }

                coefficients[(v * HashSize) + u] = coefficient;
            }
        }

        return ComputeFromDctCoefficients(coefficients);
    }

    public static ulong ComputeFromDctCoefficients(ReadOnlySpan<double> coefficients)
    {
        if (coefficients.Length != HashSize * HashSize)
        {
            throw new ArgumentException($"Exactly {HashSize * HashSize} DCT coefficients are required.", nameof(coefficients));
        }

        Span<double> roundedCoefficients = stackalloc double[HashSize * HashSize];
        for (var index = 0; index < coefficients.Length; index++)
        {
            roundedCoefficients[index] = Math.Round(coefficients[index], 6, MidpointRounding.ToEven);
        }

        Span<double> medianValues = stackalloc double[HashSize * HashSize - 1];
        roundedCoefficients[1..].CopyTo(medianValues);
        medianValues.Sort();
        var median = medianValues[medianValues.Length / 2];

        ulong hash = 0;
        for (var index = 0; index < roundedCoefficients.Length; index++)
        {
            if (roundedCoefficients[index] > median)
            {
                hash |= 1UL << index;
            }
        }

        return hash;
    }

    public static int GetHammingDistance(ulong left, ulong right)
    {
        return BitOperations.PopCount(left ^ right);
    }
}
