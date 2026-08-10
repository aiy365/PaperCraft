using System.Text.Json;
using PaperCraft.Core;

namespace PaperCraft.Tests.Core;

public sealed class ReimbursementAiResponseValidatorTests
{
    [Fact]
    public void ValidateAndNormalize_ConvertsEightDigitDateAndPreservesDuplicateMetadata()
    {
        var result = ReimbursementAiResponseValidator.ValidateAndNormalize(
            """
            {
              "entries": [{
                "date": "20260730",
                "summary": "小耳朵12V2A电源适配器 20260730",
                "amount": 16.5,
                "source": "第 1 页 · 槽位 1",
                "attachments": 2,
                "paymentTime": "2026-07-30 10:48:55",
                "merchant": "小耳朵旗舰店",
                "merchantOrderNumber": "T200P5126452131471020531"
              }]
            }
            """);

        Assert.True(result.IsValid, result.Error);
        using var document = JsonDocument.Parse(result.NormalizedJson!);
        var entry = document.RootElement.GetProperty("entries")[0];
        Assert.Equal("260730", entry.GetProperty("date").GetString());
        Assert.Equal("小耳朵12V2A电源适配器 260730", entry.GetProperty("summary").GetString());
        Assert.Equal(16.5m, entry.GetProperty("amount").GetDecimal());
        Assert.Equal("T200P5126452131471020531", entry.GetProperty("orderNumber").GetString());
    }

    [Fact]
    public void ValidateAndNormalize_AcceptsEmptyEntriesAndKeepsObjectContract()
    {
        var result = ReimbursementAiResponseValidator.ValidateAndNormalize(
            """{"entries":[]}""");

        Assert.True(result.IsValid, result.Error);
        using var document = JsonDocument.Parse(result.NormalizedJson!);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.Empty(document.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Empty(ReimbursementDraftParser.Parse(result.NormalizedJson!, 1));
    }

    [Theory]
    [InlineData("202607")]
    [InlineData("2026-07-30")]
    [InlineData("260231")]
    public void ValidateAndNormalize_RejectsUnsafeDates(string date)
    {
        var result = ReimbursementAiResponseValidator.ValidateAndNormalize(
            $$"""
            {"entries":[{"date":"{{date}}","summary":"测试商品","amount":10,"source":"第 1 页 · 槽位 1","attachments":1}]}
            """);

        Assert.False(result.IsValid);
        Assert.Contains("日期", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateAndNormalize_RejectsZeroAmountAndInvalidSource()
    {
        var result = ReimbursementAiResponseValidator.ValidateAndNormalize(
            """{"entries":[{"date":"260730","summary":"测试商品","amount":0,"source":"图片1","attachments":1}]}""");

        Assert.False(result.IsValid);
        Assert.Contains("金额", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalizedJson_IsAcceptedByDraftParserWithMetadata()
    {
        var validation = ReimbursementAiResponseValidator.ValidateAndNormalize(
            """
            [{"date":"260730","summary":"小耳朵电源适配器","amount":16.50,"source":"第 2 页 · 槽位 1","attachments":1,"payment_time":"2026-07-30 10:48:55","order_number":"ORDER-1"}]
            """);

        var entry = Assert.Single(ReimbursementDraftParser.Parse(validation.NormalizedJson!, 12));
        Assert.Equal("260730", entry.DateText);
        Assert.Equal("小耳朵电源适配器 260730", entry.Summary);
        Assert.Equal("2026-07-30 10:48:55", entry.PaymentTimeText);
        Assert.Equal("ORDER-1", entry.OrderNumber);
    }
}
