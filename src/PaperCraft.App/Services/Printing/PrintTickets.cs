using System.Printing;

namespace PaperCraft.App.Services.Printing;

public sealed record PrintTicketRequest
{
    public PageMediaSizeName? PaperSizeName { get; init; }

    public double? CustomPaperWidth { get; init; }

    public double? CustomPaperHeight { get; init; }

    public PageOrientation? Orientation { get; init; }

    public Duplexing? Duplex { get; init; }

    public int? Copies { get; init; } = 1;

    public PageResolution? Resolution { get; init; }

    public OutputQuality? OutputQuality { get; init; }
}

public enum PrintTicketBuildStatus
{
    Ready,
    InvalidRequest,
    DriverRejected,
    DriverUnavailable,
}

public sealed record PrintTicketBuildResult
{
    private PrintTicketBuildResult(
        PrintTicketBuildStatus status,
        PrintTicket? ticket,
        string? error)
    {
        Status = status;
        Ticket = ticket;
        Error = error;
    }

    public PrintTicketBuildStatus Status { get; }

    public PrintTicket? Ticket { get; }

    public string? Error { get; }

    public bool IsReady => Status == PrintTicketBuildStatus.Ready;

    public static PrintTicketBuildResult Ready(PrintTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return new PrintTicketBuildResult(PrintTicketBuildStatus.Ready, ticket, null);
    }

    public static PrintTicketBuildResult Failure(PrintTicketBuildStatus status, string error)
    {
        if (status == PrintTicketBuildStatus.Ready)
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "A failure cannot have Ready status.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new PrintTicketBuildResult(status, null, error);
    }
}

public sealed record DriverPrintTicketValidation(PrintTicket ValidatedTicket);

public interface IPrintTicketDriver
{
    PrintTicket GetBaseTicket();

    DriverPrintTicketValidation MergeAndValidate(
        PrintTicket baseTicket,
        PrintTicket requestedTicket);
}

public sealed class PrintTicketBuilder
{
    private const double DimensionTolerance = 0.01;

    private readonly IPrintTicketDriver _driver;

    public PrintTicketBuilder(IPrintTicketDriver driver)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
    }

    public PrintTicketBuildResult Build(PrintTicketRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var validationError = ValidateRequest(request);
        if (validationError is not null)
        {
            return PrintTicketBuildResult.Failure(
                PrintTicketBuildStatus.InvalidRequest,
                validationError);
        }

        try
        {
            var baseTicket = CloneTicket(_driver.GetBaseTicket());
            var requestedTicket = CloneTicket(baseTicket);
            ApplyRequest(requestedTicket, request);

            var driverResult = _driver.MergeAndValidate(baseTicket, requestedTicket);
            var rejectedSettings = FindRejectedSettings(driverResult.ValidatedTicket, request);
            if (rejectedSettings.Count > 0)
            {
                return PrintTicketBuildResult.Failure(
                    PrintTicketBuildStatus.DriverRejected,
                    $"打印机驱动更改了你明确选择的{string.Join("、", rejectedSettings)}。为避免静默降级，任务未提交。");
            }

            return PrintTicketBuildResult.Ready(driverResult.ValidatedTicket);
        }
        catch (Exception exception) when (
            exception is PrintSystemException
            or InvalidOperationException
            or ArgumentException)
        {
            return PrintTicketBuildResult.Failure(
                PrintTicketBuildStatus.DriverUnavailable,
                $"打印机驱动无法验证当前打印设置：{exception.Message}");
        }
    }

    private static string? ValidateRequest(PrintTicketRequest request)
    {
        var hasCustomWidth = request.CustomPaperWidth is not null;
        var hasCustomHeight = request.CustomPaperHeight is not null;

        if (hasCustomWidth != hasCustomHeight)
        {
            return "自定义纸张必须同时提供宽度和高度。";
        }

        if (request.PaperSizeName is not null && hasCustomWidth)
        {
            return "标准纸张和自定义尺寸不能同时选择。";
        }

        if (request.CustomPaperWidth is <= 0 || request.CustomPaperHeight is <= 0)
        {
            return "自定义纸张的宽度和高度必须大于零。";
        }

        if (request.Copies is <= 0)
        {
            return "打印份数必须大于零。";
        }

        return null;
    }

    private static void ApplyRequest(PrintTicket ticket, PrintTicketRequest request)
    {
        if (request.PaperSizeName is { } paperSizeName)
        {
            ticket.PageMediaSize = new PageMediaSize(paperSizeName);
        }
        else if (request.CustomPaperWidth is { } width && request.CustomPaperHeight is { } height)
        {
            ticket.PageMediaSize = new PageMediaSize(width, height);
        }

        if (request.Orientation is { } orientation)
        {
            ticket.PageOrientation = orientation;
        }

        if (request.Duplex is { } duplex)
        {
            ticket.Duplexing = duplex;
        }

        if (request.Copies is { } copies)
        {
            ticket.CopyCount = copies;
        }

        if (request.Resolution is { } resolution)
        {
            ticket.PageResolution = resolution;
        }

        if (request.OutputQuality is { } outputQuality)
        {
            ticket.OutputQuality = outputQuality;
        }
    }

    private static List<string> FindRejectedSettings(
        PrintTicket validatedTicket,
        PrintTicketRequest request)
    {
        var rejected = new List<string>();

        if (request.PaperSizeName is { } paperSizeName
            && validatedTicket.PageMediaSize?.PageMediaSizeName != paperSizeName)
        {
            rejected.Add("纸张尺寸");
        }
        else if (request.CustomPaperWidth is { } width
            && request.CustomPaperHeight is { } height
            && (validatedTicket.PageMediaSize?.Width is not { } validatedWidth
                || validatedTicket.PageMediaSize.Height is not { } validatedHeight
                || Math.Abs(validatedWidth - width) > DimensionTolerance
                || Math.Abs(validatedHeight - height) > DimensionTolerance))
        {
            rejected.Add("自定义纸张尺寸");
        }

        if (request.Orientation is { } orientation
            && validatedTicket.PageOrientation != orientation)
        {
            rejected.Add("方向");
        }

        if (request.Duplex is { } duplex
            && validatedTicket.Duplexing != duplex)
        {
            rejected.Add("单双面方式");
        }

        if (request.Copies is { } copies
            && validatedTicket.CopyCount != copies)
        {
            rejected.Add("份数");
        }

        if (request.Resolution is { } resolution
            && !MatchesResolution(validatedTicket.PageResolution, resolution))
        {
            rejected.Add("打印分辨率");
        }

        if (request.OutputQuality is { } outputQuality
            && validatedTicket.OutputQuality != outputQuality)
        {
            rejected.Add("打印质量");
        }

        return rejected;
    }

    private static bool MatchesResolution(
        PageResolution? validated,
        PageResolution requested)
    {
        if (validated is null)
        {
            return false;
        }

        var hasNumericResolution = false;
        if (requested.X is > 0 and var requestedX)
        {
            hasNumericResolution = true;
            if (validated.X is not { } validatedX || validatedX < requestedX)
            {
                return false;
            }
        }

        if (requested.Y is > 0 and var requestedY)
        {
            hasNumericResolution = true;
            if (validated.Y is not { } validatedY || validatedY < requestedY)
            {
                return false;
            }
        }

        // Some Windows 11 drivers advertise numeric DPI together with the
        // placeholder "Unknown", then omit that placeholder after ticket
        // validation. Numeric DPI is authoritative in that case.
        if (hasNumericResolution)
        {
            return true;
        }

        if (requested.QualitativeResolution is not { } requestedQualitative
            || requestedQualitative == PageQualitativeResolution.Unknown)
        {
            return true;
        }

        return validated.QualitativeResolution is { } validatedQualitative
               && validatedQualitative != PageQualitativeResolution.Unknown
               && QualitativeResolutionRank(validatedQualitative)
               >= QualitativeResolutionRank(requestedQualitative);
    }

    private static int QualitativeResolutionRank(PageQualitativeResolution resolution) =>
        resolution switch
        {
            PageQualitativeResolution.High => 5,
            PageQualitativeResolution.Normal => 4,
            PageQualitativeResolution.Default => 3,
            PageQualitativeResolution.Other => 2,
            PageQualitativeResolution.Draft => 1,
            _ => 0,
        };

    private static PrintTicket CloneTicket(PrintTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        using var xml = ticket.GetXmlStream();
        xml.Position = 0;
        return new PrintTicket(xml);
    }
}

public sealed class WpfPrintTicketService
{
    public PrintTicketBuildResult Build(string queueName, PrintTicketRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(request);

        if (!OperatingSystem.IsWindows())
        {
            return PrintTicketBuildResult.Failure(
                PrintTicketBuildStatus.DriverUnavailable,
                "Windows printing is not available on this platform.");
        }

        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(queueName);
            return new PrintTicketBuilder(new PrintQueueTicketDriver(queue)).Build(request);
        }
        catch (Exception exception) when (
            exception is PrintSystemException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return PrintTicketBuildResult.Failure(
                PrintTicketBuildStatus.DriverUnavailable,
                $"无法让打印机“{queueName}”验证打印设置：{exception.Message}");
        }
    }

    private sealed class PrintQueueTicketDriver : IPrintTicketDriver
    {
        private readonly PrintQueue _queue;

        public PrintQueueTicketDriver(PrintQueue queue)
        {
            _queue = queue;
        }

        public PrintTicket GetBaseTicket()
        {
            return _queue.UserPrintTicket
                ?? _queue.DefaultPrintTicket
                ?? new PrintTicket();
        }

        public DriverPrintTicketValidation MergeAndValidate(
            PrintTicket baseTicket,
            PrintTicket requestedTicket)
        {
            var validation = _queue.MergeAndValidatePrintTicket(baseTicket, requestedTicket);
            return new DriverPrintTicketValidation(validation.ValidatedPrintTicket);
        }
    }
}
