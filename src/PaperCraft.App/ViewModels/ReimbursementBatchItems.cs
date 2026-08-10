using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        NumberText = string.Join(
            " ",
            entries
                .OrderBy(static entry => entry.Number)
                .Select(static entry => $"n{entry.Number:D4}"));
        var dates = entries
            .Select(ResolveDateText)
            .Where(static date => !string.IsNullOrWhiteSpace(date))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        DateText = dates.Length == 0 ? "待确认" : string.Join(" / ", dates);
        SummaryText = string.Join("、", entries.Select(static entry => entry.Summary).Where(static summary => !string.IsNullOrWhiteSpace(summary)));
        ItemCount = entries.Count;
        AttachmentCount = entries.Sum(static entry => entry.AttachmentCount);
        Amount = entries.Sum(static entry => entry.Amount);
        ReprintCount = entries.Min(static entry => entry.ReprintCount);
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

    public bool MatchesSearch(string? query)
    {
        var text = query?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return true;
        }

        if (NumberText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            BatchIdText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            DateText.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            SummaryText.Contains(text, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var moneyQuery = NormalizeMoneyQuery(text);
        if (moneyQuery.Length == 0)
        {
            return false;
        }

        if (AmountText.Contains(moneyQuery, StringComparison.OrdinalIgnoreCase) ||
            Entries.Any(entry => entry.Amount
                .ToString("0.00", CultureInfo.InvariantCulture)
                .Contains(moneyQuery, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return decimal.TryParse(
                   moneyQuery,
                   NumberStyles.Number,
                   CultureInfo.InvariantCulture,
                   out var amount) &&
               (Amount == amount || Entries.Any(entry => entry.Amount == amount));
    }

    internal static string ResolveDateText(ReimbursementEntry entry)
    {
        var normalized = ReimbursementDuplicateFingerprint.NormalizeDate(entry.DateText);
        if (normalized.Length == 6)
        {
            return normalized;
        }

        var summaryDate = Regex.Match(
            entry.Summary,
            @"(?<!\d)(?<date>\d{6})(?!\d)",
            RegexOptions.CultureInvariant);
        return summaryDate.Success
            ? summaryDate.Groups["date"].Value
            : entry.DateText;
    }

    private static string CreateStatusText(IReadOnlyList<ReimbursementEntry> entries)
    {
        var statuses = entries.Select(static entry => entry.Status).Distinct().ToArray();
        return statuses.Length == 1
            ? ReimbursementStatusRules.ToDisplayText(statuses[0])
            : "部分完成";
    }

    private static string NormalizeMoneyQuery(string query) =>
        query
            .Replace("¥", string.Empty, StringComparison.Ordinal)
            .Replace("￥", string.Empty, StringComparison.Ordinal)
            .Replace(",", string.Empty, StringComparison.Ordinal)
            .Replace("，", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
}

public sealed class ReimbursementBatchEditItem
{
    private ImageSource? _evidencePreview;
    private bool _evidencePreviewLoaded;

    public ReimbursementBatchEditItem(ReimbursementEntry entry)
    {
        Original = entry ?? throw new ArgumentNullException(nameof(entry));
        NumberText = $"n{entry.Number:D4}";
        DateText = ReimbursementBatchRowViewModel.ResolveDateText(entry);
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

    public string EvidenceFileName => string.IsNullOrWhiteSpace(Original.ArchivedEvidencePath)
        ? string.Empty
        : Path.GetFileName(Original.ArchivedEvidencePath);

    public bool HasEvidenceFile =>
        !string.IsNullOrWhiteSpace(Original.ArchivedEvidencePath) &&
        File.Exists(Original.ArchivedEvidencePath);

    public string EvidenceStatusText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Original.ArchivedEvidencePath))
            {
                return "该项目没有绑定归档凭证，可能是人工录入或历史导入记录。";
            }

            return File.Exists(Original.ArchivedEvidencePath)
                ? "归档凭证"
                : "归档凭证文件已不存在，请检查归档目录或备份。";
        }
    }

    public ImageSource? EvidencePreview
    {
        get
        {
            if (_evidencePreviewLoaded)
            {
                return _evidencePreview;
            }

            _evidencePreviewLoaded = true;
            if (!HasEvidenceFile)
            {
                return null;
            }

            try
            {
                using var stream = new FileStream(
                    Original.ArchivedEvidencePath!,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                // The manager shows this image in a large evidence tooltip. Keep enough
                // source pixels for high-DPI displays while still bounding cached memory.
                bitmap.DecodePixelWidth = 2000;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                _evidencePreview = bitmap;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
            {
                _evidencePreview = null;
            }

            return _evidencePreview;
        }
    }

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
