using System.Globalization;
using PaperCraft.Core;

namespace PaperCraft.App.ViewModels;

public sealed class ReimbursementBatchRowViewModel
{
    public ReimbursementBatchRowViewModel(IReadOnlyList<ReimbursementEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            throw new ArgumentException("报销单批次不能没有条目。", nameof(entries));
        }

        Entries = entries;
        BatchKey = entries[0].BatchId is { Length: > 0 } batchId
            ? $"batch:{batchId}"
            : $"entry:{entries[0].Id:N}";
        BatchIdText = entries[0].BatchId ?? "单条记录";
        var firstNumber = entries.Min(static entry => entry.Number);
        var lastNumber = entries.Max(static entry => entry.Number);
        NumberText = firstNumber == lastNumber
            ? $"n{firstNumber:D4}"
            : $"n{firstNumber:D4}–n{lastNumber:D4}";
        DateText = entries
            .Select(static entry => entry.DateText)
            .FirstOrDefault(static date => !string.IsNullOrWhiteSpace(date))
            ?? "待确认";
        SummaryText = string.Join("、", entries.Select(static entry => entry.Summary).Where(static summary => !string.IsNullOrWhiteSpace(summary)));
        ItemCount = entries.Count;
        AttachmentCount = entries.Sum(static entry => entry.AttachmentCount);
        Amount = entries.Sum(static entry => entry.Amount);
        ReprintCount = entries.Sum(static entry => entry.ReprintCount);
        StatusText = CreateStatusText(entries);
        var distinctStatuses = entries.Select(static entry => entry.Status).Distinct().ToArray();
        Status = distinctStatuses.Length == 1 ? distinctStatuses[0] : null;
        SortNumber = firstNumber;
        IssueTimestamp = entries.Select(static entry => entry.PrintedAt ?? entry.CreatedAt).Where(static value => value is not null).OrderBy(static value => value).FirstOrDefault();
    }

    public IReadOnlyList<ReimbursementEntry> Entries { get; }

    public string BatchKey { get; }

    public string BatchIdText { get; }

    public string NumberText { get; }

    public string DateText { get; }

    public string SummaryText { get; }

    public int ItemCount { get; }

    public string ItemCountText => $"{ItemCount} 项";

    public int AttachmentCount { get; }

    public decimal Amount { get; }

    public string AmountText => Amount.ToString("0.00", CultureInfo.InvariantCulture);

    public int ReprintCount { get; }

    public string ReprintText => ReprintCount == 0 ? "—" : ReprintCount.ToString(CultureInfo.InvariantCulture);

    public ReimbursementStatus? Status { get; }

    public string StatusText { get; }

    public int SortNumber { get; }

    public DateTimeOffset? IssueTimestamp { get; }

    private static string CreateStatusText(IReadOnlyList<ReimbursementEntry> entries)
    {
        var statuses = entries.Select(static entry => entry.Status).Distinct().ToArray();
        return statuses.Length == 1
            ? ReimbursementStatusRules.ToDisplayText(statuses[0])
            : "部分完成";
    }
}

public sealed class ReimbursementBatchEditItem
{
    public ReimbursementBatchEditItem(ReimbursementEntry entry)
    {
        Original = entry ?? throw new ArgumentNullException(nameof(entry));
        NumberText = $"n{entry.Number:D4}";
        DateText = entry.DateText;
        Summary = entry.Summary;
        AttachmentCountText = entry.AttachmentCount.ToString(CultureInfo.InvariantCulture);
        AmountText = entry.Amount.ToString("0.00", CultureInfo.InvariantCulture);
    }

    public ReimbursementEntry Original { get; }

    public string NumberText { get; }

    public string DateText { get; set; }

    public string Summary { get; set; }

    public string AttachmentCountText { get; set; }

    public string AmountText { get; set; }

    public bool TryCreateReplacement(out ReimbursementEntry replacement, out string error)
    {
        replacement = Original;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(DateText) || string.IsNullOrWhiteSpace(Summary))
        {
            error = $"{NumberText} 的日期和费用内容不能为空。";
            return false;
        }

        if (!int.TryParse(AttachmentCountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var attachmentCount) || attachmentCount <= 0)
        {
            error = $"{NumberText} 的张数必须是正整数。";
            return false;
        }

        if (!decimal.TryParse(AmountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            error = $"{NumberText} 的金额必须是大于 0 的数字。";
            return false;
        }

        replacement = Original with
        {
            DateText = DateText.Trim(),
            Summary = Summary.Trim(),
            AttachmentCount = attachmentCount,
            Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero),
        };
        return true;
    }
}
