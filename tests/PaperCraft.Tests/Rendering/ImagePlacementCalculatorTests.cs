using PaperCraft.App.Services.Rendering;
using PaperCraft.Core;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PaperCraft.Tests.Rendering;

public sealed class ImagePlacementCalculatorTests
{
    [Theory]
    [InlineData(FitMode.Contain, 100, 100)]
    [InlineData(FitMode.Cover, 200, 200)]
    [InlineData(FitMode.ActualSize, 50, 50)]
    public void Calculate_AppliesRequestedFitMode(
        FitMode fitMode,
        double expectedWidth,
        double expectedHeight)
    {
        var image = CreateSolidBitmap(100, 100, 192, Colors.Green);

        var placement = ImagePlacementCalculator.Calculate(
            new Rect(0, 0, 200, 100),
            image,
            fitMode,
            rotationDegrees: 0);

        Assert.Equal(expectedWidth, placement.RenderedBounds.Width, precision: 6);
        Assert.Equal(expectedHeight, placement.RenderedBounds.Height, precision: 6);
        Assert.Equal(new Point(100, 50), placement.RotationCenter);
    }

    [Fact]
    public void Calculate_SwapsRenderedFootprintForQuarterTurn()
    {
        var image = CreateSolidBitmap(200, 100, 96, Colors.Blue);

        var placement = ImagePlacementCalculator.Calculate(
            new Rect(0, 0, 300, 300),
            image,
            FitMode.Contain,
            rotationDegrees: 90);

        Assert.Equal(150, placement.RenderedBounds.Width, precision: 6);
        Assert.Equal(300, placement.RenderedBounds.Height, precision: 6);
        Assert.Equal(300, placement.ImageDestination.Width, precision: 6);
        Assert.Equal(150, placement.ImageDestination.Height, precision: 6);
        Assert.Equal(90, placement.RotationDegrees);
    }

    [Fact]
    public void Calculate_UsesNinetySixDpiFallbackForUnusableMetadata()
    {
        var image = CreateSolidBitmap(100, 50, 5000, Colors.Red);

        var placement = ImagePlacementCalculator.Calculate(
            new Rect(0, 0, 400, 400),
            image,
            FitMode.ActualSize,
            rotationDegrees: 0);

        Assert.Equal(100, placement.RenderedBounds.Width, precision: 6);
        Assert.Equal(50, placement.RenderedBounds.Height, precision: 6);
    }

    [Fact]
    public void MapRenderedPointToImage_ReturnsSourceCoordinateAfterRotation()
    {
        var image = CreateSolidBitmap(200, 100, 96, Colors.Blue);

        var sourcePoint = ImagePlacementCalculator.MapRenderedPointToImage(
            new Rect(0, 0, 300, 300),
            image,
            FitMode.Contain,
            rotationDegrees: 90,
            new Point(150, 150));

        Assert.NotNull(sourcePoint);
        Assert.Equal(100, sourcePoint.Value.X, precision: 6);
        Assert.Equal(50, sourcePoint.Value.Y, precision: 6);
    }

    [Fact]
    public void MapRenderedPointToImage_IgnoresContainModeLetterbox()
    {
        var image = CreateSolidBitmap(200, 100, 96, Colors.Blue);

        var sourcePoint = ImagePlacementCalculator.MapRenderedPointToImage(
            new Rect(0, 0, 300, 300),
            image,
            FitMode.Contain,
            rotationDegrees: 0,
            new Point(150, 20));

        Assert.Null(sourcePoint);
    }

    [Fact]
    public void Crop_ChangesPlacementAndMapsMagnifierIntoVisibleSourceOnly()
    {
        var image = CreateSolidBitmap(200, 100, 96, Colors.Blue);
        var crop = new ImageCrop(0.25, 0.1, 0.25, 0.1);

        var sourceRect = ImagePlacementCalculator.GetCropSourceRect(image, crop);
        var sourcePoint = ImagePlacementCalculator.MapRenderedPointToImage(
            new Rect(0, 0, 200, 160),
            image,
            FitMode.Contain,
            rotationDegrees: 0,
            new Point(100, 80),
            crop);

        Assert.Equal(new Rect(50, 10, 100, 80), sourceRect);
        Assert.NotNull(sourcePoint);
        Assert.Equal(100, sourcePoint.Value.X, precision: 6);
        Assert.Equal(50, sourcePoint.Value.Y, precision: 6);
    }

    [Fact]
    public void SetDisplayedCropEdge_MapsThroughRotationAndKeepsVisibleRegion()
    {
        var crop = ImagePlacementCalculator.SetDisplayedCropEdge(
            default,
            CropEdge.Left,
            value: 0.2,
            rotationDegrees: 90);

        Assert.Equal(0.2, crop.Bottom, precision: 8);
        Assert.Equal(0, crop.Left);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImageCrop(0.95, 0, 0.05, 0));
    }

    private static BitmapSource CreateSolidBitmap(
        int width,
        int height,
        double dpi,
        Color color)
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
            dpi,
            dpi,
            PixelFormats.Bgra32,
            palette: null,
            pixels,
            stride);
        bitmap.Freeze();
        return bitmap;
    }
}
