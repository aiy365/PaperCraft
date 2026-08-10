using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Reimbursement;

public sealed record ReimbursementEvidencePrintOutcome(
    bool IsSubmittedToQueue,
    string Message,
    int PrintedEvidenceCount,
    int MissingEvidenceCount);

public sealed record ReimbursementEvidencePrintItem(
    string Path,
    string Title);

public sealed class ReimbursementEvidencePrintService
{
    private const double PageWidthMillimeters = 297;
    private const double PageHeightMillimeters = 210;
    private const double MarginMillimeters = 8;
    private const double GapMillimeters = 5;
    private const double HeaderHeightMillimeters = 8;

    private readonly WpfPrintTicketService _ticketService;
    private readonly WpfPrintJobService _jobService;
    private readonly WpfPrinterCatalog _printerCatalog;

    public ReimbursementEvidencePrintService()
        : this(new WpfPrintTicketService(), new WpfPrintJobService(), new WpfPrinterCatalog())
    {
    }

    public ReimbursementEvidencePrintService(
        WpfPrintTicketService ticketService,
        WpfPrintJobService jobService,
        WpfPrinterCatalog printerCatalog)
    {
        _ticketService = ticketService ?? throw new ArgumentNullException(nameof(ticketService));
        _jobService = jobService ?? throw new ArgumentNullException(nameof(jobService));
        _printerCatalog = printerCatalog ?? throw new ArgumentNullException(nameof(printerCatalog));
    }

    public async Task<ReimbursementEvidencePrintOutcome> SubmitAsync(
        string printerName,
        IReadOnlyList<ReimbursementEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(entries);

        var items = CreatePrintItems(entries, out var missingCount);
        if (items.Count == 0)
        {
            return new ReimbursementEvidencePrintOutcome(
                false,
                "所选报销单没有可读取的归档凭证图片。",
                0,
                missingCount);
        }

        var request = new PrintTicketRequest
        {
            PaperSizeName = PageMediaSizeName.ISOA4,
            Orientation = System.Printing.PageOrientation.Landscape,
            Duplex = Duplexing.OneSided,
            Copies = 1,
        };
        var ticketResult = _ticketService.Build(printerName, request);
        if (!ticketResult.IsReady || ticketResult.Ticket is null)
        {
            return Failure(ticketResult.Error ?? "凭证打印机驱动拒绝了 A4 横向单面设置。", missingCount);
        }

        var capabilitiesResult = _printerCatalog.GetCapabilities(printerName, ticketResult.Ticket);
        if (!capabilitiesResult.IsSuccess || capabilitiesResult.Value is null)
        {
            return Failure(capabilitiesResult.Error ?? "打印机没有返回凭证打印的可打印区域。", missingCount);
        }

        var capabilities = capabilitiesResult.Value;
        var resolution = PrintQualitySelector.SelectHighestResolution(capabilities.PageResolutions);
        var quality = PrintQualitySelector.SelectBestOutputQuality(capabilities.OutputQualities);
        if (resolution is not null || quality is not null)
        {
            request = request with { Resolution = resolution, OutputQuality = quality };
            ticketResult = _ticketService.Build(printerName, request);
            if (!ticketResult.IsReady || ticketResult.Ticket is null)
            {
                return Failure(ticketResult.Error ?? "打印机驱动拒绝了凭证的高质量设置。", missingCount);
            }

            capabilitiesResult = _printerCatalog.GetCapabilities(printerName, ticketResult.Ticket);
            if (!capabilitiesResult.IsSuccess || capabilitiesResult.Value is null)
            {
                return Failure(capabilitiesResult.Error ?? "打印机没有返回高质量票据的可打印区域。", missingCount);
            }
            capabilities = capabilitiesResult.Value;
        }

        var fallbackSize = new Size(
            UnitConversion.MillimetersToDip(PageWidthMillimeters),
            UnitConversion.MillimetersToDip(PageHeightMillimeters));
        var pageSize = new Size(
            capabilities.OrientedPageWidth is > 0 ? capabilities.OrientedPageWidth.Value : fallbackSize.Width,
            capabilities.OrientedPageHeight is > 0 ? capabilities.OrientedPageHeight.Value : fallbackSize.Height);
        var printable = capabilities.PrintableArea is { } area
            ? new Rect(area.OriginX, area.OriginY, area.Width, area.Height)
            : new Rect(pageSize);
        if (printable.Right > pageSize.Width || printable.Bottom > pageSize.Height)
        {
            printable.Intersect(new Rect(pageSize));
        }

        var pages = items.Chunk(2).Select(static chunk => chunk.ToArray()).ToArray();
        var paginator = new CallbackDocumentPaginator(
            pages.Length,
            pageSize,
            printable,
            context => RenderPage(pages[context.PageIndex], context.PageSize, context.PrintableArea));
        var submission = await _jobService
            .SubmitAsync(printerName, ticketResult.Ticket, paginator, cancellationToken)
            .ConfigureAwait(false);
        var message = submission.Message;
        if (submission.IsSubmittedToQueue && missingCount > 0)
        {
            message += $" 另有 {missingCount} 项没有可读取的归档凭证，已跳过。";
        }

        return new ReimbursementEvidencePrintOutcome(
            submission.IsSubmittedToQueue,
            message,
            submission.IsSubmittedToQueue ? items.Count : 0,
            missingCount);
    }

    public static IReadOnlyList<ReimbursementEvidencePrintItem> CreatePrintItems(
        IReadOnlyList<ReimbursementEntry> entries,
        out int missingCount)
    {
        ArgumentNullException.ThrowIfNull(entries);
        missingCount = entries.Count(entry =>
            string.IsNullOrWhiteSpace(entry.ArchivedEvidencePath) ||
            !File.Exists(entry.ArchivedEvidencePath));
        return entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ArchivedEvidencePath) && File.Exists(entry.ArchivedEvidencePath))
            .GroupBy(entry => Path.GetFullPath(entry.ArchivedEvidencePath!), StringComparer.OrdinalIgnoreCase)
            .Select(group => new ReimbursementEvidencePrintItem(
                group.Key,
                $"凭证 {string.Join(" ", group.OrderBy(static entry => entry.Number).Select(static entry => $"n{entry.Number:D4}"))} · " +
                string.Join(" / ", group.Select(ReimbursementBatchRowViewModel.ResolveDateText).Distinct()) + " · " +
                string.Join("；", group.Select(static entry => entry.Summary).Distinct())))
            .ToArray();
    }

    private static Visual RenderPage(
        IReadOnlyList<ReimbursementEvidencePrintItem> items,
        Size pageSize,
        Rect printableArea)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using var context = visual.RenderOpen();
        context.DrawRectangle(Brushes.White, null, new Rect(pageSize));

        var margin = UnitConversion.MillimetersToDip(MarginMillimeters);
        var gap = UnitConversion.MillimetersToDip(GapMillimeters);
        var headerHeight = UnitConversion.MillimetersToDip(HeaderHeightMillimeters);
        var contentBounds = new Rect(
            printableArea.X + margin,
            printableArea.Y + margin,
            Math.Max(1, printableArea.Width - (2 * margin)),
            Math.Max(1, printableArea.Height - (2 * margin)));
        var cellWidth = (contentBounds.Width - gap) / 2;
        var typeface = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        for (var index = 0; index < items.Count; index++)
        {
            var cell = new Rect(
                contentBounds.X + (index * (cellWidth + gap)),
                contentBounds.Y,
                cellWidth,
                contentBounds.Height);
            context.DrawRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(203, 213, 225)), 0.8), cell);
            var title = new FormattedText(
                items[index].Title,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                10,
                new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                1)
            {
                MaxTextWidth = Math.Max(1, cell.Width - 12),
                MaxTextHeight = headerHeight,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(title, new Point(cell.X + 6, cell.Y + 4));

            var image = LoadBitmap(items[index].Path);
            var imageBounds = new Rect(
                cell.X + 6,
                cell.Y + headerHeight,
                Math.Max(1, cell.Width - 12),
                Math.Max(1, cell.Height - headerHeight - 6));
            context.DrawImage(image, Contain(image.PixelWidth, image.PixelHeight, imageBounds));
        }

        return visual;
    }

    private static BitmapSource LoadBitmap(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        return frame;
    }

    private static Rect Contain(double width, double height, Rect bounds)
    {
        var scale = Math.Min(bounds.Width / width, bounds.Height / height);
        var targetWidth = width * scale;
        var targetHeight = height * scale;
        return new Rect(
            bounds.X + ((bounds.Width - targetWidth) / 2),
            bounds.Y + ((bounds.Height - targetHeight) / 2),
            targetWidth,
            targetHeight);
    }

    private static ReimbursementEvidencePrintOutcome Failure(string message, int missingCount) =>
        new(false, message, 0, missingCount);
}
