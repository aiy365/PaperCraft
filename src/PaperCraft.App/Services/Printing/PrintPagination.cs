using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Printing;

public sealed record PrintPageContext(
    int PageIndex,
    Size PageSize,
    Rect PrintableArea);

public delegate Visual PrintPageRenderer(PrintPageContext context);

public static class PrintPageSelection
{
    public static IReadOnlyList<ProjectPage> SelectContentPages(
        IEnumerable<ProjectPage> pages,
        IEnumerable<int> selectedPageNumbers)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(selectedPageNumbers);

        var selected = selectedPageNumbers.ToHashSet();
        return pages
            .Where(page =>
                selected.Contains(page.Number) &&
                page.Slots.Any(static slot => slot.AssetId.HasValue))
            .OrderBy(static page => page.Number)
            .ToArray();
    }
}

public sealed class CallbackDocumentPaginator : DocumentPaginator
{
    private readonly int _pageCount;
    private readonly Rect _printableArea;
    private readonly PrintPageRenderer _renderer;
    private Size _pageSize;

    public CallbackDocumentPaginator(
        int pageCount,
        Size pageSize,
        Rect printableArea,
        PrintPageRenderer renderer)
    {
        if (pageCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageCount), pageCount, "Page count must be greater than zero.");
        }

        ValidatePageLayout(pageSize, printableArea);

        _pageCount = pageCount;
        _pageSize = pageSize;
        _printableArea = printableArea;
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    public override bool IsPageCountValid => true;

    public override int PageCount => _pageCount;

    public override Size PageSize
    {
        get => _pageSize;
        set
        {
            ValidatePageLayout(value, _printableArea);
            _pageSize = value;
        }
    }

    public override IDocumentPaginatorSource Source => null!;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= _pageCount)
        {
            return DocumentPage.Missing;
        }

        var visual = _renderer(new PrintPageContext(pageNumber, _pageSize, _printableArea))
            ?? throw new InvalidOperationException($"The page renderer returned no visual for page {pageNumber}.");

        return new DocumentPage(
            visual,
            _pageSize,
            new Rect(_pageSize),
            _printableArea);
    }

    private static void ValidatePageLayout(Size pageSize, Rect printableArea)
    {
        if (pageSize.IsEmpty
            || !double.IsFinite(pageSize.Width)
            || !double.IsFinite(pageSize.Height)
            || pageSize.Width <= 0
            || pageSize.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "Page size must be finite and greater than zero.");
        }

        if (printableArea.IsEmpty
            || !double.IsFinite(printableArea.X)
            || !double.IsFinite(printableArea.Y)
            || !double.IsFinite(printableArea.Width)
            || !double.IsFinite(printableArea.Height)
            || printableArea.X < 0
            || printableArea.Y < 0
            || printableArea.Width <= 0
            || printableArea.Height <= 0
            || printableArea.Right > pageSize.Width
            || printableArea.Bottom > pageSize.Height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(printableArea),
                printableArea,
                "Printable area must be finite, positive, and contained by the page.");
        }
    }
}
