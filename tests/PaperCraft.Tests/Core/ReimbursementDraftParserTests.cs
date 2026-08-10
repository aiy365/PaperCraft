using PaperCraft.Core;

namespace PaperCraft.Tests.Core;

public sealed class ReimbursementDraftParserTests
{
    [Fact]
    public void Parse_UsesJsonContractWithoutConfusingAttachmentCountAndAmount()
    {
        const string text = """
            [
              {
                "date": "260730",
                "summary": "小耳朵12V2A电源适配器",
                "amount": 16.50,
                "source": "第 1 页 · 槽位 1",
                "attachments": 1
              }
            ]
            """;

        var entry = Assert.Single(ReimbursementDraftParser.Parse(text, startingNumber: 18));

        Assert.Equal(18, entry.Number);
        Assert.Equal("260730", entry.DateText);
        Assert.Equal("小耳朵12V2A电源适配器 260730", entry.Summary);
        Assert.Equal(16.50m, entry.Amount);
        Assert.Equal(1, entry.AttachmentCount);
        Assert.Equal(1, entry.SourcePageNumber);
        Assert.Equal(1, entry.SourceSlotNumber);
    }

    [Fact]
    public void Parse_RepairsLegacyLooseLineAndDoesNotUseSlotNumberAsAmount()
    {
        const string text = "[260730 小耳朵12V2A电源适配器 16.50 第 1 页 · 槽位 1]";

        var entry = Assert.Single(ReimbursementDraftParser.Parse(text, startingNumber: 19));

        Assert.Equal("260730", entry.DateText);
        Assert.Equal("小耳朵12V2A电源适配器 260730", entry.Summary);
        Assert.Equal(16.50m, entry.Amount);
        Assert.Equal(1, entry.SourcePageNumber);
        Assert.Equal(1, entry.SourceSlotNumber);
    }

    [Fact]
    public void Parse_LeavesManualSourceVisibleForUserCorrection()
    {
        const string text = """
            [{"date":"260506","summary":"粉盒套装 260506","amount":140.99,"source":"人工待指定","attachments":1}]
            """;

        var entry = Assert.Single(ReimbursementDraftParser.Parse(text, startingNumber: 20));

        Assert.Equal("人工待指定", entry.SourceLabel);
        Assert.Null(entry.SourcePageNumber);
        Assert.Null(entry.SourceSlotNumber);
    }

    [Fact]
    public void Parse_UsesCurrentFourColumnExpenseFormatAndDefaultsAttachmentCount()
    {
        const string text = "260725\tChatGPT Plus成品号\t16.23\t第 2 页 · 槽位 1";

        var entries = ReimbursementDraftParser.Parse(text, startingNumber: 32);

        var entry = Assert.Single(entries);
        Assert.Equal(32, entry.Number);
        Assert.Equal("其他", entry.Category);
        Assert.Equal("260725", entry.DateText);
        Assert.Equal("ChatGPT Plus成品号 260725", entry.Summary);
        Assert.Equal(1, entry.AttachmentCount);
        Assert.Equal(16.23m, entry.Amount);
        Assert.Equal(2, entry.SourcePageNumber);
        Assert.Equal(1, entry.SourceSlotNumber);
    }

    [Fact]
    public void Parse_UsesStructuredAiRowsAndAssignsNumbers()
    {
        const string text = """
            类型	日期	摘要	金额	来源槽位
            软件与云服务	2026-07-25	ChatGPT Plus 月卡	93.00	第 1 页 · 槽位 2
            交通差旅	2026-07-24	停车费	3	第 1 页 · 槽位 1
            """;

        var entries = ReimbursementDraftParser.Parse(text, startingNumber: 655);

        Assert.Equal(2, entries.Count);
        Assert.Equal(655, entries[0].Number);
        Assert.Equal("软件与云服务", entries[0].Category);
        Assert.Equal("2026-07-25", entries[0].DateText);
        Assert.Equal("ChatGPT Plus 月卡 260725", entries[0].Summary);
        Assert.Equal(93.00m, entries[0].Amount);
        Assert.Equal("第 1 页 · 槽位 2", entries[0].SourceLabel);
        Assert.Equal(1, entries[0].SourcePageNumber);
        Assert.Equal(2, entries[0].SourceSlotNumber);
        Assert.Equal(656, entries[1].Number);
        Assert.Equal(3m, entries[1].Amount);
    }

    [Fact]
    public void Parse_FallsBackToLooseOcrSegments()
    {
        const string text = """
            【第 1 页 · 槽位 1】
            支付时间 2026-07-24
            商品说明 停车费
            支付金额 ￥3.00

            【第 1 页 · 槽位 2】
            ChatGPT plus 月卡260610
            实付：93
            """;

        var entries = ReimbursementDraftParser.Parse(text, startingNumber: 10);

        Assert.Equal(2, entries.Count);
        Assert.Equal(10, entries[0].Number);
        Assert.Equal("交通差旅", entries[0].Category);
        Assert.Equal("2026-07-24", entries[0].DateText);
        Assert.Equal(3m, entries[0].Amount);
        Assert.Equal("第 1 页 · 槽位 1", entries[0].SourceLabel);
        Assert.Equal(1, entries[0].SourcePageNumber);
        Assert.Equal(1, entries[0].SourceSlotNumber);
        Assert.Equal("软件与云服务", entries[1].Category);
        Assert.Equal(93m, entries[1].Amount);
    }

    [Fact]
    public void Ledger_UsesIndependentNumbersAndSequentialStatuses()
    {
        var timestamp = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var entry = new ReimbursementEntry(
            Guid.NewGuid(),
            42,
            "软件与云服务",
            "2026-08-02",
            "AI 订阅",
            99.5m,
            "第 1 页 · 槽位 1")
            .MarkPrinted("RB20260803100000", @"C:\archive\260802_0042.png", timestamp);

        var ledger = ReimbursementLedger.Empty().AddPrintedEntries([entry]);

        Assert.Equal(43, ledger.NextNumber);
        Assert.Equal(ReimbursementStatus.Printed, ledger.Entries[0].Status);
        ledger = ledger.UpdateStatus(entry.Id, ReimbursementStatus.Reimbursed, timestamp);
        ledger = ledger.UpdateStatus(entry.Id, ReimbursementStatus.Reconciled, timestamp);
        Assert.Equal(ReimbursementStatus.Reconciled, ledger.Entries[0].Status);
        Assert.Throws<InvalidOperationException>(() =>
            ledger.UpdateStatus(entry.Id, ReimbursementStatus.Printed, timestamp));
    }

    [Fact]
    public void MarkPrinted_AllowsManualEntryWithoutArchivedEvidence()
    {
        var timestamp = new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.FromHours(8));
        var entry = new ReimbursementEntry(
                Guid.NewGuid(),
                43,
                "其他",
                "260804",
                "手工费用 260804",
                25m,
                "人工录入")
            .MarkPrinted("RB20260804100000", null, timestamp);

        Assert.Equal(ReimbursementStatus.Printed, entry.Status);
        Assert.Null(entry.ArchivedEvidencePath);
        Assert.Equal("RB20260804100000", entry.BatchId);
    }

    [Fact]
    public void EvidenceFileName_UsesExpenseDateAndSanitizesName()
    {
        var entry = new ReimbursementEntry(
            Guid.NewGuid(),
            7,
            "软件/云服务",
            "2026-07-25",
            "ChatGPT: Plus 月卡 * 测试",
            93m,
            "第 1 页 · 槽位 2");

        var fileName = ReimbursementFileName.CreateEvidenceFileName(
            entry,
            new DateTimeOffset(2026, 8, 3, 9, 0, 0, TimeSpan.FromHours(8)));

        Assert.Equal("260725_0007_软件_云服务_93.00_ChatGPT_Plus月卡_测试.png", fileName);
    }

    [Fact]
    public void ChineseAmountFormatter_FormatsRmb()
    {
        Assert.Equal("玖拾叁元整", ChineseAmountFormatter.FormatRmb(93m));
        Assert.Equal("壹仟零贰元叁角肆分", ChineseAmountFormatter.FormatRmb(1002.34m));
    }

    [Fact]
    public void DuplicateDetector_BlocksHistoricalSameDateAmountAndSummary()
    {
        var timestamp = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var historical = new ReimbursementEntry(
                Guid.NewGuid(),
                31,
                "软件服务",
                "2026-07-25",
                "ChatGPT Plus成品号",
                16.23m,
                "第 1 页 · 槽位 1",
                status: ReimbursementStatus.Printed,
                archivedEvidencePath: @"C:\archive\260725_0031.png",
                printedAt: timestamp);
        var candidate = new ReimbursementEntry(
            Guid.NewGuid(),
            32,
            "软件服务",
            "260725",
            "ChatGPT Plus 成品号",
            16.23m,
            "第 2 页 · 槽位 1");

        var matches = ReimbursementDuplicateDetector.FindMatches(
            [candidate],
            [historical],
            includeLowRisk: true);

        var match = Assert.Single(matches);
        Assert.True(match.IsBlocking);
        Assert.Equal(ReimbursementDuplicateSeverity.Confirmed, match.Severity);
    }

    [Fact]
    public void DuplicateDetector_TreatsSameDateAmountDifferentSummaryAsLowRisk()
    {
        var historical = new ReimbursementEntry(
            Guid.NewGuid(),
            31,
            "软件服务",
            "260725",
            "ChatGPT Plus成品号",
            16.23m,
            "第 1 页 · 槽位 1",
            status: ReimbursementStatus.Printed);
        var candidate = new ReimbursementEntry(
            Guid.NewGuid(),
            32,
            "餐饮",
            "260725",
            "工作餐",
            16.23m,
            "第 2 页 · 槽位 1");

        var matches = ReimbursementDuplicateDetector.FindMatches(
            [candidate],
            [historical],
            includeLowRisk: true);

        var match = Assert.Single(matches);
        Assert.False(match.IsBlocking);
        Assert.Equal(ReimbursementDuplicateSeverity.Low, match.Severity);
    }

    [Fact]
    public void DuplicateDetector_IgnoresPresentationDateSuffixInSummary()
    {
        var historical = new ReimbursementEntry(
            Guid.NewGuid(),
            31,
            "办公用品",
            "260506",
            "粉盒鼓架套装",
            140.99m,
            "人工待指定",
            status: ReimbursementStatus.Printed);
        var candidate = new ReimbursementEntry(
            Guid.NewGuid(),
            32,
            "办公用品",
            "260506",
            "粉盒鼓架套装 260506",
            140.99m,
            "人工待指定");

        var match = Assert.Single(ReimbursementDuplicateDetector.FindMatches(
            [candidate],
            [historical],
            includeLowRisk: true));

        Assert.True(match.IsBlocking);
        Assert.Equal(ReimbursementDuplicateSeverity.Confirmed, match.Severity);
    }

    [Fact]
    public void DuplicateDetector_BlocksDuplicateWithinCurrentDraft()
    {
        var first = new ReimbursementEntry(
            Guid.NewGuid(),
            31,
            "软件服务",
            "260725",
            "codex接码",
            1.76m,
            "第 1 页 · 槽位 1");
        var second = new ReimbursementEntry(
            Guid.NewGuid(),
            32,
            "软件服务",
            "2026-07-25",
            "codex 接码",
            1.76m,
            "第 2 页 · 槽位 1");

        var matches = ReimbursementDuplicateDetector.FindMatches(
            [first, second],
            [],
            includeLowRisk: true);

        var match = Assert.Single(matches);
        Assert.True(match.IsSameBatch);
        Assert.True(match.IsBlocking);
    }

    [Fact]
    public void Ledger_AddPrintedEntriesStoresDuplicateKey()
    {
        var timestamp = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var entry = new ReimbursementEntry(
                Guid.NewGuid(),
                31,
                "软件服务",
                "260725",
                "ChatGPT Plus成品号",
                16.23m,
                "第 1 页 · 槽位 1")
            .MarkPrinted("RB20260803100000", @"C:\archive\260725_0031.png", timestamp);

        var ledger = ReimbursementLedger.Empty().AddPrintedEntries([entry]);

        Assert.StartsWith("visible:260725:amount:16.23", ledger.Entries[0].DuplicateKey);
    }
}
