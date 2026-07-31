using PaperCraft.Core;
using Xunit;

namespace PaperCraft.Tests.Core;

public sealed class GeometryAndLayoutTests
{
    [Fact]
    public void UnitConversion_UsesWpfDipDefinition()
    {
        Assert.Equal(96, UnitConversion.MillimetersToDip(25.4), precision: 10);
        Assert.Equal(25.4, UnitConversion.DipToMillimeters(96), precision: 10);
        Assert.Equal(-10, UnitConversion.DipToMillimeters(
            UnitConversion.MillimetersToDip(-10)), precision: 10);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void UnitConversion_RejectsNonFiniteValues(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitConversion.MillimetersToDip(value));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnitConversion.DipToMillimeters(value));
    }

    [Fact]
    public void PaperDefinitions_ExposeStandardAndOrientedSizes()
    {
        Assert.Equal(new SizeMm(210, 297), PaperDefinition.A4().Size);
        Assert.Equal(
            new SizeMm(297, 210),
            PaperDefinition.A4(PageOrientation.Landscape).Size);
        Assert.Equal(new SizeMm(148, 210), PaperDefinition.A5().Size);

        var custom = PaperDefinition.Custom(
            new SizeMm(100, 250),
            PageOrientation.Landscape);

        Assert.Equal(PaperKind.Custom, custom.Kind);
        Assert.Equal(new SizeMm(250, 100), custom.Size);
    }

    [Fact]
    public void StandardPaper_RejectsNonStandardDimensions()
    {
        Assert.Throws<ArgumentException>(() => new PaperDefinition(
            PaperKind.A4,
            PageOrientation.Portrait,
            new SizeMm(211, 297)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PaperDefinition.Custom(default));
    }

    [Fact]
    public void SafeAreaGrid_AppliesSafeAreaMarginsGapsAndRowMajorOrder()
    {
        var setup = new PageSetup(
            PaperDefinition.Custom(new SizeMm(100, 80)),
            new GridDefinition(
                rows: 2,
                columns: 2,
                margins: new ThicknessMm(2, 3, 4, 5),
                horizontalGap: 6,
                verticalGap: 4,
                LayoutAreaMode.PrintableSafeArea),
            printableArea: new RectMm(5, 7, 90, 60));

        var slots = GridCalculator.CalculateSlots(setup);

        Assert.Collection(
            slots,
            slot => AssertSlot(slot, 0, 0, 0, new RectMm(7, 10, 39, 24)),
            slot => AssertSlot(slot, 1, 0, 1, new RectMm(52, 10, 39, 24)),
            slot => AssertSlot(slot, 2, 1, 0, new RectMm(7, 38, 39, 24)),
            slot => AssertSlot(slot, 3, 1, 1, new RectMm(52, 38, 39, 24)));
    }

    [Fact]
    public void FullSheetGrid_IntentionallyIgnoresPrinterSafeArea()
    {
        var setup = new PageSetup(
            PaperDefinition.Custom(new SizeMm(100, 80)),
            new GridDefinition(
                rows: 1,
                columns: 1,
                margins: ThicknessMm.Uniform(5),
                horizontalGap: 0,
                verticalGap: 0,
                LayoutAreaMode.FullSheet),
            printableArea: new RectMm(10, 10, 80, 60));

        var slot = Assert.Single(GridCalculator.CalculateSlots(setup));

        Assert.Equal(new RectMm(5, 5, 90, 70), slot.Bounds);
    }

    [Fact]
    public void WeightedGrid_ResizesOnlyTheRequestedBandsAndKeepsGaps()
    {
        var setup = new PageSetup(
            PaperDefinition.Custom(new SizeMm(100, 80)),
            new GridDefinition(
                rows: 2,
                columns: 2,
                margins: ThicknessMm.Uniform(5),
                horizontalGap: 4,
                verticalGap: 2,
                LayoutAreaMode.FullSheet));

        var slots = GridCalculator.CalculateSlots(
            setup,
            rowWeights: [0.25, 0.75],
            columnWeights: [0.4, 0.6]);

        Assert.Equal(34.4, slots[0].Bounds.Width, precision: 8);
        Assert.Equal(51.6, slots[1].Bounds.Width, precision: 8);
        Assert.Equal(17, slots[0].Bounds.Height, precision: 8);
        Assert.Equal(51, slots[2].Bounds.Height, precision: 8);
        Assert.Equal(4, slots[1].Bounds.X - slots[0].Bounds.Right, precision: 8);
        Assert.Equal(2, slots[2].Bounds.Y - slots[0].Bounds.Bottom, precision: 8);
    }

    [Fact]
    public void ImageCrop_RequiresAVisibleFiniteRegion()
    {
        var crop = new ImageCrop(0.1, 0.2, 0.3, 0.1);

        Assert.False(crop.IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ImageCrop(0.5, 0, 0.5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ImageCrop(0, double.NaN, 0, 0));
    }

    [Fact]
    public void SafeAreaMode_RequiresContainedPrinterArea()
    {
        var grid = new GridDefinition(
            1,
            1,
            ThicknessMm.Zero,
            0,
            0,
            LayoutAreaMode.PrintableSafeArea);
        var paper = PaperDefinition.Custom(new SizeMm(100, 80));

        Assert.Throws<ArgumentException>(() => new PageSetup(paper, grid));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSetup(
            paper,
            grid,
            new RectMm(1, 1, 100, 80)));
    }

    [Fact]
    public void Grid_RejectsMarginsOrGapsThatConsumeTheArea()
    {
        var paper = PaperDefinition.Custom(new SizeMm(100, 80));

        Assert.Throws<InvalidOperationException>(() => new PageSetup(
            paper,
            new GridDefinition(
                1,
                1,
                new ThicknessMm(50, 0, 50, 0),
                0,
                0,
                LayoutAreaMode.FullSheet)));

        Assert.Throws<InvalidOperationException>(() => new PageSetup(
            paper,
            new GridDefinition(
                1,
                2,
                ThicknessMm.Zero,
                100,
                0,
                LayoutAreaMode.FullSheet)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void SlotPresentation_AllowsQuarterTurnsAndFitOverride(int rotationDegrees)
    {
        var slot = new PageSlot(
                0,
                0,
                0,
                new RectMm(0, 0, 10, 20))
            .WithPresentation(rotationDegrees, FitMode.Cover);

        Assert.Equal(rotationDegrees, slot.RotationDegrees);
        Assert.Equal(FitMode.Cover, slot.FitModeOverride);
    }

    [Theory]
    [InlineData(-90)]
    [InlineData(45)]
    [InlineData(360)]
    public void SlotPresentation_RejectsNonQuarterTurnRotation(int rotationDegrees)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSlot(
            0,
            0,
            0,
            new RectMm(0, 0, 10, 20),
            rotationDegrees: rotationDegrees));
    }

    [Fact]
    public void PageSlot_RejectsDefaultInitializedBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSlot(
            0,
            0,
            0,
            default));
    }

    private static void AssertSlot(
        PageSlot actual,
        int index,
        int row,
        int column,
        RectMm bounds)
    {
        Assert.Equal(index, actual.Index);
        Assert.Equal(row, actual.Row);
        Assert.Equal(column, actual.Column);
        Assert.Equal(bounds, actual.Bounds);
        Assert.Null(actual.AssetId);
    }
}
