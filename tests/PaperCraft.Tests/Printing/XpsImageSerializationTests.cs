using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using PaperCraft.App.Services.Importing;
using PaperCraft.App.Services.Printing;

namespace PaperCraft.Tests.Printing;

public sealed class XpsImageSerializationTests
{
    [Fact]
    public void Writer_PreservesDistinctStreamLoadedImagesAcrossPages() =>
        RunOnSta(WriterPreservesDistinctStreamLoadedImagesAcrossPages);

    private static void WriterPreservesDistinctStreamLoadedImagesAcrossPages()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "PaperCraft.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var images = new[]
            {
                CreateCachedImage(directory, "red.png", Colors.Red),
                CreateCachedImage(directory, "green.png", Colors.Green),
                CreateCachedImage(directory, "blue.png", Colors.Blue),
                CreateCachedImage(directory, "yellow.png", Colors.Yellow),
            };
            Assert.All(images, static image =>
            {
                Assert.InRange(image.DpiX, 299.9, 300.1);
                Assert.InRange(image.DpiY, 299.9, 300.1);
            });
            var renderedPages = new List<int>();
            var paginator = new CallbackDocumentPaginator(
                2,
                new Size(400, 200),
                new Rect(0, 0, 400, 200),
                context =>
                {
                    renderedPages.Add(context.PageIndex);
                    var visual = new DrawingVisual();
                    using var drawing = visual.RenderOpen();
                    drawing.DrawImage(
                        images[context.PageIndex * 2],
                        new Rect(0, 0, 200, 200));
                    drawing.DrawImage(
                        images[(context.PageIndex * 2) + 1],
                        new Rect(200, 0, 200, 200));
                    return visual;
                });

            var xpsPath = Path.Combine(directory, "distinct-images.xps");
            using (var document = new XpsDocument(xpsPath, FileAccess.ReadWrite))
            {
                var writer = XpsDocument.CreateXpsDocumentWriter(document);
                writer.Write(paginator);
            }

            Assert.Equal([0, 1], renderedPages);
            using var result = new XpsDocument(xpsPath, FileAccess.Read);
            var resultPaginator = result.GetFixedDocumentSequence().DocumentPaginator;
            Assert.Equal(2, resultPaginator.PageCount);
            AssertPageColors(resultPaginator.GetPage(0), Colors.Red, Colors.Green);
            AssertPageColors(resultPaginator.GetPage(1), Colors.Blue, Colors.Yellow);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static BitmapSource CreateCachedImage(
        string directory,
        string fileName,
        Color color)
    {
        const int width = 40;
        const int height = 40;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = color.B;
            pixels[offset + 1] = color.G;
            pixels[offset + 2] = color.R;
            pixels[offset + 3] = color.A;
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            300,
            300,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, ImageLoader.EncodePng(bitmap));
        return ImageLoader.LoadOriented(path);
    }

    private static void AssertPageColors(
        System.Windows.Documents.DocumentPage page,
        Color expectedLeft,
        Color expectedRight)
    {
        var rendered = new RenderTargetBitmap(
            400,
            200,
            96,
            96,
            PixelFormats.Pbgra32);
        rendered.Render(page.Visual);
        Assert.Equal(expectedLeft, ReadPixel(rendered, 100, 100));
        Assert.Equal(expectedRight, ReadPixel(rendered, 300, 100));
    }

    private static Color ReadPixel(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(failure)
                .Throw();
        }
    }
}
