using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Services.Importing;

public static class ImageLoader
{
    public static BitmapSource LoadOriented(string path, int decodePixelWidth = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
        {
            throw new InvalidDataException("图片中没有可解码的帧。");
        }

        BitmapSource source = decoder.Frames[0];
        source = ApplyExifOrientation(source, decoder.Frames[0].Metadata as BitmapMetadata);
        if (decodePixelWidth > 0 && source.PixelWidth > decodePixelWidth)
        {
            var scale = (double)decodePixelWidth / source.PixelWidth;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }

        // BitmapFrame instances created by independent stream decoders can be
        // conflated by WPF's XPS serializer, causing every slot/page to reuse
        // the first decoded image. A pixel-backed copy gives each asset a
        // stable identity while preserving its pixel size and DPI.
        var isolated = new WriteableBitmap(source);
        isolated.Freeze();
        return isolated;
    }

    public static byte[] EncodePng(BitmapSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource ApplyExifOrientation(BitmapSource source, BitmapMetadata? metadata)
    {
        if (metadata is null)
        {
            return source;
        }

        ushort orientation;
        try
        {
            orientation = metadata.GetQuery("/app1/ifd/{ushort=274}") switch
            {
                ushort value => value,
                uint value => checked((ushort)value),
                _ => (ushort)1,
            };
        }
        catch (Exception exception) when (
            exception is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return source;
        }

        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup
            {
                Children = { new ScaleTransform(-1, 1), new RotateTransform(90) },
            },
            6 => new RotateTransform(90),
            7 => new TransformGroup
            {
                Children = { new ScaleTransform(-1, 1), new RotateTransform(270) },
            },
            8 => new RotateTransform(270),
            _ => null,
        };

        return transform is null ? source : new TransformedBitmap(source, transform);
    }
}
