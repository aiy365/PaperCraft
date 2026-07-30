using System.IO;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PaperCraft.App.Services.Importing;

public sealed class PdfPageRenderer
{
    public async Task<int> GetPageCountAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        var document = await LoadDocumentAsync(path, cancellationToken);
        return checked((int)document.PageCount);
    }

    public async Task<BitmapSource> RenderThumbnailAsync(
        string path,
        int pageNumber,
        uint destinationWidth = 900,
        CancellationToken cancellationToken = default)
    {
        var bytes = await RenderPngAsync(
            path,
            pageNumber,
            destinationWidth,
            destinationHeight: 0,
            cancellationToken);
        using var stream = new MemoryStream(bytes, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public async Task<byte[]> RenderPngAsync(
        string path,
        int pageNumber,
        uint destinationWidth,
        uint destinationHeight,
        CancellationToken cancellationToken = default)
    {
        if (pageNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }

        var document = await LoadDocumentAsync(path, cancellationToken);
        if ((uint)pageNumber > document.PageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }

        using var page = document.GetPage((uint)(pageNumber - 1));
        using var output = new InMemoryRandomAccessStream();
        PdfPageRenderOptions? options = null;
        if (destinationWidth > 0 || destinationHeight > 0)
        {
            options = new PdfPageRenderOptions
            {
                DestinationWidth = destinationWidth,
                DestinationHeight = destinationHeight,
            };
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (options is null)
        {
            await page.RenderToStreamAsync(output).AsTask(cancellationToken);
        }
        else
        {
            await page.RenderToStreamAsync(output, options).AsTask(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        output.Seek(0);
        using var reader = new DataReader(output.GetInputStreamAt(0));
        var length = checked((uint)output.Size);
        await reader.LoadAsync(length).AsTask(cancellationToken);
        var bytes = new byte[length];
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static async Task<PdfDocument> LoadDocumentAsync(
        string path,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(cancellationToken);
        try
        {
            return await PdfDocument.LoadFromFileAsync(file).AsTask(cancellationToken);
        }
        catch (Exception exception)
        {
            throw new InvalidDataException(
                "无法打开 PDF。纸匠 v1 不支持加密或损坏的 PDF。",
                exception);
        }
    }
}
