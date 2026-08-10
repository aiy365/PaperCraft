using PaperCraft.App.Services.Reimbursement;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementFormRenderServiceTests
{
    [Fact]
    public void CapitalAmountDigits_FillLeadingCellsAndKeepZeroFen()
    {
        var digits = ReimbursementFormRenderService.FormatCapitalAmountDigits(16.50m);

        Assert.Equal(["ⓧ", "ⓧ", "ⓧ", "ⓧ", "壹", "陆", "伍", "零"], digits);
    }

    [Fact]
    public void PrintGrid_RequiresSixOrderedLinesOnEachAxis()
    {
        var valid = new ReimbursementPrintGridCalibration(
            [10, 48, 86, 124, 162, 200],
            [10, 28, 46, 64, 82, 100]);
        var crossed = valid with
        {
            ObservedVerticalLinesMillimeters = [10, 48, 47, 124, 162, 200],
        };

        Assert.True(ReimbursementFormRenderService.IsValidPrintGrid(valid, 210, 110));
        Assert.False(ReimbursementFormRenderService.IsValidPrintGrid(crossed, 210, 110));
    }

    [Fact]
    public void MapTargetCoordinate_InvertsObservedPrinterDisplacementByAxis()
    {
        double[] requested = [10, 48, 86, 124, 162, 200];
        double[] observed = [12, 50, 87, 123, 160, 198];

        var requestForObservedLine = ReimbursementFormRenderService.MapTargetCoordinate(
            50,
            requested,
            observed);
        var requestForMidpoint = ReimbursementFormRenderService.MapTargetCoordinate(
            68.5,
            requested,
            observed);

        Assert.Equal(48, requestForObservedLine, 6);
        Assert.Equal(67, requestForMidpoint, 6);
    }
}
