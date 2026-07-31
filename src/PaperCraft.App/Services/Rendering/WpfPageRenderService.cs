using PaperCraft.Core;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Services.Rendering;

public sealed class WpfPageRenderService
{
    private const double DefaultRasterDpi = 300;

    public DrawingVisual RenderPage(
        PageSetup pageSetup,
        ProjectPage page,
        FitMode defaultFitMode,
        IReadOnlyDictionary<Guid, BitmapSource> assets)
    {
        ValidateInputs(pageSetup, page, defaultFitMode, assets);

        var pageSize = pageSetup.Paper.Size;
        var pageBounds = new Rect(
            0,
            0,
            UnitConversion.MillimetersToDip(pageSize.Width),
            UnitConversion.MillimetersToDip(pageSize.Height));
        var visual = CreateHighQualityVisual();

        using (var context = visual.RenderOpen())
        {
            context.PushClip(new RectangleGeometry(pageBounds));
            context.DrawRectangle(Brushes.White, null, pageBounds);
            foreach (var slot in page.Slots)
            {
                var slotBounds = ToDipRect(slot.Bounds);
                BitmapSource? image = null;
                if (slot.AssetId is { } assetId)
                {
                    assets.TryGetValue(assetId, out image);
                }

                DrawSlot(
                    context,
                    slotBounds,
                    image,
                    slot.FitModeOverride ?? defaultFitMode,
                    slot.RotationDegrees,
                    slot.Crop);
            }

            context.Pop();
        }

        return visual;
    }

    public byte[] RenderSlotPng(
        PageSetup pageSetup,
        ProjectPage page,
        int slotIndex,
        FitMode defaultFitMode,
        IReadOnlyDictionary<Guid, BitmapSource> assets,
        double outputDpi = DefaultRasterDpi)
    {
        ValidateInputs(pageSetup, page, defaultFitMode, assets);
        ValidateOutputDpi(outputDpi);

        var slot = FindSlot(page, slotIndex);
        var slotWidth = UnitConversion.MillimetersToDip(slot.Bounds.Width);
        var slotHeight = UnitConversion.MillimetersToDip(slot.Bounds.Height);
        var localBounds = new Rect(0, 0, slotWidth, slotHeight);
        BitmapSource? image = null;
        if (slot.AssetId is { } assetId)
        {
            assets.TryGetValue(assetId, out image);
        }

        var visual = CreateHighQualityVisual();
        using (var context = visual.RenderOpen())
        {
            DrawSlot(
                context,
                localBounds,
                image,
                slot.FitModeOverride ?? defaultFitMode,
                slot.RotationDegrees,
                slot.Crop);
        }

        var pixelWidth = ToPixelDimension(slotWidth, outputDpi);
        var pixelHeight = ToPixelDimension(slotHeight, outputDpi);
        var bitmap = new RenderTargetBitmap(
            pixelWidth,
            pixelHeight,
            outputDpi,
            outputDpi,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void DrawSlot(
        DrawingContext context,
        Rect slotBounds,
        BitmapSource? image,
        FitMode fitMode,
        int rotationDegrees,
        ImageCrop crop)
    {
        context.PushClip(new RectangleGeometry(slotBounds));
        context.DrawRectangle(Brushes.White, null, slotBounds);

        if (image is not null)
        {
            var placement = ImagePlacementCalculator.Calculate(
                slotBounds,
                image,
                fitMode,
                rotationDegrees,
                crop);

            if (placement.RotationDegrees != 0)
            {
                context.PushTransform(new RotateTransform(
                    placement.RotationDegrees,
                    placement.RotationCenter.X,
                    placement.RotationCenter.Y));
            }

            var brush = new ImageBrush(image)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = ImagePlacementCalculator.GetCropSourceRect(image, crop),
                Stretch = Stretch.Fill,
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            context.DrawRectangle(brush, null, placement.ImageDestination);

            if (placement.RotationDegrees != 0)
            {
                context.Pop();
            }
        }

        context.Pop();
    }

    private static DrawingVisual CreateHighQualityVisual()
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        return visual;
    }

    private static PageSlot FindSlot(ProjectPage page, int slotIndex)
    {
        if (slotIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        }

        foreach (var slot in page.Slots)
        {
            if (slot.Index == slotIndex)
            {
                return slot;
            }
        }

        throw new ArgumentOutOfRangeException(
            nameof(slotIndex),
            slotIndex,
            $"Page {page.Number} does not contain slot index {slotIndex}.");
    }

    private static Rect ToDipRect(RectMm bounds)
    {
        return new Rect(
            UnitConversion.MillimetersToDip(bounds.X),
            UnitConversion.MillimetersToDip(bounds.Y),
            UnitConversion.MillimetersToDip(bounds.Width),
            UnitConversion.MillimetersToDip(bounds.Height));
    }

    private static int ToPixelDimension(double dips, double dpi)
    {
        var pixels = Math.Ceiling(dips * dpi / UnitConversion.DipsPerInch);
        if (!double.IsFinite(pixels) || pixels > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dpi),
                dpi,
                "The requested raster size is too large.");
        }

        return Math.Max(1, checked((int)pixels));
    }

    private static void ValidateInputs(
        PageSetup pageSetup,
        ProjectPage page,
        FitMode defaultFitMode,
        IReadOnlyDictionary<Guid, BitmapSource> assets)
    {
        ArgumentNullException.ThrowIfNull(pageSetup);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(assets);

        if (!Enum.IsDefined(defaultFitMode))
        {
            throw new ArgumentOutOfRangeException(nameof(defaultFitMode));
        }
    }

    private static void ValidateOutputDpi(double outputDpi)
    {
        if (!double.IsFinite(outputDpi) || outputDpi <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(outputDpi),
                outputDpi,
                "Output DPI must be finite and greater than zero.");
        }
    }
}
