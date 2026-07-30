using PaperCraft.Core;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Services.Rendering;

public readonly record struct ImagePlacement(
    Rect ImageDestination,
    Rect RenderedBounds,
    Point RotationCenter,
    int RotationDegrees);

public static class ImagePlacementCalculator
{
    public const double FallbackDpi = UnitConversion.DipsPerInch;

    private const double MinimumUsableDpi = 10;
    private const double MaximumUsableDpi = 2400;

    public static ImagePlacement Calculate(
        Rect slotBounds,
        BitmapSource image,
        FitMode fitMode,
        int rotationDegrees)
    {
        ArgumentNullException.ThrowIfNull(image);
        ValidateSlot(slotBounds);

        if (!Enum.IsDefined(fitMode))
        {
            throw new ArgumentOutOfRangeException(nameof(fitMode));
        }

        if (rotationDegrees is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rotationDegrees),
                "Rotation must be 0, 90, 180, or 270 degrees.");
        }

        var dpiX = GetUsableDpi(image.DpiX);
        var dpiY = GetUsableDpi(image.DpiY);
        var pixelWidth = GetUsablePixelDimension(image.PixelWidth, image.Width, dpiX);
        var pixelHeight = GetUsablePixelDimension(image.PixelHeight, image.Height, dpiY);
        var isQuarterTurn = rotationDegrees is 90 or 270;

        double renderedWidth;
        double renderedHeight;
        if (fitMode == FitMode.ActualSize)
        {
            var physicalWidth = pixelWidth * UnitConversion.DipsPerInch / dpiX;
            var physicalHeight = pixelHeight * UnitConversion.DipsPerInch / dpiY;
            renderedWidth = isQuarterTurn ? physicalHeight : physicalWidth;
            renderedHeight = isQuarterTurn ? physicalWidth : physicalHeight;
        }
        else
        {
            var rotatedPixelWidth = isQuarterTurn ? pixelHeight : pixelWidth;
            var rotatedPixelHeight = isQuarterTurn ? pixelWidth : pixelHeight;
            var scale = fitMode == FitMode.Cover
                ? Math.Max(slotBounds.Width / rotatedPixelWidth, slotBounds.Height / rotatedPixelHeight)
                : Math.Min(slotBounds.Width / rotatedPixelWidth, slotBounds.Height / rotatedPixelHeight);

            renderedWidth = rotatedPixelWidth * scale;
            renderedHeight = rotatedPixelHeight * scale;
        }

        var center = new Point(
            slotBounds.X + (slotBounds.Width / 2),
            slotBounds.Y + (slotBounds.Height / 2));
        var renderedBounds = CenteredRect(center, renderedWidth, renderedHeight);
        var destination = isQuarterTurn
            ? CenteredRect(center, renderedHeight, renderedWidth)
            : renderedBounds;

        return new ImagePlacement(
            destination,
            renderedBounds,
            center,
            rotationDegrees);
    }

    private static double GetUsableDpi(double dpi)
    {
        return double.IsFinite(dpi) && dpi is >= MinimumUsableDpi and <= MaximumUsableDpi
            ? dpi
            : FallbackDpi;
    }

    private static double GetUsablePixelDimension(
        int pixels,
        double logicalSize,
        double dpi)
    {
        if (pixels > 0)
        {
            return pixels;
        }

        if (double.IsFinite(logicalSize) && logicalSize > 0)
        {
            return logicalSize * dpi / UnitConversion.DipsPerInch;
        }

        return 1;
    }

    private static Rect CenteredRect(Point center, double width, double height)
    {
        return new Rect(
            center.X - (width / 2),
            center.Y - (height / 2),
            width,
            height);
    }

    private static void ValidateSlot(Rect slotBounds)
    {
        if (slotBounds.IsEmpty
            || !double.IsFinite(slotBounds.X)
            || !double.IsFinite(slotBounds.Y)
            || !double.IsFinite(slotBounds.Width)
            || !double.IsFinite(slotBounds.Height)
            || slotBounds.Width <= 0
            || slotBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slotBounds),
                slotBounds,
                "Slot bounds must be finite and have positive dimensions.");
        }
    }
}
