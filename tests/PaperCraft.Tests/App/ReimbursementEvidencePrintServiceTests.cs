using PaperCraft.App.Services.Reimbursement;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementEvidencePrintServiceTests
{
    [Fact]
    public void CreatePrintItems_DeduplicatesSharedEvidenceAndCountsMissingFiles()
    {
        var existingPath = Path.GetTempFileName();
        try
        {
            var first = CreateEntry(1, existingPath);
            var second = CreateEntry(2, existingPath);
            var missing = CreateEntry(3, existingPath + ".missing");

            var items = ReimbursementEvidencePrintService.CreatePrintItems(
                [first, second, missing],
                out var missingCount);

            var item = Assert.Single(items);
            Assert.Contains("n0001 n0002", item.Title);
            Assert.Equal(1, missingCount);
        }
        finally
        {
            File.Delete(existingPath);
        }
    }

    private static ReimbursementEntry CreateEntry(int number, string path) =>
        new(
            Guid.NewGuid(),
            number,
            "其他",
            "260806",
            $"费用 {number}",
            number,
            $"第 1 页 · 槽位 {number}",
            archivedEvidencePath: path,
            status: ReimbursementStatus.Printed,
            batchId: "RB-TEST");
}
