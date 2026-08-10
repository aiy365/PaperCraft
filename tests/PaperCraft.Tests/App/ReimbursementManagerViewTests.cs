using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Printing;
using PaperCraft.App.Services.Data;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.ViewModels;
using PaperCraft.App.Views;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementManagerViewTests
{
    [Theory]
    [InlineData(1920, 1080, 1190.4, 691.2)]
    [InlineData(1366, 768, 846.92, 491.52)]
    public void EvidencePreview_UsesMostOfScreenWithoutCoveringIt(
        double screenWidth,
        double screenHeight,
        double expectedWidth,
        double expectedHeight)
    {
        var size = ReimbursementManagerView.CalculateEvidencePreviewSize(screenWidth, screenHeight);

        Assert.Equal(expectedWidth, size.Width, precision: 2);
        Assert.Equal(expectedHeight, size.Height, precision: 2);
        Assert.InRange(size.Height / screenHeight, 0.50, 0.80);
        Assert.InRange(size.Width / screenWidth, 0.55, 0.72);
    }

    [Fact]
    public void EvidencePreview_FallsBackWhenWorkAreaIsUnavailable()
    {
        var size = ReimbursementManagerView.CalculateEvidencePreviewSize(double.NaN, 0);

        Assert.Equal(new Size(720, 480), size);
    }

    [Fact]
    public void BatchCardTemplate_MeasuresReadOnlyViewModelBindings()
    {
        Exception? failure = null;
        using var completed = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                "PaperCraft.Manager.Tests",
                Guid.NewGuid().ToString("N"));
            try
            {
                var settingsPath = Path.Combine(root, "settings.json");
                var accountSet = new AccountSetStore(
                    Path.Combine(root, "data", "account-set.db"),
                    Path.Combine(root, "backups"));
                var view = new ReimbursementManagerView(
                    new LocalSettingsStore(settingsPath),
                    new ReimbursementLedgerStore(accountSet),
                    new ReimbursementHistoryStore(accountSet));
                var list = Assert.IsType<ListBox>(view.FindName("LedgerGrid"));
                var printerCombo = Assert.IsType<ComboBox>(view.FindName("ReprintPrinterCombo"));
                printerCombo.ItemsSource = new[]
                {
                    new PrinterQueueInfo(
                        "测试打印机",
                        "测试打印机",
                        IsDefault: false,
                        PrintQueueStatus.None),
                };
                printerCombo.SelectedIndex = 0;
                list.ItemsSource = new[]
                {
                    new ReimbursementBatchRowViewModel(
                    new[]
                    {
                        new ReimbursementEntry(
                            Guid.NewGuid(),
                            1,
                            "其他",
                            "260806",
                            "测试费用",
                            12.34m,
                            "第 1 页 · 槽位 1",
                            batchId: "RB20260806160000",
                            status: ReimbursementStatus.Printed),
                    }),
                };

                view.Measure(new Size(1360, 820));
                view.Arrange(new Rect(0, 0, 1360, 820));
                view.UpdateLayout();

                printerCombo.ApplyTemplate();
                var selection = Assert.IsType<ContentPresenter>(
                    printerCombo.Template.FindName("SelectionPresenter", printerCombo));
                Assert.Same(printerCombo.ItemTemplate, selection.ContentTemplate);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
                completed.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(completed.Wait(TimeSpan.FromSeconds(10)), "WPF card template did not finish layout.");
        thread.Join();
        Assert.Null(failure);
    }
}
