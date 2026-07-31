using PaperCraft.App.Services.Printing;
using System.Printing;

namespace PaperCraft.Tests.Printing;

public sealed class PrintTicketBuilderTests
{
    [Fact]
    public void Build_ReturnsValidatedTicket_WhenDriverAcceptsEveryRequestedSetting()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) => new DriverPrintTicketValidation(requested));
        var builder = new PrintTicketBuilder(driver);

        var result = builder.Build(new PrintTicketRequest
        {
            PaperSizeName = PageMediaSizeName.ISOA4,
            Orientation = PageOrientation.Landscape,
            Duplex = Duplexing.TwoSidedLongEdge,
            Copies = 2,
            Resolution = new PageResolution(1200, 1200),
            OutputQuality = OutputQuality.High,
        });

        Assert.Equal(PrintTicketBuildStatus.Ready, result.Status);
        Assert.NotNull(result.Ticket);
        Assert.Equal(PageMediaSizeName.ISOA4, result.Ticket.PageMediaSize?.PageMediaSizeName);
        Assert.Equal(PageOrientation.Landscape, result.Ticket.PageOrientation);
        Assert.Equal(Duplexing.TwoSidedLongEdge, result.Ticket.Duplexing);
        Assert.Equal(2, result.Ticket.CopyCount);
        Assert.Equal(1200, result.Ticket.PageResolution?.X);
        Assert.Equal(1200, result.Ticket.PageResolution?.Y);
        Assert.Equal(OutputQuality.High, result.Ticket.OutputQuality);
    }

    [Fact]
    public void Build_AcceptsValidatedTicket_WhenDriverNormalizesPrivateSettings()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) => new DriverPrintTicketValidation(requested));

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Orientation = PageOrientation.Landscape,
        });

        Assert.Equal(PrintTicketBuildStatus.Ready, result.Status);
        Assert.Equal(PageOrientation.Landscape, result.Ticket?.PageOrientation);
    }

    [Fact]
    public void Build_RejectsSilentDriverRewrite_WhenConflictFlagIsNotSet()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.PageOrientation = PageOrientation.Portrait;
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Orientation = PageOrientation.Landscape,
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Null(result.Ticket);
        Assert.Contains("方向", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsDriverDuplexFallback()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.Duplexing = Duplexing.OneSided;
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Duplex = Duplexing.TwoSidedLongEdge,
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Null(result.Ticket);
        Assert.Contains("单双面", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsMissingRequestedDuplexFeature()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.Duplexing = null;
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Duplex = Duplexing.OneSided,
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Contains("单双面", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsDriverPaperFallback()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.PageMediaSize = new PageMediaSize(PageMediaSizeName.NorthAmericaLetter);
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            PaperSizeName = PageMediaSizeName.ISOA4,
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Contains("纸张", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsDriverCopyCountFallback()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.CopyCount = 1;
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Copies = 2,
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Contains("份数", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsDriverResolutionFallback()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.PageResolution = new PageResolution(600, 600);
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Resolution = new PageResolution(1200, 1200),
        });

        Assert.Equal(PrintTicketBuildStatus.DriverRejected, result.Status);
        Assert.Contains("打印分辨率", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_AcceptsNumericResolution_WhenDriverDropsUnknownQualitativeLabel()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) => new DriverPrintTicketValidation(requested));

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Resolution = new PageResolution(
                1200,
                1200,
                PageQualitativeResolution.Unknown),
        });

        Assert.Equal(PrintTicketBuildStatus.Ready, result.Status);
        Assert.Equal(1200, result.Ticket?.PageResolution?.X);
        Assert.Equal(1200, result.Ticket?.PageResolution?.Y);
    }

    [Fact]
    public void Build_AcceptsHigherNumericResolution_ProposedByDriver()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) =>
            {
                requested.PageResolution = new PageResolution(2400, 1200);
                return new DriverPrintTicketValidation(requested);
            });

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            Resolution = new PageResolution(1200, 1200),
        });

        Assert.Equal(PrintTicketBuildStatus.Ready, result.Status);
        Assert.Equal(2400, result.Ticket?.PageResolution?.X);
    }

    [Fact]
    public void Build_RejectsIncompleteCustomPaperSize_BeforeCallingDriver()
    {
        var driver = new FakePrintTicketDriver(
            (_, requested) => new DriverPrintTicketValidation(requested));

        var result = new PrintTicketBuilder(driver).Build(new PrintTicketRequest
        {
            CustomPaperWidth = 400,
            CustomPaperHeight = null,
        });

        Assert.Equal(PrintTicketBuildStatus.InvalidRequest, result.Status);
        Assert.Equal(0, driver.MergeCount);
    }

    private sealed class FakePrintTicketDriver : IPrintTicketDriver
    {
        private readonly Func<PrintTicket, PrintTicket, DriverPrintTicketValidation> _merge;

        public FakePrintTicketDriver(
            Func<PrintTicket, PrintTicket, DriverPrintTicketValidation> merge)
        {
            _merge = merge;
        }

        public int MergeCount { get; private set; }

        public PrintTicket GetBaseTicket()
        {
            return new PrintTicket
            {
                CopyCount = 1,
                Duplexing = Duplexing.OneSided,
                PageOrientation = PageOrientation.Portrait,
                PageMediaSize = new PageMediaSize(PageMediaSizeName.NorthAmericaLetter),
            };
        }

        public DriverPrintTicketValidation MergeAndValidate(
            PrintTicket baseTicket,
            PrintTicket requestedTicket)
        {
            MergeCount++;
            return _merge(baseTicket, requestedTicket);
        }
    }
}
