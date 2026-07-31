using PaperCraft.App.Services.Printing;
using PaperCraft.Core;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PaperCraft.Tests.Printing;

public sealed class CallbackDocumentPaginatorTests
{
    [Fact]
    public void SelectContentPages_SkipsBlankPagesWithinRequestedRange()
    {
        var assetId = Guid.NewGuid();
        var emptySlot = new PageSlot(
            0,
            0,
            0,
            new RectMm(0, 0, 10, 10));
        var filledSlot = emptySlot.Assign(assetId);
        var pages = new[]
        {
            new ProjectPage(1, [emptySlot]),
            new ProjectPage(2, [filledSlot]),
            new ProjectPage(3, [filledSlot]),
        };

        var selected = PrintPageSelection.SelectContentPages(pages, [1, 2]);

        var page = Assert.Single(selected);
        Assert.Equal(2, page.Number);
    }

    [Fact]
    public void GetPage_RendersRequestedPageWithDriverLayout()
    {
        PrintPageContext? renderedContext = null;
        var expectedVisual = new DrawingVisual();
        var paginator = new CallbackDocumentPaginator(
            3,
            new Size(800, 1100),
            new Rect(20, 30, 760, 1040),
            context =>
            {
                renderedContext = context;
                return expectedVisual;
            });

        var page = paginator.GetPage(1);

        Assert.Same(expectedVisual, page.Visual);
        Assert.NotNull(renderedContext);
        Assert.Equal(1, renderedContext.PageIndex);
        Assert.Equal(new Size(800, 1100), renderedContext.PageSize);
        Assert.Equal(new Rect(20, 30, 760, 1040), renderedContext.PrintableArea);
        Assert.Equal(new Rect(20, 30, 760, 1040), page.ContentBox);
    }

    [Fact]
    public void GetPage_ReturnsMissingWithoutRendering_WhenIndexIsOutsideDocument()
    {
        var renderCount = 0;
        var paginator = new CallbackDocumentPaginator(
            1,
            new Size(800, 1100),
            new Rect(0, 0, 800, 1100),
            _ =>
            {
                renderCount++;
                return new DrawingVisual();
            });

        var page = paginator.GetPage(2);

        Assert.Same(DocumentPage.Missing, page);
        Assert.Equal(0, renderCount);
    }

    [Fact]
    public void Constructor_RejectsPrintableAreaOutsidePage()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new CallbackDocumentPaginator(
                1,
                new Size(800, 1100),
                new Rect(10, 10, 800, 1100),
                _ => new DrawingVisual()));
    }
}
