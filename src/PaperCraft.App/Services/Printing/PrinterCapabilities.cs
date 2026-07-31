using System.Printing;

namespace PaperCraft.App.Services.Printing;

public enum PrinterQueryStatus
{
    Success,
    UnsupportedPlatform,
    Unavailable,
    Failed,
}

public sealed record PrinterQueryResult<T>
    where T : class
{
    private PrinterQueryResult(PrinterQueryStatus status, T? value, string? error)
    {
        Status = status;
        Value = value;
        Error = error;
    }

    public PrinterQueryStatus Status { get; }

    public T? Value { get; }

    public string? Error { get; }

    public bool IsSuccess => Status == PrinterQueryStatus.Success;

    public static PrinterQueryResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new PrinterQueryResult<T>(PrinterQueryStatus.Success, value, null);
    }

    public static PrinterQueryResult<T> Failure(PrinterQueryStatus status, string error)
    {
        if (status == PrinterQueryStatus.Success)
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "A failure cannot have Success status.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new PrinterQueryResult<T>(status, null, error);
    }
}

public sealed record PrinterQueueInfo(
    string Name,
    string FullName,
    bool IsDefault,
    PrintQueueStatus Status);

public sealed record PaperSizeCapability(
    PageMediaSizeName? Name,
    double? Width,
    double? Height)
{
    public string DisplayName => Name?.ToString()
        ?? (Width is not null && Height is not null
            ? $"{Width:0.##} × {Height:0.##} DIP"
            : "Driver-defined paper size");
}

public sealed record PrintableArea(
    double OriginX,
    double OriginY,
    double Width,
    double Height);

public sealed record PrinterCapabilitiesSnapshot(
    string QueueName,
    IReadOnlyList<PaperSizeCapability> PaperSizes,
    PrintableArea? PrintableArea,
    double? OrientedPageWidth,
    double? OrientedPageHeight,
    IReadOnlyList<PageOrientation> Orientations,
    IReadOnlyList<Duplexing> DuplexModes,
    IReadOnlyList<PageResolution> PageResolutions,
    IReadOnlyList<OutputQuality> OutputQualities,
    IReadOnlyList<OutputColor> OutputColors);

public static class PrinterCapabilitiesMapper
{
    public static PrinterCapabilitiesSnapshot Map(string queueName, PrintCapabilities capabilities)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(capabilities);

        var driverArea = capabilities.PageImageableArea;
        var printableArea = driverArea is null
            ? null
            : new PrintableArea(
                driverArea.OriginWidth,
                driverArea.OriginHeight,
                driverArea.ExtentWidth,
                driverArea.ExtentHeight);

        return Map(
            queueName,
            capabilities.PageMediaSizeCapability,
            printableArea,
            capabilities.OrientedPageMediaWidth,
            capabilities.OrientedPageMediaHeight,
            capabilities.PageOrientationCapability,
            capabilities.DuplexingCapability,
            capabilities.PageResolutionCapability,
            capabilities.OutputQualityCapability,
            capabilities.OutputColorCapability);
    }

    public static PrinterCapabilitiesSnapshot Map(
        string queueName,
        IEnumerable<PageMediaSize> paperSizes,
        PrintableArea? printableArea,
        double? orientedPageWidth,
        double? orientedPageHeight,
        IEnumerable<PageOrientation> orientations,
        IEnumerable<Duplexing> duplexModes,
        IEnumerable<PageResolution>? pageResolutions = null,
        IEnumerable<OutputQuality>? outputQualities = null,
        IEnumerable<OutputColor>? outputColors = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(paperSizes);
        ArgumentNullException.ThrowIfNull(orientations);
        ArgumentNullException.ThrowIfNull(duplexModes);

        var mappedPaperSizes = paperSizes
            .Select(size => new PaperSizeCapability(size.PageMediaSizeName, size.Width, size.Height))
            .Distinct()
            .ToArray();

        return new PrinterCapabilitiesSnapshot(
            queueName,
            mappedPaperSizes,
            printableArea,
            orientedPageWidth,
            orientedPageHeight,
            orientations.Distinct().ToArray(),
            duplexModes.Distinct().ToArray(),
            (pageResolutions ?? [])
            .DistinctBy(static resolution => (
                resolution.X,
                resolution.Y,
                resolution.QualitativeResolution))
            .ToArray(),
            (outputQualities ?? []).Distinct().ToArray(),
            (outputColors ?? []).Distinct().ToArray());
    }
}

public static class PrintQualitySelector
{
    public static PageResolution? SelectHighestResolution(
        IEnumerable<PageResolution> resolutions)
    {
        ArgumentNullException.ThrowIfNull(resolutions);

        return resolutions
            .Where(static resolution =>
                resolution.X is > 0
                || resolution.Y is > 0
                || resolution.QualitativeResolution is not null
                    and not PageQualitativeResolution.Unknown)
            .OrderByDescending(ResolutionScore)
            .ThenByDescending(static resolution => resolution.X ?? 0)
            .ThenByDescending(static resolution => resolution.Y ?? 0)
            .FirstOrDefault();
    }

    public static OutputQuality? SelectBestOutputQuality(
        IEnumerable<OutputQuality> outputQualities)
    {
        ArgumentNullException.ThrowIfNull(outputQualities);

        var candidates = outputQualities
            .Where(static quality => quality != OutputQuality.Unknown)
            .OrderByDescending(QualityScore)
            .ToArray();
        return candidates.Length == 0 ? null : candidates[0];
    }

    private static long ResolutionScore(PageResolution resolution)
    {
        if (resolution.X is { } x && resolution.Y is { } y)
        {
            return (long)Math.Min(x, y) * 1_000_000L + Math.Max(x, y);
        }

        return resolution.QualitativeResolution switch
        {
            PageQualitativeResolution.High => 900_000,
            PageQualitativeResolution.Normal => 600_000,
            PageQualitativeResolution.Default => 500_000,
            PageQualitativeResolution.Other => 400_000,
            PageQualitativeResolution.Draft => 100_000,
            _ => 0,
        };
    }

    private static int QualityScore(OutputQuality quality) =>
        quality switch
        {
            OutputQuality.High => 800,
            OutputQuality.Photographic => 700,
            OutputQuality.Text => 650,
            OutputQuality.Normal => 600,
            OutputQuality.Automatic => 500,
            OutputQuality.Fax => 200,
            OutputQuality.Draft => 100,
            _ => 0,
        };
}
