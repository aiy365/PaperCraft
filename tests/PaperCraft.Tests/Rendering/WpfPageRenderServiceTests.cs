using PaperCraft.App.Services.Rendering;
using PaperCraft.Core;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PaperCraft.Tests.Rendering;

public sealed class WpfPageRenderServiceTests
{
    [Fact]
    public void RenderPage_CreatesOneWhiteBorderlessPageInDip()
    {
        var setup = CreateOneSlotSetup(25.4, 25.4);
        var page = new ProjectPage(1, GridCalculator.CalculateSlots(setup));

        var visual = new WpfPageRenderService().RenderPage(
            setup,
            page,
            FitMode.Contain,
            new Dictionary<Guid, BitmapSource>());
        var bitmap = RasterizeAtNinetySixDpi(visual, 96, 96);

        AssertPixel(bitmap, 0, 0, Colors.White);
        AssertPixel(bitmap, 48, 48, Colors.White);
        AssertPixel(bitmap, 95, 95, Colors.White);
    }

    [Fact]
    public void RenderSlotPng_ClipsCoverToSlotAndReturnsNonEmptyPng()
    {
        var setup = CreateOneSlotSetup(25.4, 25.4);
        var assetId = Guid.NewGuid();
        var slot = GridCalculator.CalculateSlots(setup)[0]
            .Assign(assetId)
            .WithPresentation(0, FitMode.Cover);
        var page = new ProjectPage(1, [slot]);
        var source = CreateSolidBitmap(200, 100, Colors.LimeGreen);

        var placement = ImagePlacementCalculator.Calculate(
            new System.Windows.Rect(0, 0, 96, 96),
            source,
            FitMode.Cover,
            rotationDegrees: 0);
        var png = new WpfPageRenderService().RenderSlotPng(
            setup,
            page,
            slotIndex: 0,
            FitMode.Contain,
            new Dictionary<Guid, BitmapSource> { [assetId] = source },
            outputDpi: 300);

        Assert.True(placement.RenderedBounds.Left < 0);
        Assert.True(placement.RenderedBounds.Right > 96);
        Assert.True(png.Length > 8);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);

        var bitmap = DecodePng(png);
        Assert.Equal(300, bitmap.PixelWidth);
        Assert.Equal(300, bitmap.PixelHeight);
        AssertPixel(bitmap, 0, 150, Colors.LimeGreen, tolerance: 2);
        AssertPixel(bitmap, 299, 150, Colors.LimeGreen, tolerance: 2);
    }

    [Fact]
    public void RenderSlotPng_ReturnsWhitePngForEmptySlot()
    {
        var setup = CreateOneSlotSetup(10, 10);
        var page = new ProjectPage(1, GridCalculator.CalculateSlots(setup));

        var png = new WpfPageRenderService().RenderSlotPng(
            setup,
            page,
            slotIndex: 0,
            FitMode.Contain,
            new Dictionary<Guid, BitmapSource>
            {
                [Guid.Empty] = CreateSolidBitmap(10, 10, Colors.Red),
            },
            outputDpi: 96);

        var bitmap = DecodePng(png);
        Assert.Equal(38, bitmap.PixelWidth);
        Assert.Equal(38, bitmap.PixelHeight);
        AssertPixel(bitmap, 19, 19, Colors.White);
    }

    [Fact]
    public void RenderPage_AppliesNonDestructiveCropBeforeFit()
    {
        var setup = CreateOneSlotSetup(25.4, 25.4);
        var assetId = Guid.NewGuid();
        var slot = GridCalculator.CalculateSlots(setup)[0]
            .Assign(assetId)
            .WithCrop(new ImageCrop(0.5, 0, 0, 0));
        var page = new ProjectPage(1, [slot]);
        var source = CreateSplitBitmap(
            width: 100,
            height: 100,
            Colors.Red,
            Colors.Blue);

        var visual = new WpfPageRenderService().RenderPage(
            setup,
            page,
            FitMode.Contain,
            new Dictionary<Guid, BitmapSource> { [assetId] = source });
        var bitmap = RasterizeAtNinetySixDpi(visual, 96, 96);

        AssertPixel(bitmap, 48, 48, Colors.Blue, tolerance: 2);
        AssertPixel(bitmap, 70, 48, Colors.Blue, tolerance: 2);
    }

    private static PageSetup CreateOneSlotSetup(double widthMm, double heightMm)
    {
        return new PageSetup(
            PaperDefinition.Custom(new SizeMm(widthMm, heightMm)),
            new GridDefinition(
                1,
                1,
                ThicknessMm.Zero,
                horizontalGap: 0,
                verticalGap: 0,
                LayoutAreaMode.FullSheet));
    }

    private static BitmapSource CreateSolidBitmap(int width, int height, Color color)
    {
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = color.B;
            pixels[index + 1] = color.G;
            pixels[index + 2] = color.R;
            pixels[index + 3] = color.A;
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            palette: null,
            pixels,
            stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource CreateSplitBitmap(
        int width,
        int height,
        Color left,
        Color right)
    {
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = x < width / 2 ? left : right;
                var index = (y * stride) + (x * 4);
                pixels[index] = color.B;
                pixels[index + 1] = color.G;
                pixels[index + 2] = color.R;
                pixels[index + 3] = color.A;
            }
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            palette: null,
            pixels,
            stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource DecodePng(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var bitmap = decoder.Frames[0];
        bitmap.Freeze();
        return bitmap;
    }

    private static RenderTargetBitmap RasterizeAtNinetySixDpi(
        Visual visual,
        int width,
        int height)
    {
        var bitmap = new RenderTargetBitmap(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void AssertPixel(
        BitmapSource source,
        int x,
        int y,
        Color expected,
        byte tolerance = 0)
    {
        var converted = new FormatConvertedBitmap(
            source,
            PixelFormats.Bgra32,
            destinationPalette: null,
            alphaThreshold: 0);
        var pixel = new byte[4];
        converted.CopyPixels(
            new System.Windows.Int32Rect(x, y, 1, 1),
            pixel,
            stride: 4,
            offset: 0);

        Assert.InRange(pixel[0], Math.Max(0, expected.B - tolerance), Math.Min(255, expected.B + tolerance));
        Assert.InRange(pixel[1], Math.Max(0, expected.G - tolerance), Math.Min(255, expected.G + tolerance));
        Assert.InRange(pixel[2], Math.Max(0, expected.R - tolerance), Math.Min(255, expected.R + tolerance));
        Assert.InRange(pixel[3], Math.Max(0, expected.A - tolerance), Math.Min(255, expected.A + tolerance));
    }
}
