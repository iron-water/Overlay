using System.IO;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DesktopOverlay.Native;

/// <summary>
/// Icon extraction + image-to-png conversion.
///
///   GetHighResIconAsync: pulls the largest thumbnail the shell can produce for a file
///     (StorageFile thumbnail), so app exe icons come out crisp instead of the 32px
///     ExtractAssociatedIcon fallback.
///
///   ConvertImageToPngAsync: decodes any image Windows can read (png/jpg/bmp/gif/tiff,
///     plus avif/heif/webp when the platform codec is installed) and re-encodes it as
///     a square png for use as a shortcut icon.
/// </summary>
internal static class IconService
{
    /// <summary>Returns the best icon/thumbnail the shell offers for <paramref name="path"/>.</summary>
    public static async Task<System.Drawing.Bitmap?> GetHighResIconAsync(string path, int size = 256)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var item = await StorageFile.GetFileFromPathAsync(path);
            var thumb = await item.GetThumbnailAsync(
                Windows.Storage.FileProperties.ThumbnailMode.SingleItem,
                (uint)size,
                Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);

            if (thumb is null || thumb.Size == 0)
            {
                return null;
            }

            using var stream = thumb.AsStreamForRead();
            return new System.Drawing.Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Saves a high-res bitmap for <paramref name="exePath"/> into
    /// <paramref name="outputDirectory"/> as png and returns the file path.
    /// </summary>
    public static async Task<string?> SaveExtractedIconAsync(
        string exePath,
        string outputDirectory,
        string outputNameStem,
        int size = 256)
    {
        var bitmap = await GetHighResIconAsync(exePath, size);
        if (bitmap is null)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(outputDirectory);
            var outputPath = Path.Combine(outputDirectory, outputNameStem + ".png");
            bitmap.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
            bitmap.Dispose();
            return outputPath;
        }
        catch
        {
            bitmap.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Decodes an image file of any codec Windows supports and writes a square png
    /// (center-cropped, scaled to <paramref name="size"/>) to
    /// <paramref name="outputDirectory"/>\<paramref name="outputNameStem"/>.png.
    /// Returns the saved path, or null if the codec isn't available / file unreadable.
    /// </summary>
    public static async Task<string?> ConvertImageToPngAsync(
        string sourceImagePath,
        string outputDirectory,
        string outputNameStem,
        int size = 256)
    {
        if (string.IsNullOrWhiteSpace(sourceImagePath) || !File.Exists(sourceImagePath))
        {
            return null;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(sourceImagePath);
            using IRandomAccessStream input = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(input);

            var sw = (int)decoder.PixelWidth;
            var sh = (int)decoder.PixelHeight;
            if (sw <= 0 || sh <= 0)
            {
                return null;
            }

            // Center-crop to square then scale.
            var side = Math.Min(sw, sh);
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)size,
                ScaledHeight = (uint)size,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds
                {
                    X = (uint)((sw - side) / 2),
                    Y = (uint)((sh - side) / 2),
                    Width = (uint)side,
                    Height = (uint)side,
                },
            };

            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            Directory.CreateDirectory(outputDirectory);
            var outputPath = Path.Combine(outputDirectory, outputNameStem + ".png");
            var folder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outFile = await folder.CreateFileAsync(
                outputNameStem + ".png",
                CreationCollisionOption.ReplaceExisting);

            using (var outStream = await outFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.PngEncoderId, outStream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)size,
                    (uint)size,
                    96, 96,
                    pixels.DetachPixelData());
                await encoder.FlushAsync();
            }

            return outputPath;
        }
        catch
        {
            return null;
        }
    }
}
