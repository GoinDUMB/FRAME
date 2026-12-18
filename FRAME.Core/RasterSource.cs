using ImageMagick;

namespace FRAME.Core;

public sealed record EncodedImage(string Format, string Extension, string MediaType, byte[] Bytes)
{
    public long Size => Bytes.LongLength;
    public double ReductionFrom(long originalSize) => 100.0 * (1.0 - (double)Size / originalSize);

    public Task ExportAsync(string path) => LocalFile.WriteAsync(path, Bytes);
}

public sealed class RasterSource : IDisposable
{
    private const long MaxPixels = 50_000_000;
    private readonly MagickImage _pixels;

    private RasterSource(string path, MagickImage pixels, EncodedImage original)
    {
        Path = path;
        _pixels = pixels;
        Original = original;
    }

    public string Path { get; }
    public EncodedImage Original { get; }
    public int Width => checked((int)_pixels.Width);
    public int Height => checked((int)_pixels.Height);

    public static RasterSource Open(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(path);
        var format = DetectFormat(bytes);
        // В TIFF и анимированных форматах сравнивается первый кадр.
        var settings = new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = 1 };
        if (format == MagickFormat.Heic)
            settings.SetDefine(MagickFormat.Heic, "primary-image", "true");

        try
        {
            var info = new MagickImageInfo(bytes, settings);
            if ((long)info.Width * info.Height > MaxPixels)
                throw new InvalidDataException("Изображение превышает предел в 50 мегапикселей.");

            var pixels = new MagickImage(bytes, settings);
            try
            {
                pixels.AutoOrient();
                if (pixels.GetColorProfile() is not null)
                    pixels.TransformColorSpace(ColorProfiles.SRGB);
                else if (pixels.ColorSpace != ColorSpace.sRGB)
                    pixels.ColorSpace = ColorSpace.sRGB;

                return new RasterSource(path, pixels, CreateEncoded(format, bytes));
            }
            catch
            {
                pixels.Dispose();
                throw;
            }
        }
        catch (MagickException exception)
        {
            throw new InvalidDataException("Не удалось прочитать изображение. Проверьте формат и целостность файла.", exception);
        }
    }

    public byte[] CreateOriginalPreview()
    {
        using var preview = _pixels.Clone();
        return EncodePreview(preview);
    }

    public static byte[] CreateTiffPreview(EncodedImage encoded)
    {
        using var preview = new MagickImage(encoded.Bytes, MagickFormat.Tiff);
        return EncodePreview(preview);
    }

    private static byte[] EncodePreview(IMagickImage<ushort> preview)
    {
        preview.Depth = 8;
        preview.Strip();
        preview.Settings.SetDefine(MagickFormat.Png, "compression-level", "0");
        return preview.ToByteArray(MagickFormat.Png);
    }

    public EncodedImage Encode(VariantSettings variant)
    {
        variant.Validate();
        var format = variant.Format switch
        {
            OutputFormat.Jpeg => MagickFormat.Jpeg,
            OutputFormat.WebP => MagickFormat.WebP,
            OutputFormat.Tiff => MagickFormat.Tiff,
            _ => MagickFormat.Png
        };

        using var image = _pixels.Clone();
        var colorProfile = image.GetColorProfile();
        image.Strip();
        if (colorProfile is not null && colorProfile.ColorSpace == ColorSpace.sRGB)
            image.SetProfile(colorProfile);
        switch (variant.Format)
        {
            case OutputFormat.Png:
                image.Settings.SetDefine(format, "compression-level", variant.Level.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case OutputFormat.Tiff:
                image.Settings.Compression = CompressionMethod.Zip;
                // ImageMagick получает уровень ZIP делением Quality на 10.
                image.Quality = (uint)(variant.Level * 10);
                break;
            case OutputFormat.Jpeg:
                image.Quality = (uint)variant.Level;
                image.BackgroundColor = MagickColors.White;
                image.Alpha(AlphaAction.Remove);
                break;
            case OutputFormat.WebP:
                image.Quality = (uint)variant.Level;
                image.Settings.SetDefine(format, "lossless", "false");
                break;
        }
        return CreateEncoded(format, image.ToByteArray(format));
    }

    public void Dispose() => _pixels.Dispose();

    private static EncodedImage CreateEncoded(MagickFormat format, byte[] bytes) => format switch
    {
        MagickFormat.Jpeg => new("JPEG", "jpg", "image/jpeg", bytes),
        MagickFormat.Png => new("PNG", "png", "image/png", bytes),
        MagickFormat.Tiff => new("TIFF", "tiff", "image/tiff", bytes),
        MagickFormat.WebP => new("WebP", "webp", "image/webp", bytes),
        _ => new("HEIF / HEIC", "heic", "image/heic", bytes)
    };

    private static MagickFormat DetectFormat(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return MagickFormat.Png;
        if (bytes.StartsWith(new byte[] { 255, 216, 255 }))
            return MagickFormat.Jpeg;
        if (bytes.StartsWith("II*\0"u8) || bytes.StartsWith("MM\0*"u8) ||
            bytes.StartsWith("II+\0"u8) || bytes.StartsWith("MM\0+"u8))
            return MagickFormat.Tiff;
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return MagickFormat.WebP;
        if (bytes.Length >= 16 && bytes[4..8].SequenceEqual("ftyp"u8))
        {
            uint boxLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
            if (IsHeifBrand(bytes[8..12]))
                return MagickFormat.Heic;
            for (int offset = 16; offset <= Math.Min((long)boxLength, bytes.Length) - 4; offset += 4)
                if (IsHeifBrand(bytes.Slice(offset, 4)))
                    return MagickFormat.Heic;
        }
        throw new InvalidDataException("Поддерживаются изображения PNG, JPEG, TIFF, HEIF/HEIC и WebP.");
    }

    private static bool IsHeifBrand(ReadOnlySpan<byte> brand) =>
        brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) ||
        brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("hevx"u8) ||
        brand.SequenceEqual("heim"u8) || brand.SequenceEqual("heis"u8) ||
        brand.SequenceEqual("hevm"u8) || brand.SequenceEqual("hevs"u8) ||
        brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8);
}
