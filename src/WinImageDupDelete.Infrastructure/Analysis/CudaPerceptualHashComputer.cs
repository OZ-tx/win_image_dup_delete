using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Infrastructure.Analysis;

public sealed class CudaPerceptualHashComputer : IPerceptualHashComputer, IDisposable
{
    private const int ImageByteCount = 32 * 32 * 4;
    private const int HashCoefficientCount = 8 * 8;
    private const int TransformSize = 32;
    private const int HashSize = 8;
    private static readonly double[] HorizontalCosines = CreateCosineTable();
    private static readonly double[] VerticalCosines = CreateCosineTable();
    private readonly Context _context;
    private readonly Accelerator _accelerator;
    private readonly Action<Index1D, ArrayView<byte>, ArrayView<double>, ArrayView<double>, ArrayView<double>> _kernel;
    private bool _disposed;

    private CudaPerceptualHashComputer(Context context, Accelerator accelerator)
    {
        _context = context;
        _accelerator = accelerator;
        _kernel = accelerator.LoadAutoGroupedStreamKernel<
            Index1D,
            ArrayView<byte>,
            ArrayView<double>,
            ArrayView<double>,
            ArrayView<double>>(ComputeDctCoefficients);
    }

    public string BackendName => $"CUDA ({_accelerator.Name})";

    public static bool TryCreate(out CudaPerceptualHashComputer? computer, out string? unavailableReason)
    {
        Context? context = null;
        Accelerator? accelerator = null;
        try
        {
            context = Context.Create(builder => builder.Cuda());
            var devices = context.GetCudaDevices();
            if (devices.Count == 0)
            {
                context.Dispose();
                computer = null;
                unavailableReason = "CUDA対応GPUが見つかりません。";
                return false;
            }

            accelerator = devices[0].CreateAccelerator(context);
            computer = new CudaPerceptualHashComputer(context, accelerator);
            unavailableReason = null;
            return true;
        }
        catch (Exception exception) when (IsCudaUnavailableException(exception))
        {
            accelerator?.Dispose();
            context?.Dispose();
            computer = null;
            unavailableReason = exception.Message;
            return false;
        }
    }

    public ulong[] ComputeHashes(IReadOnlyList<byte[]> rgbaImages, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(rgbaImages);
        cancellationToken.ThrowIfCancellationRequested();
        if (rgbaImages.Count == 0)
        {
            return [];
        }

        var pixels = new byte[checked(rgbaImages.Count * ImageByteCount)];
        for (var index = 0; index < rgbaImages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(rgbaImages[index]);
            if (rgbaImages[index].Length != ImageByteCount)
            {
                throw new ArgumentException($"Each pixel buffer must contain exactly {ImageByteCount} bytes.", nameof(rgbaImages));
            }

            rgbaImages[index].CopyTo(pixels, index * ImageByteCount);
        }

        var coefficientCount = checked(rgbaImages.Count * HashCoefficientCount);
        using var pixelBuffer = _accelerator.Allocate1D(pixels);
        using var horizontalCosineBuffer = _accelerator.Allocate1D(HorizontalCosines);
        using var verticalCosineBuffer = _accelerator.Allocate1D(VerticalCosines);
        using var coefficientBuffer = _accelerator.Allocate1D<double>(coefficientCount);

        _kernel(
            coefficientCount,
            pixelBuffer.View,
            horizontalCosineBuffer.View,
            verticalCosineBuffer.View,
            coefficientBuffer.View);
        _accelerator.Synchronize();
        cancellationToken.ThrowIfCancellationRequested();

        var coefficients = coefficientBuffer.GetAsArray1D();
        var hashes = new ulong[rgbaImages.Count];
        for (var imageIndex = 0; imageIndex < rgbaImages.Count; imageIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hashes[imageIndex] = PerceptualHash.ComputeFromDctCoefficients(
                coefficients.AsSpan(imageIndex * HashCoefficientCount, HashCoefficientCount));
        }

        return hashes;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _accelerator.Dispose();
        _context.Dispose();
        _disposed = true;
    }

    private static void ComputeDctCoefficients(
        Index1D index,
        ArrayView<byte> rgbaPixels,
        ArrayView<double> horizontalCosines,
        ArrayView<double> verticalCosines,
        ArrayView<double> coefficients)
    {
        var coefficientIndex = index.X;
        var imageIndex = coefficientIndex / HashCoefficientCount;
        var localCoefficientIndex = coefficientIndex % HashCoefficientCount;
        var u = localCoefficientIndex % HashSize;
        var v = localCoefficientIndex / HashSize;
        var imageOffset = imageIndex * ImageByteCount;
        var coefficient = 0d;

        for (var y = 0; y < TransformSize; y++)
        {
            var verticalCosine = verticalCosines[(v * TransformSize) + y];
            for (var x = 0; x < TransformSize; x++)
            {
                var pixelOffset = imageOffset + (((y * TransformSize) + x) * 4);
                var luminance = (0.299 * rgbaPixels[pixelOffset]) +
                                (0.587 * rgbaPixels[pixelOffset + 1]) +
                                (0.114 * rgbaPixels[pixelOffset + 2]);
                coefficient += luminance * horizontalCosines[(u * TransformSize) + x] * verticalCosine;
            }
        }

        coefficients[coefficientIndex] = coefficient;
    }

    private static double[] CreateCosineTable()
    {
        var values = new double[HashSize * TransformSize];
        for (var frequency = 0; frequency < HashSize; frequency++)
        {
            for (var position = 0; position < TransformSize; position++)
            {
                values[(frequency * TransformSize) + position] =
                    Math.Cos(((2 * position + 1) * frequency * Math.PI) / (2 * TransformSize));
            }
        }

        return values;
    }

    private static bool IsCudaUnavailableException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is CudaException or DllNotFoundException or EntryPointNotFoundException or
                BadImageFormatException or PlatformNotSupportedException or NotSupportedException)
            {
                return true;
            }
        }

        return false;
    }
}
