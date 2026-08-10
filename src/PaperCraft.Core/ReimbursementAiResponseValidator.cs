using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PaperCraft.Core;

public sealed record ReimbursementAiValidationResult(
    bool IsValid,
    string? NormalizedJson,
    string Error)
{
    public static ReimbursementAiValidationResult Success(string normalizedJson) =>
        new(true, normalizedJson, string.Empty);

    public static ReimbursementAiValidationResult Failure(string error) =>
        new(false, null, error);
}

public static partial class ReimbursementAiResponseValidator
{
    private static readonly JsonSerializerOptions OutputOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static ReimbursementAiValidationResult ValidateAndNormalize(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            return ReimbursementAiValidationResult.Failure("回复为空");
        }

        var candidate = StripCodeFence(response.Trim());
        try
        {
            using var document = JsonDocument.Parse(candidate);
            var entries = GetEntries(document.RootElement);
            if (entries.ValueKind != JsonValueKind.Array)
            {
                return ReimbursementAiValidationResult.Failure(
                    "根元素必须是包含 entries 数组的 JSON 对象");
            }

            var normalized = new List<Dictionary<string, object?>>(entries.GetArrayLength());
            var index = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                index++;
                var result = NormalizeEntry(entry, index);
                if (!result.IsValid)
                {
                    return ReimbursementAiValidationResult.Failure(result.Error);
                }

                normalized.Add(result.Entry!);
            }

            return ReimbursementAiValidationResult.Success(
                JsonSerializer.Serialize(
                    new Dictionary<string, object?>
                    {
                        ["entries"] = normalized,
                    },
                    OutputOptions));
        }
        catch (JsonException exception)
        {
            return ReimbursementAiValidationResult.Failure($"JSON 无法解析：{exception.Message}");
        }
    }

    private static EntryNormalizationResult NormalizeEntry(JsonElement entry, int index)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return EntryNormalizationResult.Failure($"第 {index} 项不是 JSON 对象");
        }

        var rawDate = GetString(entry, "date", "expenseDate", "付款日期");
        if (!TryNormalizeDate(rawDate, out var date))
        {
            return EntryNormalizationResult.Failure(
                $"第 {index} 项日期必须是有效的 YYMMDD，当前为“{rawDate ?? "空"}”");
        }

        var summary = NormalizeSummary(GetString(entry, "summary", "expense", "费用内容"), date);
        if (string.IsNullOrWhiteSpace(summary))
        {
            return EntryNormalizationResult.Failure($"第 {index} 项费用内容为空");
        }

        if (summary.Length > 40)
        {
            return EntryNormalizationResult.Failure($"第 {index} 项费用内容超过 40 个字符");
        }

        if (!TryGetDecimal(entry, out var amount, "amount", "金额") || amount <= 0)
        {
            return EntryNormalizationResult.Failure($"第 {index} 项金额必须是大于 0 的数字");
        }

        var source = NormalizeWhitespace(GetString(entry, "source", "sourceSlot", "来源槽位"));
        if (ReimbursementDraftParser.TryParseSource(source, out var sourcePage, out var sourceSlot))
        {
            source = ReimbursementDraftParser.FormatSourceLabel(sourcePage, sourceSlot);
        }
        else if (!string.Equals(source, "人工录入", StringComparison.Ordinal))
        {
            return EntryNormalizationResult.Failure(
                $"第 {index} 项来源必须是“第 X 页 · 槽位 Y”或“人工录入”");
        }

        if (!TryGetInt(entry, out var attachments, "attachments", "attachmentCount", "张数"))
        {
            attachments = 1;
        }

        if (attachments is < 1 or > 99)
        {
            return EntryNormalizationResult.Failure($"第 {index} 项附件张数必须是 1–99 的整数");
        }

        var orderNumber = FirstNonEmpty(
            GetString(entry, "orderNumber", "order_number", "订单号"),
            GetString(entry, "merchantOrderNumber", "merchant_order_number", "商户订单号"));
        var normalized = new Dictionary<string, object?>
        {
            ["date"] = date,
            ["summary"] = summary,
            ["amount"] = decimal.Round(amount, 2, MidpointRounding.AwayFromZero),
            ["source"] = source,
            ["attachments"] = attachments,
        };
        AddOptional(normalized, "paymentTime", GetString(entry, "paymentTime", "payment_time", "付款时间"));
        AddOptional(normalized, "merchant", GetString(entry, "merchant", "商户"));
        AddOptional(normalized, "orderNumber", orderNumber);
        AddOptional(normalized, "invoiceNumber", GetString(entry, "invoiceNumber", "invoice_number", "发票号码"));
        return EntryNormalizationResult.Success(normalized);
    }

    private static JsonElement GetEntries(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root;
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "entries", "items", "reimbursements", "报销条目" })
            {
                if (root.TryGetProperty(name, out var entries))
                {
                    return entries;
                }
            }
        }

        return default;
    }

    private static bool TryNormalizeDate(string? raw, out string normalized)
    {
        normalized = string.Empty;
        var value = NormalizeWhitespace(raw);
        if (string.Equals(value, "待确认", StringComparison.Ordinal))
        {
            normalized = value;
            return true;
        }

        if (value.Length == 8 &&
            (value.StartsWith("19", StringComparison.Ordinal) ||
             value.StartsWith("20", StringComparison.Ordinal)))
        {
            value = value[2..];
        }

        if (!SixDigitsPattern().IsMatch(value) ||
            !DateTime.TryParseExact(
                $"20{value}",
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _))
        {
            return false;
        }

        normalized = value;
        return true;
    }

    private static string NormalizeSummary(string? raw, string date)
    {
        var summary = NormalizeWhitespace(raw);
        if (string.IsNullOrWhiteSpace(summary))
        {
            return string.Empty;
        }

        summary = TrailingDatePattern().Replace(summary, string.Empty).Trim();
        return string.Equals(date, "待确认", StringComparison.Ordinal)
            ? $"{summary} 待确认"
            : $"{summary} {date}";
    }

    private static string? GetString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var property))
            {
                continue;
            }

            return property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number => property.GetRawText(),
                _ => null,
            };
        }

        return null;
    }

    private static bool TryGetDecimal(JsonElement element, out decimal value, params string[] names)
    {
        value = default;
        var raw = GetString(element, names);
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetInt(JsonElement element, out int value, params string[] names)
    {
        value = default;
        var raw = GetString(element, names);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static void AddOptional(Dictionary<string, object?> target, string name, string? value)
    {
        value = NormalizeWhitespace(value);
        if (!string.IsNullOrWhiteSpace(value) && !string.Equals(value, "null", StringComparison.OrdinalIgnoreCase))
        {
            target[name] = value;
        }
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.Select(NormalizeWhitespace).FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string NormalizeWhitespace(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : WhitespacePattern().Replace(value.Trim(), " ");

    private static string StripCodeFence(string value) =>
        value.StartsWith("```", StringComparison.Ordinal)
            ? Regex.Replace(value, @"^```(?:json)?\s*|\s*```$", string.Empty, RegexOptions.IgnoreCase).Trim()
            : value;

    private sealed record EntryNormalizationResult(
        bool IsValid,
        Dictionary<string, object?>? Entry,
        string Error)
    {
        public static EntryNormalizationResult Success(Dictionary<string, object?> entry) =>
            new(true, entry, string.Empty);

        public static EntryNormalizationResult Failure(string error) =>
            new(false, null, error);
    }

    [GeneratedRegex(@"^\d{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex SixDigitsPattern();

    [GeneratedRegex(@"(?:\s+(?:\d{6}|\d{8}|待确认))+$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingDatePattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespacePattern();
}
