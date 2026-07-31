using System.Text.Json.Serialization;

namespace PaperCraft.Core;

public enum PaperKind
{
    A4,
    A5,
    Custom,
}

public enum PageOrientation
{
    Portrait,
    Landscape,
}

public enum LayoutAreaMode
{
    PrintableSafeArea,
    FullSheet,
}

public enum GridAxis
{
    Rows,
    Columns,
}

public enum FitMode
{
    Contain,
    Cover,
    ActualSize,
}

public sealed record PaperDefinition
{
    private static readonly SizeMm A4PortraitSize = new(210, 297);
    private static readonly SizeMm A5PortraitSize = new(148, 210);

    [JsonConstructor]
    public PaperDefinition(PaperKind kind, PageOrientation orientation, SizeMm portraitSize)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (!Enum.IsDefined(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }

        // A value-type size can be default-initialized without invoking its validating constructor.
        DomainValidation.EnsurePositiveFinite(portraitSize.Width, nameof(portraitSize));
        DomainValidation.EnsurePositiveFinite(portraitSize.Height, nameof(portraitSize));

        var expectedSize = kind switch
        {
            PaperKind.A4 => A4PortraitSize,
            PaperKind.A5 => A5PortraitSize,
            PaperKind.Custom => portraitSize,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        if (kind != PaperKind.Custom && portraitSize != expectedSize)
        {
            throw new ArgumentException(
                $"{kind} must use its standard portrait size.",
                nameof(portraitSize));
        }

        Kind = kind;
        Orientation = orientation;
        PortraitSize = expectedSize;
    }

    public PaperKind Kind { get; }

    public PageOrientation Orientation { get; }

    public SizeMm PortraitSize { get; }

    [JsonIgnore]
    public SizeMm Size => Orientation == PageOrientation.Portrait
        ? PortraitSize
        : new SizeMm(PortraitSize.Height, PortraitSize.Width);

    public static PaperDefinition A4(PageOrientation orientation = PageOrientation.Portrait) =>
        new(PaperKind.A4, orientation, A4PortraitSize);

    public static PaperDefinition A5(PageOrientation orientation = PageOrientation.Portrait) =>
        new(PaperKind.A5, orientation, A5PortraitSize);

    public static PaperDefinition Custom(
        SizeMm portraitSize,
        PageOrientation orientation = PageOrientation.Portrait) =>
        new(PaperKind.Custom, orientation, portraitSize);
}

public sealed record GridDefinition
{
    [JsonConstructor]
    public GridDefinition(
        int rows,
        int columns,
        ThicknessMm margins,
        double horizontalGap,
        double verticalGap,
        LayoutAreaMode areaMode)
    {
        if (rows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "Rows must be greater than zero.");
        }

        if (columns <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), "Columns must be greater than zero.");
        }

        _ = checked(rows * columns);
        DomainValidation.EnsureNonNegativeFinite(horizontalGap, nameof(horizontalGap));
        DomainValidation.EnsureNonNegativeFinite(verticalGap, nameof(verticalGap));
        if (!Enum.IsDefined(areaMode))
        {
            throw new ArgumentOutOfRangeException(nameof(areaMode));
        }

        Rows = rows;
        Columns = columns;
        Margins = margins;
        HorizontalGap = horizontalGap;
        VerticalGap = verticalGap;
        AreaMode = areaMode;
    }

    public int Rows { get; }

    public int Columns { get; }

    public ThicknessMm Margins { get; }

    public double HorizontalGap { get; }

    public double VerticalGap { get; }

    public LayoutAreaMode AreaMode { get; }

    [JsonIgnore]
    public int Capacity => checked(Rows * Columns);
}

public sealed record PageSetup
{
    [JsonConstructor]
    public PageSetup(
        PaperDefinition paper,
        GridDefinition grid,
        RectMm? printableArea = null)
    {
        Paper = paper ?? throw new ArgumentNullException(nameof(paper));
        Grid = grid ?? throw new ArgumentNullException(nameof(grid));

        var sheet = new RectMm(0, 0, paper.Size.Width, paper.Size.Height);
        if (grid.AreaMode == LayoutAreaMode.PrintableSafeArea)
        {
            if (printableArea is null)
            {
                throw new ArgumentException(
                    "A printable area is required in printable-safe-area mode.",
                    nameof(printableArea));
            }

            if (!sheet.Contains(printableArea.Value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(printableArea),
                    "The printable area must be contained by the sheet.");
            }
        }

        PrintableArea = printableArea;

        // Validate the complete setup eagerly so invalid templates and projects cannot be created.
        _ = GridCalculator.CalculateSlots(this);
    }

    public PaperDefinition Paper { get; }

    public GridDefinition Grid { get; }

    public RectMm? PrintableArea { get; }
}

public readonly record struct ImageCrop
{
    [JsonConstructor]
    public ImageCrop(double left, double top, double right, double bottom)
    {
        DomainValidation.EnsureNonNegativeFinite(left, nameof(left));
        DomainValidation.EnsureNonNegativeFinite(top, nameof(top));
        DomainValidation.EnsureNonNegativeFinite(right, nameof(right));
        DomainValidation.EnsureNonNegativeFinite(bottom, nameof(bottom));
        if (left + right >= 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(right),
                "Horizontal crop margins must leave part of the image visible.");
        }

        if (top + bottom >= 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bottom),
                "Vertical crop margins must leave part of the image visible.");
        }

        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public double Left { get; }

    public double Top { get; }

    public double Right { get; }

    public double Bottom { get; }

    [JsonIgnore]
    public bool IsEmpty =>
        Left == 0 &&
        Top == 0 &&
        Right == 0 &&
        Bottom == 0;
}

public readonly record struct PageSlot
{
    [JsonConstructor]
    public PageSlot(
        int index,
        int row,
        int column,
        RectMm bounds,
        Guid? assetId = null,
        int rotationDegrees = 0,
        FitMode? fitModeOverride = null,
        ImageCrop crop = default)
    {
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (row < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(row));
        }

        if (column < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(column));
        }

        // RectMm is a value type, so also guard against a default-initialized value here.
        DomainValidation.EnsureFinite(bounds.X, nameof(bounds));
        DomainValidation.EnsureFinite(bounds.Y, nameof(bounds));
        DomainValidation.EnsurePositiveFinite(bounds.Width, nameof(bounds));
        DomainValidation.EnsurePositiveFinite(bounds.Height, nameof(bounds));

        if (assetId == Guid.Empty)
        {
            throw new ArgumentException("An assigned asset ID cannot be empty.", nameof(assetId));
        }

        if (rotationDegrees is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rotationDegrees),
                "Rotation must be 0, 90, 180, or 270 degrees.");
        }

        if (fitModeOverride is { } fitMode && !Enum.IsDefined(fitMode))
        {
            throw new ArgumentOutOfRangeException(nameof(fitModeOverride));
        }

        _ = new ImageCrop(crop.Left, crop.Top, crop.Right, crop.Bottom);

        Index = index;
        Row = row;
        Column = column;
        Bounds = bounds;
        AssetId = assetId;
        RotationDegrees = rotationDegrees;
        FitModeOverride = fitModeOverride;
        Crop = crop;
    }

    public int Index { get; }

    public int Row { get; }

    public int Column { get; }

    public RectMm Bounds { get; }

    public Guid? AssetId { get; }

    public int RotationDegrees { get; }

    public FitMode? FitModeOverride { get; }

    public ImageCrop Crop { get; }

    public PageSlot Assign(Guid assetId) =>
        assetId == Guid.Empty
            ? throw new ArgumentException("The asset ID cannot be empty.", nameof(assetId))
            : new PageSlot(
                Index,
                Row,
                Column,
                Bounds,
                assetId,
                RotationDegrees,
                FitModeOverride,
                Crop);

    public PageSlot WithPresentation(int rotationDegrees, FitMode? fitModeOverride = null) =>
        new(
            Index,
            Row,
            Column,
            Bounds,
            AssetId,
            rotationDegrees,
            fitModeOverride,
            Crop);

    public PageSlot WithCrop(ImageCrop crop) =>
        new(
            Index,
            Row,
            Column,
            Bounds,
            AssetId,
            RotationDegrees,
            FitModeOverride,
            crop);
}

public static class GridCalculator
{
    public static IReadOnlyList<PageSlot> CalculateSlots(PageSetup setup) =>
        CalculateSlots(setup, rowWeights: null, columnWeights: null);

    public static IReadOnlyList<PageSlot> CalculateSlots(
        PageSetup setup,
        IReadOnlyList<double>? rowWeights,
        IReadOnlyList<double>? columnWeights)
    {
        ArgumentNullException.ThrowIfNull(setup);

        var baseArea = setup.Grid.AreaMode switch
        {
            LayoutAreaMode.FullSheet => new RectMm(
                0,
                0,
                setup.Paper.Size.Width,
                setup.Paper.Size.Height),
            LayoutAreaMode.PrintableSafeArea => setup.PrintableArea
                ?? throw new InvalidOperationException("A printable area is required."),
            _ => throw new ArgumentOutOfRangeException(nameof(setup)),
        };

        var usableArea = baseArea.Deflate(setup.Grid.Margins);
        var totalHorizontalGap = setup.Grid.HorizontalGap * (setup.Grid.Columns - 1);
        var totalVerticalGap = setup.Grid.VerticalGap * (setup.Grid.Rows - 1);
        var availableWidth = usableArea.Width - totalHorizontalGap;
        var availableHeight = usableArea.Height - totalVerticalGap;
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            throw new InvalidOperationException("Margins and horizontal gaps leave no slot width.");
        }

        if (!double.IsFinite(availableHeight) || availableHeight <= 0)
        {
            throw new InvalidOperationException("Margins and vertical gaps leave no slot height.");
        }

        var normalizedRows = NormalizeWeights(
            rowWeights,
            setup.Grid.Rows,
            nameof(rowWeights));
        var normalizedColumns = NormalizeWeights(
            columnWeights,
            setup.Grid.Columns,
            nameof(columnWeights));
        var rowHeights = normalizedRows
            .Select(weight => availableHeight * weight)
            .ToArray();
        var columnWidths = normalizedColumns
            .Select(weight => availableWidth * weight)
            .ToArray();

        var slots = new PageSlot[setup.Grid.Capacity];
        var index = 0;
        var y = usableArea.Y;
        for (var row = 0; row < setup.Grid.Rows; row++)
        {
            var x = usableArea.X;
            for (var column = 0; column < setup.Grid.Columns; column++)
            {
                slots[index] = new PageSlot(
                    index,
                    row,
                    column,
                    new RectMm(
                        x,
                        y,
                        columnWidths[column],
                        rowHeights[row]));
                x += columnWidths[column] + setup.Grid.HorizontalGap;
                index++;
            }

            y += rowHeights[row] + setup.Grid.VerticalGap;
        }

        return slots;
    }

    private static double[] NormalizeWeights(
        IReadOnlyList<double>? weights,
        int expectedCount,
        string parameterName)
    {
        if (weights is null)
        {
            return Enumerable.Repeat(1d / expectedCount, expectedCount).ToArray();
        }

        if (weights.Count != expectedCount)
        {
            throw new ArgumentException(
                $"The weight count must match the configured grid ({expectedCount}).",
                parameterName);
        }

        var values = weights.ToArray();
        if (values.Any(static value => !double.IsFinite(value) || value <= 0))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Grid weights must be finite and greater than zero.");
        }

        var total = values.Sum();
        if (!double.IsFinite(total) || total <= 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Grid weights must have a finite positive sum.");
        }

        for (var index = 0; index < values.Length; index++)
        {
            values[index] /= total;
        }

        return values;
    }
}
