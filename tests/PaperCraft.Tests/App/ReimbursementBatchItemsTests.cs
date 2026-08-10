using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementBatchItemsTests
{
    [Fact]
    public void BatchRow_ListsEveryNumberAndEveryDistinctExpenseDate()
    {
        var entries = new[]
        {
            CreateEntry(6, "260505", "网卡 260505"),
            CreateEntry(7, "260506", "粉盒 260506"),
        };

        var row = new ReimbursementBatchRowViewModel(entries);

        Assert.Equal("n0006 n0007", row.NumberText);
        Assert.Equal("260505 / 260506", row.DateText);
    }

    [Fact]
    public void BatchRow_RecoversLegacyDateFromSummaryForDisplayAndEdit()
    {
        var entry = CreateEntry(5, "16.50", "260730 小耳朵电源适配器");

        var row = new ReimbursementBatchRowViewModel([entry]);
        var editItem = new ReimbursementBatchEditItem(entry);

        Assert.Equal("260730", row.DateText);
        Assert.Equal("260730", editItem.DateText);
    }

    [Theory]
    [InlineData("31.20")]
    [InlineData("￥31.2")]
    [InlineData("¥1,031.20")]
    public void BatchRow_SearchesBatchTotalAndIndividualItemAmounts(string query)
    {
        var first = CreateEntry(6, "260505", "网卡 260505") with { Amount = 31.20m };
        var second = CreateEntry(7, "260506", "粉盒 260506") with { Amount = 1000m };
        var row = new ReimbursementBatchRowViewModel([first, second]);

        Assert.True(row.MatchesSearch(query));
    }

    [Fact]
    public void BatchRow_AmountSearchDoesNotMatchUnrelatedAmount()
    {
        var row = new ReimbursementBatchRowViewModel([CreateEntry(6, "260505", "网卡 260505")]);

        Assert.False(row.MatchesSearch("999.99"));
    }

    [Fact]
    public void BatchRow_ReprintCountRepresentsWholeFormInsteadOfSummingEveryItem()
    {
        var first = CreateEntry(6, "260505", "网卡 260505") with { ReprintCount = 2 };
        var second = CreateEntry(7, "260506", "粉盒 260506") with { ReprintCount = 2 };

        var row = new ReimbursementBatchRowViewModel([first, second]);

        Assert.Equal(2, row.ReprintCount);
        Assert.Equal("2", row.ReprintText);
    }

    [Fact]
    public void BatchRow_ReprintCountUsesOnlyReprintsSharedByEveryItem()
    {
        var first = CreateEntry(6, "260505", "网卡 260505") with { ReprintCount = 2 };
        var second = CreateEntry(7, "260506", "粉盒 260506") with { ReprintCount = 1 };

        var row = new ReimbursementBatchRowViewModel([first, second]);

        Assert.Equal(1, row.ReprintCount);
    }

    [Fact]
    public void EditItem_ExplainsWhenManualEntryHasNoArchivedEvidence()
    {
        var item = new ReimbursementBatchEditItem(CreateEntry(8, "260508", "人工费用 260508"));

        Assert.False(item.HasEvidenceFile);
        Assert.Null(item.EvidencePreview);
        Assert.Contains("没有绑定归档凭证", item.EvidenceStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void EditItem_ExplainsWhenArchivedEvidenceFileWasMoved()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png");
        var entry = CreateEntry(9, "260509", "历史费用 260509") with
        {
            ArchivedEvidencePath = missingPath,
        };
        var item = new ReimbursementBatchEditItem(entry);

        Assert.False(item.HasEvidenceFile);
        Assert.Equal(Path.GetFileName(missingPath), item.EvidenceFileName);
        Assert.Contains("已不存在", item.EvidenceStatusText, StringComparison.Ordinal);
    }

    private static ReimbursementEntry CreateEntry(int number, string dateText, string summary) =>
        new(
            Guid.NewGuid(),
            number,
            "其他",
            dateText,
            summary,
            number,
            $"第 1 页 · 槽位 {number}",
            batchId: "RB20260804120000",
            status: ReimbursementStatus.Printed);
}
