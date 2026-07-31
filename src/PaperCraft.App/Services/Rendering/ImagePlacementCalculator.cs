using PaperCraft.Core;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Services.Rendering;

public readonly record struct ImagePlacement(
    Rect ImageDestination,
    Rect RenderedBounds,
    Point RotationCenter,
    int RotationDegrees);

public enum CropEdge
{
    Left,
    Top,
    Right,
    Bottom,
}

public static class ImagePlacementCalculator
{
    public const double FallbackDpi = UnitConversion.DipsPerInch;

    private const double MinimumUsableDpi = 10;
    private const double MaximumUsableDpi = 2400;

    public static ImagePlacement Calculate(
        Rect slotBounds,
        BitmapSource image,
        FitMode fitMode,
        int rotationDegrees,
        ImageCrop crop = default)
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

        _ = new ImageCrop(crop.Left, crop.Top, crop.Right, crop.Bottom);
        var dpiX = GetUsableDpi(image.DpiX);
        var dpiY = GetUsableDpi(image.DpiY);
        var pixelWidth =
            GetUsablePixelDimension(image.PixelWidth, image.Width, dpiX) *
            (1 - crop.Left - crop.Right);
        var pixelHeight =
            GetUsablePixelDimension(image.PixelHeight, image.Height, dpiY) *
            (1 - crop.Top - crop.Bottom);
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

    public static Point? MapRenderedPointToImage(
        Rect slotBounds,
        BitmapSource image,
        FitMode fitMode,
        int rotationDegrees,
        Point renderedPoint,
        ImageCrop crop = default)
    {
        var placement = Calculate(
            slotBounds,
            image,
            fitMode,
            rotationDegrees,
            crop);
        var unrotatedPoint = RotateAround(
            renderedPoint,
            placement.RotationCenter,
            -placement.RotationDegrees);
        var destination = placement.ImageDestination;
        if (!destination.Contains(unrotatedPoint))
        {
            return null;
        }

        var horizontalRatio =
            (unrotatedPoint.X - destination.X) / destination.Width;
        var verticalRatio =
            (unrotatedPoint.Y - destination.Y) / destination.Height;
        var sourceRect = GetCropSourceRect(image, crop);
        return new Point(
            sourceRect.X + (Math.Clamp(horizontalRatio, 0, 1) * sourceRect.Width),
            sourceRect.Y + (Math.Clamp(verticalRatio, 0, 1) * sourceRect.Height));
    }

    public static Rect GetCropSourceRect(
        BitmapSource image,
        ImageCrop crop)
    {
        ArgumentNullException.ThrowIfNull(image);
        _ = new ImageCrop(crop.Left, crop.Top, crop.Right, crop.Bottom);
        return new Rect(
            image.Width * crop.Left,
            image.Height * crop.Top,
            image.Width * (1 - crop.Left - crop.Right),
            image.Height * (1 - crop.Top - crop.Bottom));
    }

    public static ImageCrop MapCropToDisplayed(
        ImageCrop crop,
        int rotationDegrees)
    {
        ValidateRotation(rotationDegrees);
        return rotationDegrees switch
        {
            0 => crop,
            90 => new ImageCrop(crop.Bottom, crop.Left, crop.Top, crop.Right),
            180 => new ImageCrop(crop.Right, crop.Bottom, crop.Left, crop.Top),
            270 => new ImageCrop(crop.Top, crop.Right, crop.Bottom, crop.Left),
            _ => throw new ArgumentOutOfRangeException(nameof(rotationDegrees)),
        };
    }

    public static ImageCrop SetDisplayedCropEdge(
        ImageCrop crop,
        CropEdge edge,
        double value,
        int rotationDegrees)
    {
        if (!Enum.IsDefined(edge))
        {
            throw new ArgumentOutOfRangeException(nameof(edge));
        }

        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        var displayed = MapCropToDisplayed(crop, rotationDegrees);
        const double minimumVisibleFraction = 0.05;
        var maximum = edge switch
        {
            CropEdge.Left => 1 - minimumVisibleFraction - displayed.Right,
            CropEdge.Top => 1 - minimumVisibleFraction - displayed.Bottom,
            CropEdge.Right => 1 - minimumVisibleFraction - displayed.Left,
            CropEdge.Bottom => 1 - minimumVisibleFraction - displayed.Top,
            _ => throw new ArgumentOutOfRangeException(nameof(edge)),
        };
        value = Math.Clamp(value, 0, Math.Max(0, maximum));
        displayed = edge switch
        {
            CropEdge.Left => new ImageCrop(
                value,
                displayed.Top,
                displayed.Right,
                displayed.Bottom),
            CropEdge.Top => new ImageCrop(
                displayed.Left,
                value,
                displayed.Right,
                displayed.Bottom),
            CropEdge.Right => new ImageCrop(
                displayed.Left,
                displayed.Top,
                value,
                displayed.Bottom),
            CropEdge.Bottom => new ImageCrop(
                displayed.Left,
                displayed.Top,
                displayed.Right,
                value),
            _ => throw new ArgumentOutOfRangeException(nameof(edge)),
        };

        return rotationDegrees switch
        {
            0 => displayed,
            90 => new ImageCrop(
                displayed.Top,
                displayed.Right,
                displayed.Bottom,
                displayed.Left),
            180 => new ImageCrop(
                displayed.Right,
                displayed.Bottom,
                displayed.Left,
                displayed.Top),
            270 => new ImageCrop(
                displayed.Bottom,
                displayed.Left,
                displayed.Top,
                displayed.Right),
            _ => throw new ArgumentOutOfRangeException(nameof(rotationDegrees)),
        };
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

    private static Point RotateAround(Point point, Point center, double degrees)
    {
        if (degrees == 0)
        {
            return point;
        }

        var radians = degrees * Math.PI / 180;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var offsetX = point.X - center.X;
        var offsetY = point.Y - center.Y;
        return new Point(
            center.X + (offsetX * cosine) - (offsetY * sine),
            center.Y + (offsetX * sine) + (offsetY * cosine));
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

    private static void ValidateRotation(int rotationDegrees)
    {
        if (rotationDegrees is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rotationDegrees),
                "Rotation must be 0, 90, 180, or 270 degrees.");
        }
    }
}
