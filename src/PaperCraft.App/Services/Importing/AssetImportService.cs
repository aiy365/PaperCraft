using System.IO;
using System.Windows.Media.Imaging;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Importing;

public sealed record WorkingAsset(
    ProjectAsset Asset,
    string CachedSourcePath,
    BitmapSource Thumbnail,
    string DisplayName);

public sealed record AssetImportFailure(string Path, string Message);

public sealed record AssetImportResult(
    IReadOnlyList<WorkingAsset> Assets,
    IReadOnlyList<AssetImportFailure> Failures);

public sealed class AssetImportService(PdfPageRenderer pdfRenderer)
{
    private static readonly HashSet<string> ImageExtensions = new(
        [".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".webp"],
        StringComparer.OrdinalIgnoreCase);

    private readonly PdfPageRenderer _pdfRenderer =
        pdfRenderer ?? throw new ArgumentNullException(nameof(pdfRenderer));

    public static bool IsSupportedFile(string path)
    {
        var extension = Path.GetExtension(path);
        return ImageExtensions.Contains(extension) ||
               string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<AssetImportResult> ImportAsync(
        IEnumerable<string> paths,
        string cacheDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        Directory.CreateDirectory(cacheDirectory);

        var assets = new List<WorkingAsset>();
        var failures = new List<AssetImportFailure>();
        foreach (var path in paths.Where(static path => !string.IsNullOrWhiteSpace(path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("文件不存在。", path);
                }

                if (!IsSupportedFile(path))
                {
                    throw new NotSupportedException($"不支持 {Path.GetExtension(path)} 格式。");
                }

                var fullPath = Path.GetFullPath(path);
                var sourceFileId = Guid.NewGuid();
                var extension = Path.GetExtension(fullPath).ToLowerInvariant();
                var cachedPath = Path.Combine(cacheDirectory, $"{sourceFileId:N}{extension}");
                File.Copy(fullPath, cachedPath, overwrite: false);
                var packagePath = $"assets/{sourceFileId:N}{extension}";

                if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var pageCount = await _pdfRenderer.GetPageCountAsync(cachedPath, cancellationToken);
                    for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var thumbnail = await _pdfRenderer.RenderThumbnailAsync(
                            cachedPath,
                            pageNumber,
                            cancellationToken: cancellationToken);
                        var asset = new ProjectAsset(
                            Guid.NewGuid(),
                            sourceFileId,
                            fullPath,
                            packagePath,
                            AssetKind.PdfPage,
                            new PdfPageInfo(pageNumber, pageCount));
                        assets.Add(new WorkingAsset(
                            asset,
                            cachedPath,
                            thumbnail,
                            $"{Path.GetFileName(fullPath)} · 第 {pageNumber}/{pageCount} 页"));
                    }
                }
                else
                {
                    var thumbnail = ImageLoader.LoadOriented(cachedPath, decodePixelWidth: 1400);
                    var asset = new ProjectAsset(
                        Guid.NewGuid(),
                        sourceFileId,
                        fullPath,
                        packagePath,
                        AssetKind.Image);
                    assets.Add(new WorkingAsset(asset, cachedPath, thumbnail, Path.GetFileName(fullPath)));
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or
                InvalidDataException or NotSupportedException or ArgumentException)
            {
                failures.Add(new AssetImportFailure(path, exception.Message));
            }
        }

        return new AssetImportResult(assets, failures);
    }
}
