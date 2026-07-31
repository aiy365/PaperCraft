using PaperCraft.App.Services.Printing;
using System.Printing;

namespace PaperCraft.Tests.Printing;

public sealed class PrinterCapabilitiesTests
{
    [Fact]
    public void Map_ReturnsDistinctDriverCapabilitiesAndPrintableArea()
    {
        var printableArea = new PrintableArea(10, 12, 770, 1100);

        var result = PrinterCapabilitiesMapper.Map(
            "Office",
            [
                new PageMediaSize(PageMediaSizeName.ISOA4),
                new PageMediaSize(PageMediaSizeName.ISOA4),
                new PageMediaSize(400, 600),
            ],
            printableArea,
            793.7,
            1122.5,
            [PageOrientation.Portrait, PageOrientation.Landscape, PageOrientation.Portrait],
            [Duplexing.OneSided, Duplexing.TwoSidedLongEdge, Duplexing.OneSided],
            [
                new PageResolution(600, 600),
                new PageResolution(1200, 1200),
                new PageResolution(600, 600),
            ],
            [OutputQuality.Normal, OutputQuality.High, OutputQuality.Normal]);

        Assert.Equal("Office", result.QueueName);
        Assert.Equal(2, result.PaperSizes.Count);
        Assert.Same(printableArea, result.PrintableArea);
        Assert.Equal([PageOrientation.Portrait, PageOrientation.Landscape], result.Orientations);
        Assert.Equal([Duplexing.OneSided, Duplexing.TwoSidedLongEdge], result.DuplexModes);
        Assert.Equal(2, result.PageResolutions.Count);
        Assert.Equal([OutputQuality.Normal, OutputQuality.High], result.OutputQualities);
        Assert.Equal(
            1200,
            PrintQualitySelector.SelectHighestResolution(result.PageResolutions)?.X);
        Assert.Equal(
            OutputQuality.High,
            PrintQualitySelector.SelectBestOutputQuality(result.OutputQualities));
    }

    [Fact]
    public void QualitySelector_ReturnsNull_WhenDriverDoesNotAdvertiseAUsableChoice()
    {
        Assert.Null(PrintQualitySelector.SelectHighestResolution([]));
        Assert.Null(PrintQualitySelector.SelectBestOutputQuality([OutputQuality.Unknown]));
    }
}
