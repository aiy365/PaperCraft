using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.Services.Reimbursement;

namespace PaperCraft.Tests.App;

public sealed class CalibrationImageRegistrationServiceTests
{
    [Fact]
    public void AreCornersValid_RejectsCrossedQuadrilateral()
    {
        var crossed = new[]
        {
            new System.Windows.Point(0, 0),
            new System.Windows.Point(1, 1),
            new System.Windows.Point(1, 0),
            new System.Windows.Point(0, 1),
        };

        Assert.True(CalibrationImageRegistrationService.AreCornersValid(
            [new(0, 0), new(1, 0), new(1, 1), new(0, 1)]));
        Assert.False(CalibrationImageRegistrationService.AreCornersValid(crossed));
    }

    [Fact]
    public void Rectify_MapsSelectedCornersToPaperAspectRatio()
    {
        var temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"papercraft-calibration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
        var imagePath = Path.Combine(temporaryDirectory, "source.png");
        try
        {
            SaveTestBitmap(imagePath);
            var reference = new CalibrationImageReference(
                imagePath,
                0,
                [new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);
            var service = new CalibrationImageRegistrationService();

            var result = service.Rectify(reference, 210, 110, outputWidth: 420);

            Assert.Equal(420, result.PixelWidth);
            Assert.Equal(220, result.PixelHeight);
            var pixel = new byte[4];
            result.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            Assert.True(pixel[2] > 240);
            Assert.True(pixel[1] < 15);
            Assert.True(pixel[0] < 15);
        }
        finally
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static void SaveTestBitmap(string path)
    {
        const int width = 4;
        const int height = 2;
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index + 3] = 255;
        }

        pixels[2] = 255;
        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
