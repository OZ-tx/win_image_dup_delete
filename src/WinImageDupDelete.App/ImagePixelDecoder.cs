using Windows.Graphics.Imaging;
using Windows.Storage;

namespace WinImageDupDelete.App;

internal static class ImagePixelDecoder
{
    public static async Task<(uint Width, uint Height)> ReadDimensionsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = await StorageFile.GetFileFromPathAsync(path);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        cancellationToken.ThrowIfCancellationRequested();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        cancellationToken.ThrowIfCancellationRequested();
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
        {
            throw new IOException("画像の解像度が不正です。");
        }

        return (decoder.PixelWidth, decoder.PixelHeight);
    }

    public static async Task<byte[]> Decode32By32RgbaAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform
        {
            ScaledWidth = 32,
            ScaledHeight = 32,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        var pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Rgba8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage);
        cancellationToken.ThrowIfCancellationRequested();
        return pixelData.DetachPixelData();
    }
}
