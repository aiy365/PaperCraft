using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PaperCraft.Core;

public enum ReimbursementStatus
{
    Draft,
    Printed,
    Reimbursed,
    Reconciled,
}

public sealed record ReimbursementDraftState(
    ReimbursementEntry Entry,
    bool IncludeInIssue = true);

public sealed record ReimbursementEntry
{
    public ReimbursementEntry(
        Guid id,
        int number,
        string category,
        string dateText,
        string summary,
        decimal amount,
        string sourceLabel,
        int attachmentCount = 1,
        int? sourcePageNumber = null,
        int? sourceSlotNumber = null,
        Guid? sourceAssetId = null,
        string? archivedEvidencePath = null,
        ReimbursementStatus status = ReimbursementStatus.Draft,
        string? batchId = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? printedAt = null,
        DateTimeOffset? reimbursedAt = null,
        DateTimeOffset? reconciledAt = null,
        string? paymentTimeText = null,
        string? merchant = null,
        string? orderNumber = null,
        string? invoiceNumber = null,
        string? duplicateKey = null,
        string? evidenceImageHash = null,
        string? ocrTextHash = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? lastReprintedAt = null,
        int reprintCount = 0)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("The reimbursement entry ID cannot be empty.", nameof(id));
        }

        if (number <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(number));
        }

        if (attachmentCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attachmentCount));
        }

        if (amount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        if (reprintCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reprintCount));
        }

        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        Id = id;
        Number = number;
        Category = NormalizeText(category, fallback: "其他");
        DateText = NormalizeText(dateText);
        Summary = NormalizeText(summary, fallback: "待确认");
        Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        SourceLabel = NormalizeText(sourceLabel);
        AttachmentCount = attachmentCount;
        SourcePageNumber = sourcePageNumber;
        SourceSlotNumber = sourceSlotNumber;
        SourceAssetId = sourceAssetId;
        ArchivedEvidencePath = NormalizeOptionalText(archivedEvidencePath);
        Status = status;
        BatchId = NormalizeOptionalText(batchId);
        CreatedAt = createdAt;
        PrintedAt = printedAt;
        ReimbursedAt = reimbursedAt;
        ReconciledAt = reconciledAt;
        PaymentTimeText = NormalizeOptionalText(paymentTimeText);
        Merchant = NormalizeOptionalText(merchant);
        OrderNumber = NormalizeOptionalText(orderNumber);
        InvoiceNumber = NormalizeOptionalText(invoiceNumber);
        DuplicateKey = NormalizeOptionalText(duplicateKey);
        EvidenceImageHash = NormalizeOptionalText(evidenceImageHash);
        OcrTextHash = NormalizeOptionalText(ocrTextHash);
        UpdatedAt = updatedAt;
        LastReprintedAt = lastReprintedAt;
        ReprintCount = reprintCount;
    }

    public Guid Id { get; init; }

    public int Number { get; init; }

    public string Category { get; init; }

    public string DateText { get; init; }

    public string Summary { get; init; }

    public decimal Amount { get; init; }

    public string SourceLabel { get; init; }

    public int AttachmentCount { get; init; }

    public int? SourcePageNumber { get; init; }

    public int? SourceSlotNumber { get; init; }

    public Guid? SourceAssetId { get; init; }

    public string? ArchivedEvidencePath { get; init; }

    public ReimbursementStatus Status { get; init; }

    public string? BatchId { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? PrintedAt { get; init; }

    public DateTimeOffset? ReimbursedAt { get; init; }

    public DateTimeOffset? ReconciledAt { get; init; }

    public string? PaymentTimeText { get; init; }

    public string? Merchant { get; init; }

    public string? OrderNumber { get; init; }

    public string? InvoiceNumber { get; init; }

    public string? DuplicateKey { get; init; }

    public string? EvidenceImageHash { get; init; }

    public string? OcrTextHash { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public DateTimeOffset? LastReprintedAt { get; init; }

    public int ReprintCount { get; init; }

    public ReimbursementEntry MarkPrinted(
        string batchId,
        string? archivedEvidencePath,
        DateTimeOffset timestamp) =>
        this with
        {
            Status = ReimbursementStatus.Printed,
            BatchId = NormalizeText(batchId, fallback: null),
            ArchivedEvidencePath = NormalizeOptionalText(archivedEvidencePath),
            CreatedAt = CreatedAt ?? timestamp,
            PrintedAt = timestamp,
        };

    public ReimbursementEntry WithStatus(
        ReimbursementStatus nextStatus,
        DateTimeOffset timestamp)
    {
        ReimbursementStatusRules.EnsureCanTransition(Status, nextStatus);
        return nextStatus switch
        {
            ReimbursementStatus.Printed => this with
            {
                Status = nextStatus,
                PrintedAt = PrintedAt ?? timestamp,
            },
            ReimbursementStatus.Reimbursed => this with
            {
                Status = nextStatus,
                ReimbursedAt = timestamp,
            },
            ReimbursementStatus.Reconciled => this with
            {
                Status = nextStatus,
                ReconciledAt = timestamp,
            },
            _ => this with { Status = nextStatus },
        };
    }

    public ReimbursementEntry MarkReprinted(DateTimeOffset timestamp) =>
        this with
        {
            LastReprintedAt = timestamp,
            ReprintCount = checked(ReprintCount + 1),
        };

    private static string NormalizeText(string? text, string? fallback = "") =>
        string.IsNullOrWhiteSpace(text)
            ? fallback ?? string.Empty
            : Regex.Replace(text.Trim(), @"\s+", " ");

    private static string? NormalizeOptionalText(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? null
            : NormalizeText(text);
}

public sealed record ReimbursementLedger(
    int SchemaVersion,
    int NextNumber,
    IReadOnlyList<ReimbursementEntry> Entries)
{
    public const int CurrentSchemaVersion = 2;

    public static ReimbursementLedger Empty() => new(CurrentSchemaVersion, 1, []);

    public ReimbursementLedger AddPrintedEntries(IEnumerable<ReimbursementEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var additions = entries
            .Select(ReimbursementDuplicateFingerprint.EnsureFingerprint)
            .ToArray();
        if (additions.Length == 0)
        {
            return this;
        }

        var existingNumbers = Entries
            .Select(static entry => entry.Number)
            .ToHashSet();
        var duplicate = additions
            .Select(static entry => entry.Number)
            .GroupBy(static number => number)
            .Where(group => group.Count() > 1 || existingNumbers.Contains(group.Key))
            .Select(static group => group.Key)
            .FirstOrDefault();
        if (duplicate > 0)
        {
            throw new InvalidOperationException($"报销编号 {duplicate} 已存在。");
        }

        var allEntries = Entries.Concat(additions).OrderBy(static entry => entry.Number).ToArray();
        var nextNumber = Math.Max(NextNumber, allEntries.Max(static entry => entry.Number) + 1);
        return this with
        {
            NextNumber = nextNumber,
            Entries = allEntries,
        };
    }

    public ReimbursementLedger UpdateStatus(
        Guid entryId,
        ReimbursementStatus nextStatus,
        DateTimeOffset timestamp)
    {
        var updated = false;
        var entries = Entries.Select(entry =>
        {
            if (entry.Id != entryId)
            {
                return entry;
            }

            updated = true;
            return entry.WithStatus(nextStatus, timestamp);
        }).ToArray();
        if (!updated)
        {
            throw new InvalidOperationException("找不到要更新的报销记录。");
        }

        return this with { Entries = entries };
    }

    public ReimbursementLedger UpdateEntry(
        ReimbursementEntry replacement,
        DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var updated = false;
        var entries = Entries.Select(entry =>
        {
            if (entry.Id != replacement.Id)
            {
                return entry;
            }

            if (entry.Number != replacement.Number)
            {
                throw new InvalidOperationException("报销编号是历史记录的唯一标识，不能修改。");
            }

            if (entry.Status != replacement.Status)
            {
                throw new InvalidOperationException("编辑报销内容时不能同时改变报销状态。");
            }

            updated = true;
            return ReimbursementDuplicateFingerprint.EnsureFingerprint(replacement with
            {
                BatchId = entry.BatchId,
                CreatedAt = entry.CreatedAt,
                PrintedAt = entry.PrintedAt,
                ReimbursedAt = entry.ReimbursedAt,
                ReconciledAt = entry.ReconciledAt,
                UpdatedAt = timestamp,
                LastReprintedAt = entry.LastReprintedAt,
                ReprintCount = entry.ReprintCount,
                DuplicateKey = null,
            });
        }).ToArray();
        if (!updated)
        {
            throw new InvalidOperationException("找不到要编辑的报销记录。");
        }

        return this with { Entries = entries };
    }

    public ReimbursementLedger MarkReprinted(
        IEnumerable<Guid> entryIds,
        DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        var ids = entryIds.ToHashSet();
        if (ids.Count == 0)
        {
            return this;
        }

        var matched = 0;
        var entries = Entries.Select(entry =>
        {
            if (!ids.Contains(entry.Id))
            {
                return entry;
            }

            matched++;
            return entry.MarkReprinted(timestamp);
        }).ToArray();
        if (matched != ids.Count)
        {
            throw new InvalidOperationException("部分待重打报销记录已经不存在。");
        }

        return this with { Entries = entries };
    }

    public ReimbursementLedger ReassignBatches(
        IReadOnlyDictionary<Guid, string> batchAssignments,
        DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(batchAssignments);
        if (batchAssignments.Count == 0)
        {
            return this;
        }

        var normalizedAssignments = batchAssignments.ToDictionary(
            static assignment => assignment.Key,
            static assignment => string.IsNullOrWhiteSpace(assignment.Value)
                ? throw new ArgumentException("拆分后的报销单批次不能为空。", nameof(batchAssignments))
                : assignment.Value.Trim());
        var matched = 0;
        var entries = Entries.Select(entry =>
        {
            if (!normalizedAssignments.TryGetValue(entry.Id, out var batchId))
            {
                return entry;
            }

            matched++;
            return entry with
            {
                BatchId = batchId,
                UpdatedAt = timestamp,
            };
        }).ToArray();
        if (matched != normalizedAssignments.Count)
        {
            throw new InvalidOperationException("部分待拆分报销记录已经不存在。");
        }

        return this with { Entries = entries };
    }

    public ReimbursementLedger RemoveEntries(IEnumerable<Guid> entryIds)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        var ids = entryIds.ToHashSet();
        if (ids.Count == 0)
        {
            return this;
        }

        var remaining = Entries.Where(entry => !ids.Contains(entry.Id)).ToArray();
        if (remaining.Length == Entries.Count)
        {
            throw new InvalidOperationException("找不到要删除的报销记录。");
        }

        return this with { Entries = remaining };
    }
}

public static class ReimbursementStatusRules
{
    public static string ToDisplayText(ReimbursementStatus status) =>
        status switch
        {
            ReimbursementStatus.Draft => "草稿",
            ReimbursementStatus.Printed => "已打印",
            ReimbursementStatus.Reimbursed => "已报销",
            ReimbursementStatus.Reconciled => "已销账",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };

    public static ReimbursementStatus? GetNextStatus(ReimbursementStatus status) =>
        status switch
        {
            ReimbursementStatus.Draft => ReimbursementStatus.Printed,
            ReimbursementStatus.Printed => ReimbursementStatus.Reimbursed,
            ReimbursementStatus.Reimbursed => ReimbursementStatus.Reconciled,
            ReimbursementStatus.Reconciled => null,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };

    public static void EnsureCanTransition(
        ReimbursementStatus currentStatus,
        ReimbursementStatus nextStatus)
    {
        if (nextStatus == currentStatus)
        {
            return;
        }

        if (GetNextStatus(currentStatus) != nextStatus)
        {
            throw new InvalidOperationException(
                $"报销状态只能按“草稿 → 已打印 → 已报销 → 已销账”顺序流转，不能从“{ToDisplayText(currentStatus)}”改到“{ToDisplayText(nextStatus)}”。");
        }
    }
}

public enum HistoricalReimbursementConfidence
{
    Low = 1,
    Medium = 2,
    High = 3,
}

public sealed record HistoricalReimbursementRecord(
    Guid Id,
    string DateText,
    string Summary,
    decimal Amount,
    string SourceLabel,
    string SourceKey,
    HistoricalReimbursementConfidence Confidence,
    DateTimeOffset ImportedAt,
    string? PaymentTimeText = null,
    string? Merchant = null,
    string? OrderNumber = null,
    string? InvoiceNumber = null,
    string? RawText = null);

public sealed record HistoricalReimbursementImportBatch(
    string Id,
    DateTimeOffset ImportedAt,
    IReadOnlyList<string> SourceFiles,
    int ImportedCount,
    int SkippedCount,
    string ReportPath);

public sealed record HistoricalReimbursementIndex(
    int SchemaVersion,
    IReadOnlyList<HistoricalReimbursementRecord> Records,
    IReadOnlyList<HistoricalReimbursementImportBatch> Imports)
{
    public const int CurrentSchemaVersion = 1;

    public static HistoricalReimbursementIndex Empty() =>
        new(CurrentSchemaVersion, [], []);
}

public enum ReimbursementDuplicateSeverity
{
    Low = 1,
    High = 2,
    Confirmed = 3,
}

public sealed record ReimbursementDuplicateReference(
    Guid Id,
    int? Number,
    string DateText,
    string Summary,
    decimal Amount,
    string SourceLabel,
    string? ArchivedEvidencePath,
    ReimbursementStatus? Status,
    string? PaymentTimeText,
    string? Merchant,
    string? OrderNumber,
    string? InvoiceNumber,
    string? EvidenceImageHash,
    string? OcrTextHash,
    Guid? SourceAssetId,
    bool IsHistorical,
    HistoricalReimbursementConfidence? HistoricalConfidence)
{
    public static ReimbursementDuplicateReference FromEntry(ReimbursementEntry entry) =>
        new(
            entry.Id,
            entry.Number,
            entry.DateText,
            entry.Summary,
            entry.Amount,
            entry.SourceLabel,
            entry.ArchivedEvidencePath,
            entry.Status,
            entry.PaymentTimeText,
            entry.Merchant,
            entry.OrderNumber,
            entry.InvoiceNumber,
            entry.EvidenceImageHash,
            entry.OcrTextHash,
            entry.SourceAssetId,
            false,
            null);

    public static ReimbursementDuplicateReference FromHistory(HistoricalReimbursementRecord record) =>
        new(
            record.Id,
            null,
            record.DateText,
            record.Summary,
            record.Amount,
            record.SourceLabel,
            null,
            null,
            record.PaymentTimeText,
            record.Merchant,
            record.OrderNumber,
            record.InvoiceNumber,
            null,
            null,
            null,
            true,
            record.Confidence);
}

public sealed record ReimbursementDuplicateMatch(
    ReimbursementEntry Candidate,
    ReimbursementDuplicateReference Existing,
    ReimbursementDuplicateSeverity Severity,
    string Reason,
    bool IsSameBatch)
{
    public bool IsBlocking => Severity >= ReimbursementDuplicateSeverity.High;
}

public static class ReimbursementDuplicateDetector
{
    public static IReadOnlyList<ReimbursementDuplicateMatch> FindMatches(
        IEnumerable<ReimbursementEntry> candidates,
        IEnumerable<ReimbursementEntry> ledgerEntries,
        bool includeLowRisk = false) =>
        FindMatches(candidates, ledgerEntries, [], includeLowRisk);

    public static IReadOnlyList<ReimbursementDuplicateMatch> FindMatches(
        IEnumerable<ReimbursementEntry> candidates,
        IEnumerable<ReimbursementEntry> ledgerEntries,
        IEnumerable<HistoricalReimbursementRecord> importedHistory,
        bool includeLowRisk = false)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(ledgerEntries);
        ArgumentNullException.ThrowIfNull(importedHistory);
        var candidateArray = candidates.ToArray();
        var ledgerReferences = ledgerEntries
            .Where(static entry => entry.Status != ReimbursementStatus.Draft)
            .Select(ReimbursementDuplicateReference.FromEntry)
            .ToArray();
        var historicalReferences = importedHistory
            .Select(ReimbursementDuplicateReference.FromHistory)
            .ToArray();
        var matches = new List<ReimbursementDuplicateMatch>();

        for (var candidateIndex = 0; candidateIndex < candidateArray.Length; candidateIndex++)
        {
            var candidate = candidateArray[candidateIndex];
            for (var existingIndex = 0; existingIndex < candidateIndex; existingIndex++)
            {
                AddIfMatched(
                    matches,
                    candidate,
                    ReimbursementDuplicateReference.FromEntry(candidateArray[existingIndex]),
                    isSameBatch: true,
                    includeLowRisk);
            }

            foreach (var existing in ledgerReferences)
            {
                AddIfMatched(matches, candidate, existing, false, includeLowRisk);
            }

            foreach (var existing in historicalReferences)
            {
                AddIfMatched(matches, candidate, existing, false, includeLowRisk);
            }
        }

        return matches
            .OrderByDescending(static match => match.Severity)
            .ThenBy(static match => match.Candidate.Number)
            .ThenBy(static match => match.Existing.Number ?? int.MaxValue)
            .ThenBy(static match => match.Existing.SourceLabel, StringComparer.CurrentCulture)
            .ToArray();
    }

    public static ReimbursementDuplicateMatch? Compare(
        ReimbursementEntry candidate,
        ReimbursementEntry existing,
        bool isSameBatch = false)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return Compare(candidate, ReimbursementDuplicateReference.FromEntry(existing), isSameBatch);
    }

    public static ReimbursementDuplicateMatch? Compare(
        ReimbursementEntry candidate,
        HistoricalReimbursementRecord existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return Compare(candidate, ReimbursementDuplicateReference.FromHistory(existing), false);
    }

    private static ReimbursementDuplicateMatch? Compare(
        ReimbursementEntry candidate,
        ReimbursementDuplicateReference existing,
        bool isSameBatch)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Id == existing.Id)
        {
            return null;
        }

        if (!existing.IsHistorical &&
            candidate.SourceAssetId is { } candidateAssetId &&
            existing.SourceAssetId == candidateAssetId)
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "来源素材相同", isSameBatch);
        }

        if (SameNonEmpty(candidate.EvidenceImageHash, existing.EvidenceImageHash))
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "归档证据图片完全相同", isSameBatch);
        }

        if (SameNonEmpty(candidate.OcrTextHash, existing.OcrTextHash))
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "同一槽位的 OCR 内容完全相同", isSameBatch);
        }

        var candidateAmount = decimal.Round(candidate.Amount, 2, MidpointRounding.AwayFromZero);
        var existingAmount = decimal.Round(existing.Amount, 2, MidpointRounding.AwayFromZero);
        if (candidateAmount <= 0 || existingAmount <= 0 || candidateAmount != existingAmount)
        {
            return null;
        }

        var candidateOrder = FirstNonEmpty(
            ReimbursementDuplicateFingerprint.NormalizeIdentifier(candidate.OrderNumber),
            ReimbursementDuplicateFingerprint.NormalizeIdentifier(candidate.InvoiceNumber));
        var existingOrder = FirstNonEmpty(
            ReimbursementDuplicateFingerprint.NormalizeIdentifier(existing.OrderNumber),
            ReimbursementDuplicateFingerprint.NormalizeIdentifier(existing.InvoiceNumber));
        if (IdentifiersMatch(candidateOrder, existingOrder))
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "订单号或发票号相同且金额相同", isSameBatch);
        }

        var candidateDate = ReimbursementDuplicateFingerprint.NormalizeDate(candidate.DateText);
        var existingDate = ReimbursementDuplicateFingerprint.NormalizeDate(existing.DateText);
        var candidateSummary = ReimbursementDuplicateFingerprint.NormalizeSummary(candidate.Summary);
        var existingSummary = ReimbursementDuplicateFingerprint.NormalizeSummary(existing.Summary);
        var summarySimilarity = CalculateSimilarity(candidateSummary, existingSummary);
        if (candidateDate.Length > 0 &&
            string.Equals(candidateDate, existingDate, StringComparison.Ordinal) &&
            candidateSummary.Length > 0 &&
            string.Equals(candidateSummary, existingSummary, StringComparison.Ordinal))
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "日期、金额、商品摘要一致", isSameBatch);
        }

        var candidatePaymentTime = ReimbursementDuplicateFingerprint.NormalizeIdentifier(candidate.PaymentTimeText);
        var existingPaymentTime = ReimbursementDuplicateFingerprint.NormalizeIdentifier(existing.PaymentTimeText);
        var samePaymentTime = candidatePaymentTime.Length > 0 &&
                              string.Equals(candidatePaymentTime, existingPaymentTime, StringComparison.Ordinal);
        var candidateMerchant = ReimbursementDuplicateFingerprint.NormalizeComparableText(candidate.Merchant);
        var existingMerchant = ReimbursementDuplicateFingerprint.NormalizeComparableText(existing.Merchant);
        var sameMerchant = candidateMerchant.Length > 0 &&
                           string.Equals(candidateMerchant, existingMerchant, StringComparison.Ordinal);
        if (samePaymentTime && (sameMerchant || summarySimilarity >= 0.55))
        {
            return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Confirmed, "完整付款时间、金额和商户/商品相符", isSameBatch);
        }

        if (candidateDate.Length == 0 ||
            !string.Equals(candidateDate, existingDate, StringComparison.Ordinal))
        {
            return null;
        }

        if (sameMerchant || summarySimilarity >= 0.72)
        {
            return CreateMatch(
                candidate,
                existing,
                ReimbursementDuplicateSeverity.High,
                sameMerchant ? "日期、金额和商户一致" : "日期、金额和商品摘要高度相似",
                isSameBatch);
        }

        return CreateMatch(candidate, existing, ReimbursementDuplicateSeverity.Low, "日期和金额相同，商品/商户不同或缺失", isSameBatch);
    }

    private static ReimbursementDuplicateMatch CreateMatch(
        ReimbursementEntry candidate,
        ReimbursementDuplicateReference existing,
        ReimbursementDuplicateSeverity severity,
        string reason,
        bool isSameBatch)
    {
        var cappedSeverity = existing.HistoricalConfidence switch
        {
            HistoricalReimbursementConfidence.Low => ReimbursementDuplicateSeverity.Low,
            HistoricalReimbursementConfidence.Medium when severity > ReimbursementDuplicateSeverity.High =>
                ReimbursementDuplicateSeverity.High,
            _ => severity,
        };
        return new ReimbursementDuplicateMatch(candidate, existing, cappedSeverity, reason, isSameBatch);
    }

    private static void AddIfMatched(
        ICollection<ReimbursementDuplicateMatch> matches,
        ReimbursementEntry candidate,
        ReimbursementDuplicateReference existing,
        bool isSameBatch,
        bool includeLowRisk)
    {
        var match = Compare(candidate, existing, isSameBatch);
        if (match is not null && (includeLowRisk || match.IsBlocking))
        {
            matches.Add(match);
        }
    }

    private static bool SameNonEmpty(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IdentifiersMatch(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        var shorter = left.Length <= right.Length ? left : right;
        var longer = left.Length > right.Length ? left : right;
        return shorter.Length >= 12 && longer.EndsWith(shorter, StringComparison.Ordinal);
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(static value => value.Length > 0) ?? string.Empty;

    private static double CalculateSimilarity(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0)
        {
            return 0;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 1;
        }

        var shorter = left.Length <= right.Length ? left : right;
        var longer = left.Length > right.Length ? left : right;
        if (shorter.Length >= 4 && longer.Contains(shorter, StringComparison.Ordinal))
        {
            return 0.9;
        }

        var leftBigrams = CreateBigrams(left);
        var rightBigrams = CreateBigrams(right);
        if (leftBigrams.Count == 0 || rightBigrams.Count == 0)
        {
            return 0;
        }

        var intersection = leftBigrams.Intersect(rightBigrams).Count();
        return (2.0 * intersection) / (leftBigrams.Count + rightBigrams.Count);
    }

    private static HashSet<string> CreateBigrams(string text)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (text.Length == 1)
        {
            result.Add(text);
            return result;
        }

        for (var index = 0; index < text.Length - 1; index++)
        {
            result.Add(text.Substring(index, 2));
        }

        return result;
    }
}

public static class ReimbursementDuplicateFingerprint
{
    private static readonly Regex NonComparableCharacterPattern = new(
        @"[^\p{L}\p{N}]+",
        RegexOptions.Compiled);

    public static ReimbursementEntry EnsureFingerprint(ReimbursementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var key = string.IsNullOrWhiteSpace(entry.DuplicateKey)
            ? CreateDuplicateKey(entry)
            : entry.DuplicateKey;
        return string.IsNullOrWhiteSpace(key)
            ? entry
            : entry with { DuplicateKey = key };
    }

    public static string CreateDuplicateKey(ReimbursementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var orderKey = FirstNonEmpty(
            NormalizeIdentifier(entry.OrderNumber),
            NormalizeIdentifier(entry.InvoiceNumber));
        if (orderKey.Length > 0)
        {
            return $"order:{orderKey}:amount:{entry.Amount:0.00}";
        }

        var date = NormalizeDate(entry.DateText);
        var summary = NormalizeSummary(entry.Summary);
        if (date.Length == 0 || summary.Length == 0 || entry.Amount <= 0)
        {
            return string.Empty;
        }

        return $"visible:{date}:amount:{entry.Amount:0.00}:summary:{summary}";
    }

    public static string NormalizeDate(string? text)
    {
        var normalized = NormalizeComparableText(text);
        if (normalized.Length == 6 &&
            normalized.All(static character => character is >= '0' and <= '9'))
        {
            return normalized;
        }

        return ReimbursementFileName.TryParseExpenseDate(text, out var date)
            ? date.ToString("yyMMdd", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    public static string NormalizeIdentifier(string? text) =>
        NormalizeComparableText(text);

    public static string NormalizeSummary(string? text)
    {
        var normalized = NormalizeComparableText(text);
        return Regex.Replace(normalized, @"\d{6}$", string.Empty, RegexOptions.CultureInvariant);
    }

    public static string NormalizeComparableText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return NonComparableCharacterPattern
            .Replace(text.Trim().ToLowerInvariant(), string.Empty);
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(static value => value.Length > 0) ?? string.Empty;
}

public static class ReimbursementOcrMetadataExtractor
{
    private static readonly Regex SlotHeaderPattern = new(
        @"【\s*第\s*(\d+)\s*页\s*[·.・\-—]?\s*槽位\s*(\d+)\s*】",
        RegexOptions.Compiled);

    private static readonly Regex PaymentTimePattern = new(
        @"(?:Name\s*:\s*)?(?:支付时间|付款时间|交易时间)\s*(?:\r?\n|\s)+(?:Value\s*:\s*)?(?<value>20\d{2}[-/.年]\d{1,2}[-/.月]\d{1,2}(?:日)?(?:\s+\d{1,2}:\d{2}(?::\d{2})?)?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MerchantPattern = new(
        @"(?:Name\s*:\s*)?(?:机构|商户名称|商家名称|收款方全称)\s*(?:\r?\n|\s)+(?:Value\s*:\s*)?(?<value>[^\r\n]{2,80})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MerchantOrderPattern = CreateIdentifierPattern(
        "商家订单号|商户订单号|订单信息订单编号");

    private static readonly Regex OrderPattern = CreateIdentifierPattern("订单编号|订单号");

    private static readonly Regex InvoicePattern = CreateIdentifierPattern("发票号码|发票号");

    public static ReimbursementEntry Enrich(ReimbursementEntry entry, string? ocrText)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(ocrText) ||
            !ReimbursementDraftParser.TryParseSource(
                entry.SourceLabel,
                out var pageNumber,
                out var slotNumber))
        {
            return entry;
        }

        var segment = ExtractSlotSegment(ocrText, pageNumber, slotNumber);
        if (segment.Length == 0)
        {
            return entry;
        }

        var orderNumber = FirstMatch(MerchantOrderPattern, segment);
        if (orderNumber.Length == 0)
        {
            orderNumber = FirstMatch(OrderPattern, segment);
        }

        var normalizedForHash = Regex.Replace(segment.Trim().ToLowerInvariant(), @"\s+", " ");
        var hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(normalizedForHash)))
            .ToLowerInvariant();

        return entry with
        {
            PaymentTimeText = FirstNonEmpty(entry.PaymentTimeText, FirstMatch(PaymentTimePattern, segment)),
            Merchant = FirstNonEmpty(entry.Merchant, FirstMatch(MerchantPattern, segment)),
            OrderNumber = FirstNonEmpty(entry.OrderNumber, orderNumber),
            InvoiceNumber = FirstNonEmpty(entry.InvoiceNumber, FirstMatch(InvoicePattern, segment)),
            OcrTextHash = FirstNonEmpty(entry.OcrTextHash, hash),
            DuplicateKey = null,
        };
    }

    private static string ExtractSlotSegment(string text, int pageNumber, int slotNumber)
    {
        var matches = SlotHeaderPattern.Matches(text);
        for (var index = 0; index < matches.Count; index++)
        {
            var match = matches[index];
            if (!int.TryParse(match.Groups[1].Value, out var parsedPage) ||
                !int.TryParse(match.Groups[2].Value, out var parsedSlot) ||
                parsedPage != pageNumber ||
                parsedSlot != slotNumber)
            {
                continue;
            }

            var start = match.Index + match.Length;
            var end = index + 1 < matches.Count ? matches[index + 1].Index : text.Length;
            return text[start..end].Trim();
        }

        return string.Empty;
    }

    private static Regex CreateIdentifierPattern(string labels) =>
        new(
            $@"(?:Name\s*:\s*)?(?:{labels})\s*(?:\r?\n|\s)+(?:Value\s*:\s*)?(?<value>[A-Za-z0-9][A-Za-z0-9\-]{{5,}})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string FirstMatch(Regex pattern, string text)
    {
        var match = pattern.Match(text);
        return match.Success ? match.Groups["value"].Value.Trim() : string.Empty;
    }

    private static string? FirstNonEmpty(string? preferred, string? fallback) =>
        !string.IsNullOrWhiteSpace(preferred)
            ? preferred
            : string.IsNullOrWhiteSpace(fallback)
                ? null
                : fallback.Trim();
}

public static class ReimbursementBatch
{
    public static string CreateBatchId(DateTimeOffset timestamp) =>
        $"RB{timestamp:yyyyMMddHHmmss}";
}

public static class ReimbursementFileName
{
    public static string CreateEvidenceFileName(
        ReimbursementEntry entry,
        DateTimeOffset fallbackDate,
        string extension = ".png")
    {
        ArgumentNullException.ThrowIfNull(entry);
        var date = TryParseExpenseDate(entry.DateText, out var parsedDate)
            ? parsedDate
            : DateOnly.FromDateTime(fallbackDate.LocalDateTime);
        var summary = SanitizeFilePart(entry.Summary, maxLength: 36);
        var category = SanitizeFilePart(entry.Category, maxLength: 16);
        var amount = entry.Amount.ToString("0.00", CultureInfo.InvariantCulture);
        var normalizedExtension = string.IsNullOrWhiteSpace(extension)
            ? ".png"
            : extension.StartsWith(".", StringComparison.Ordinal)
                ? extension
                : $".{extension}";
        return $"{date:yyMMdd}_{entry.Number:D4}_{category}_{amount}_{summary}{normalizedExtension}";
    }

    public static string GetUniquePath(string directory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 2; index < 10_000; index++)
        {
            candidate = Path.Combine(directory, $"{name}_{index}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("无法生成不重名的报销归档文件名。");
    }

    public static bool TryParseExpenseDate(string? text, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text
            .Trim()
            .Replace('年', '-')
            .Replace('月', '-')
            .Replace("日", string.Empty, StringComparison.Ordinal)
            .Replace('/', '-')
            .Replace('.', '-');
        var formats = new[]
        {
            "yyyy-M-d",
            "yyyy-MM-dd",
            "yy-M-d",
            "yy-MM-dd",
            "yyyy-M",
            "yy-M",
        };
        if (!DateOnly.TryParseExact(
                normalized,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date))
        {
            return false;
        }

        if (date.Year < 100)
        {
            date = new DateOnly(2000 + date.Year, date.Month, date.Day);
        }

        return true;
    }

    private static string SanitizeFilePart(string text, int maxLength)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var builder = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var collapsed = Regex.Replace(builder.ToString(), @"\s+", "");
        collapsed = Regex.Replace(collapsed, @"_+", "_").Trim('_', '.', ' ');
        if (collapsed.Length == 0)
        {
            collapsed = "未命名";
        }

        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength];
    }
}

public static class ChineseAmountFormatter
{
    private static readonly string[] Digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"];
    private static readonly string[] IntegerUnits = ["", "拾", "佰", "仟"];
    private static readonly string[] SectionUnits = ["", "万", "亿", "兆"];

    public static string FormatRmb(decimal amount)
    {
        if (amount < 0 || amount >= 1_000_000_000_000_000m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        var rounded = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var integer = decimal.ToInt64(decimal.Truncate(rounded));
        var cents = (int)((rounded - integer) * 100);
        var jiao = cents / 10;
        var fen = cents % 10;

        var builder = new StringBuilder();
        builder.Append(integer == 0 ? "零元" : $"{FormatInteger(integer)}元");
        if (jiao == 0 && fen == 0)
        {
            builder.Append("整");
        }
        else
        {
            if (jiao > 0)
            {
                builder.Append(Digits[jiao]).Append('角');
            }
            else if (integer > 0 && fen > 0)
            {
                builder.Append('零');
            }

            if (fen > 0)
            {
                builder.Append(Digits[fen]).Append('分');
            }
        }

        return builder.ToString();
    }

    private static string FormatInteger(long value)
    {
        var sections = new List<int>();
        while (value > 0)
        {
            sections.Add((int)(value % 10_000));
            value /= 10_000;
        }

        var result = new StringBuilder();
        var needZero = false;
        for (var sectionIndex = sections.Count - 1; sectionIndex >= 0; sectionIndex--)
        {
            var section = sections[sectionIndex];
            if (section == 0)
            {
                needZero = result.Length > 0;
                continue;
            }

            if (needZero || (result.Length > 0 && section < 1000))
            {
                AppendZero(result);
            }

            result.Append(FormatSection(section)).Append(SectionUnits[sectionIndex]);
            needZero = false;
        }

        return result.ToString();
    }

    private static string FormatSection(int section)
    {
        var result = new StringBuilder();
        var needZero = false;
        for (var position = 3; position >= 0; position--)
        {
            var divisor = (int)Math.Pow(10, position);
            var digit = section / divisor;
            section %= divisor;
            if (digit == 0)
            {
                needZero = result.Length > 0 && section > 0;
                continue;
            }

            if (needZero)
            {
                AppendZero(result);
                needZero = false;
            }

            result.Append(Digits[digit]).Append(IntegerUnits[position]);
        }

        return result.ToString();
    }

    private static void AppendZero(StringBuilder builder)
    {
        if (builder.Length == 0 || !builder.ToString().EndsWith('零'))
        {
            builder.Append('零');
        }
    }
}

public static class ReimbursementDraftParser
{
    private static readonly Regex AmountWithLabelPattern = new(
        @"(?:金额|合计|实付|付款|支付|￥|¥|RMB|CNY)\s*[:：]?\s*([+-]?\d+(?:,\d{3})*(?:\.\d{1,2})?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AnyNumberPattern = new(
        @"(?<!\d)([+-]?\d+(?:,\d{3})*(?:\.\d{1,2})?)(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex DatePattern = new(
        @"(?<!\d)(\d{2,4}[-/.年]\d{1,2}(?:[-/.月]\d{1,2}日?)?)(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex CompactDatePattern = new(
        @"(?<!\d)(\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01]))(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex SourcePattern = new(
        @"第\s*(\d+)\s*页\s*[·.\-—]?\s*槽位\s*(\d+)",
        RegexOptions.Compiled);

    public static IReadOnlyList<ReimbursementEntry> Parse(
        string text,
        int startingNumber)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var nextNumber = Math.Max(1, startingNumber);
        var jsonEntries = ParseJson(text, ref nextNumber);
        if (jsonEntries.Count > 0)
        {
            return jsonEntries;
        }

        var tableEntries = ParseStructuredLines(text, ref nextNumber);
        if (tableEntries.Count > 0)
        {
            return tableEntries;
        }

        return ParseLooseSegments(text, ref nextNumber);
    }

    private static List<ReimbursementEntry> ParseJson(
        string text,
        ref int nextNumber)
    {
        var candidate = text.Trim();
        if (candidate.StartsWith("```", StringComparison.Ordinal))
        {
            candidate = Regex.Replace(candidate, @"^```(?:json)?\s*|\s*```$", string.Empty, RegexOptions.IgnoreCase).Trim();
        }

        if (!candidate.StartsWith('{') && !candidate.StartsWith('['))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(candidate);
            var root = document.RootElement;
            var array = root.ValueKind == JsonValueKind.Array
                ? root
                : TryGetProperty(root, "items", "entries", "报销条目", "reimbursements");
            if (array.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var entries = new List<ReimbursementEntry>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetString(item, out var dateText, "date", "expenseDate", "付款日期", "日期") ||
                    !TryGetString(item, out var summary, "summary", "expense", "费用内容", "摘要") ||
                    !TryGetDecimal(item, out var amount, "amount", "金额") ||
                    amount <= 0)
                {
                    continue;
                }

                TryGetString(item, out var source, "source", "sourceSlot", "来源槽位", "来源");
                TryGetString(item, out var category, "category", "类型", "费用类别");
                TryGetString(item, out var paymentTime, "paymentTime", "payment_time", "付款时间");
                TryGetString(item, out var merchant, "merchant", "商户");
                TryGetString(item, out var orderNumber, "orderNumber", "order_number", "订单号", "merchantOrderNumber", "merchant_order_number", "商户订单号");
                TryGetString(item, out var invoiceNumber, "invoiceNumber", "invoice_number", "发票号码");
                TryGetInt(item, out var attachmentCount, "attachments", "attachmentCount", "张数");
                TryGetInt(item, out var parsedNumber, "number", "编号");
                attachmentCount = attachmentCount <= 0 ? 1 : attachmentCount;
                var number = parsedNumber > 0 ? parsedNumber : nextNumber;
                TryParseSource(source, out var pageNumber, out var slotNumber);
                var normalizedSource = string.IsNullOrWhiteSpace(source)
                    ? "人工待指定"
                    : NormalizeText(source);
                entries.Add(new ReimbursementEntry(
                    Guid.NewGuid(),
                    number,
                    NormalizeCategory(category),
                    NormalizeText(dateText),
                    SummaryWithDate(summary, dateText),
                    amount,
                    normalizedSource,
                    attachmentCount,
                    sourcePageNumber: pageNumber == 0 ? null : pageNumber,
                    sourceSlotNumber: slotNumber == 0 ? null : slotNumber,
                    paymentTimeText: paymentTime,
                    merchant: merchant,
                    orderNumber: orderNumber,
                    invoiceNumber: invoiceNumber));
                nextNumber = Math.Max(nextNumber, number + 1);
            }

            return entries;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonElement TryGetProperty(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var property))
            {
                return property;
            }
        }

        return default;
    }

    private static bool TryGetString(
        JsonElement element,
        out string value,
        params string[] names)
    {
        var property = TryGetProperty(element, names);
        value = property.ValueKind switch
        {
            JsonValueKind.String => property.GetString() ?? string.Empty,
            JsonValueKind.Number => property.GetRawText(),
            _ => string.Empty,
        };
        return value.Length > 0;
    }

    private static bool TryGetDecimal(
        JsonElement element,
        out decimal value,
        params string[] names)
    {
        value = default;
        var property = TryGetProperty(element, names);
        if (property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out value))
        {
            return true;
        }

        return property.ValueKind == JsonValueKind.String &&
               decimal.TryParse(
                   property.GetString(),
                   NumberStyles.Number,
                   CultureInfo.InvariantCulture,
                   out value);
    }

    private static bool TryGetInt(
        JsonElement element,
        out int value,
        params string[] names)
    {
        value = default;
        var property = TryGetProperty(element, names);
        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value))
        {
            return true;
        }

        return property.ValueKind == JsonValueKind.String &&
               int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryParseSource(
        string? text,
        out int pageNumber,
        out int slotNumber)
    {
        pageNumber = 0;
        slotNumber = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = SourcePattern.Match(text);
        if (!match.Success)
        {
            return false;
        }

        return int.TryParse(match.Groups[1].Value, out pageNumber) &&
               pageNumber > 0 &&
               int.TryParse(match.Groups[2].Value, out slotNumber) &&
               slotNumber > 0;
    }

    public static string FormatSourceLabel(int pageNumber, int slotNumber) =>
        $"第 {pageNumber} 页 · 槽位 {slotNumber}";

    private static List<ReimbursementEntry> ParseStructuredLines(
        string text,
        ref int nextNumber)
    {
        var entries = new List<ReimbursementEntry>();
        foreach (var rawLine in SplitLines(text))
        {
            var line = TrimLine(rawLine);
            if (line.Length == 0 || IsHeaderOrFence(line))
            {
                continue;
            }

            var parts = SplitStructuredLine(line);
            if (parts.Length < 4)
            {
                continue;
            }

            var cursor = 0;
            var number = nextNumber;
            if (parts.Length >= 5 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedNumber) &&
                parsedNumber > 0)
            {
                number = parsedNumber;
                cursor = 1;
            }

            if (parts.Length - cursor < 4)
            {
                continue;
            }

            var isLegacyFiveColumnFormat = parts.Length - cursor >= 5;
            var category = isLegacyFiveColumnFormat
                ? NormalizeCategory(parts[cursor])
                : "其他";
            var dateIndex = isLegacyFiveColumnFormat ? cursor + 1 : cursor;
            var summaryIndex = dateIndex + 1;
            var amountIndex = summaryIndex + 1;
            var sourceIndex = amountIndex + 1;
            var dateText = NormalizeText(parts[dateIndex]);
            var summary = NormalizeText(parts[summaryIndex]);
            var amount = ExtractAmount([parts[amountIndex]]);
            var source = parts.Length > sourceIndex
                ? NormalizeText(string.Join(" ", parts.Skip(sourceIndex)))
                : string.Empty;

            if (amount <= 0 || summary.Length == 0)
            {
                continue;
            }

            TryParseSource(source, out var pageNumber, out var slotNumber);
            entries.Add(new ReimbursementEntry(
                Guid.NewGuid(),
                number,
                category,
                dateText,
                SummaryWithDate(summary, dateText),
                amount,
                source,
                sourcePageNumber: pageNumber == 0 ? null : pageNumber,
                sourceSlotNumber: slotNumber == 0 ? null : slotNumber));
            nextNumber = Math.Max(nextNumber, number + 1);
        }

        return entries;
    }

    private static List<ReimbursementEntry> ParseLooseSegments(
        string text,
        ref int nextNumber)
    {
        var entries = new List<ReimbursementEntry>();
        var segments = Regex
            .Split(text.Trim(), @"(?:\r?\n){2,}")
            .Select(NormalizeText)
            .Where(static segment => segment.Length > 0)
            .ToArray();

        foreach (var segment in segments)
        {
            var source = ExtractSource(segment);
            var content = RemoveSourceLabel(segment);
            var amount = ExtractAmount([content]);
            if (amount <= 0)
            {
                continue;
            }

            TryParseSource(source, out var pageNumber, out var slotNumber);
            var dateText = ExtractDate(segment);
            entries.Add(new ReimbursementEntry(
                Guid.NewGuid(),
                nextNumber++,
                InferCategory(segment),
                dateText,
                SummaryWithDate(RemoveDateAndAmount(content, amount), dateText),
                amount,
                source,
                sourcePageNumber: pageNumber == 0 ? null : pageNumber,
                sourceSlotNumber: slotNumber == 0 ? null : slotNumber));
        }

        return entries;
    }

    private static string RemoveDateAndAmount(string text, decimal amount)
    {
        var withoutDate = CompactDatePattern.Replace(
            DatePattern.Replace(text, string.Empty),
            string.Empty);
        var amountText = amount.ToString("0.##", CultureInfo.InvariantCulture);
        var withoutAmount = Regex.Replace(
            withoutDate,
            $@"(?<!\d){Regex.Escape(amountText)}(?!\d)",
            string.Empty,
            RegexOptions.IgnoreCase);
        return Regex.Replace(withoutAmount, @"(?:金额|合计|实付|付款|支付)\s*[:：]?", string.Empty)
            .Trim()
            .Trim('[', ']', '【', '】');
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Split(["\r\n", "\n"], StringSplitOptions.None);

    private static string TrimLine(string line) =>
        line.Trim().Trim('|').Trim();

    private static bool IsHeaderOrFence(string line)
    {
        if (line.StartsWith("```", StringComparison.Ordinal))
        {
            return true;
        }

        var compact = line.Replace(" ", string.Empty, StringComparison.Ordinal);
        return compact.Contains("编号", StringComparison.Ordinal) &&
               compact.Contains("金额", StringComparison.Ordinal);
    }

    private static string[] SplitStructuredLine(string line)
    {
        var separator = line.Contains('\t', StringComparison.Ordinal)
            ? "\t"
            : line.Contains('|', StringComparison.Ordinal)
                ? "|"
                : line.Contains('，', StringComparison.Ordinal)
                    ? "，"
                    : ",";
        return line
            .Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeText)
            .Where(static part => part.Length > 0)
            .ToArray();
    }

    private static decimal ExtractAmount(IEnumerable<string> parts)
    {
        var text = string.Join(" ", parts);
        foreach (Match match in AmountWithLabelPattern.Matches(text).Cast<Match>().Reverse())
        {
            if (TryParseAmount(match.Groups[1].Value, out var amount))
            {
                return amount;
            }
        }

        foreach (Match match in AnyNumberPattern.Matches(text).Cast<Match>().Reverse())
        {
            if (match.Groups[1].Value.Contains('.', StringComparison.Ordinal) &&
                TryParseAmount(match.Groups[1].Value, out var amount))
            {
                return amount;
            }
        }

        foreach (Match match in AnyNumberPattern.Matches(text).Cast<Match>().Reverse())
        {
            if (TryParseAmount(match.Groups[1].Value, out var amount) &&
                !LooksLikeYear(amount))
            {
                return amount;
            }
        }

        return 0;
    }

    private static bool TryParseAmount(string text, out decimal amount) =>
        decimal.TryParse(
            text.Replace(",", string.Empty, StringComparison.Ordinal),
            NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out amount);

    private static bool LooksLikeYear(decimal value) =>
        value >= 1900 && value <= 2100 && decimal.Truncate(value) == value;

    private static string ExtractDate(string text)
    {
        var compact = CompactDatePattern.Match(text);
        if (compact.Success)
        {
            return compact.Groups[1].Value;
        }

        var separated = DatePattern.Match(text);
        if (separated.Success)
        {
            return NormalizeText(separated.Groups[1].Value);
        }

        return string.Empty;
    }

    private static string ExtractSource(string text)
    {
        var match = SourcePattern.Match(text);
        return match.Success
            ? FormatSourceLabel(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : string.Empty;
    }

    private static string RemoveSourceLabel(string text) =>
        SourcePattern.Replace(text, string.Empty);

    private static string InferCategory(string text)
    {
        var normalized = text.ToLowerInvariant();
        if (ContainsAny(normalized, ["餐", "饭", "午餐", "工作餐", "接待"]))
        {
            return "餐饮";
        }

        if (ContainsAny(normalized, ["车", "油", "停车", "高速", "机票", "火车", "打车", "出差"]))
        {
            return "交通差旅";
        }

        if (ContainsAny(normalized, ["打印纸", "硒鼓", "墨", "键盘", "硬盘", "电池", "办公"]))
        {
            return "办公用品";
        }

        if (ContainsAny(normalized, ["云", "服务器", "api", "gpt", "claude", "deepseek", "飞书", "软件"]))
        {
            return "软件与云服务";
        }

        if (ContainsAny(normalized, ["认证", "公众号", "小程序", "视频号", "流量", "推广", "本地推"]))
        {
            return "宣传推广";
        }

        return "其他";
    }

    private static bool ContainsAny(string text, IEnumerable<string> needles) =>
        needles.Any(needle => text.Contains(needle, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeCategory(string text) =>
        string.IsNullOrWhiteSpace(text) || text.Trim() is "-" or "待确认"
            ? "其他"
            : NormalizeText(text);

    private static string NormalizeText(string text) =>
        Regex.Replace(text.Trim(), @"\s+", " ");

    private static string ShortenSummary(string text)
    {
        var summary = NormalizeText(text);
        return summary.Length <= 80 ? summary : string.Concat(summary.AsSpan(0, 80), "…");
    }

    private static string SummaryWithDate(string summary, string dateText)
    {
        var normalizedSummary = NormalizeText(summary);
        var normalizedDate = NormalizeSummaryDate(dateText);
        if (normalizedDate.Length == 0 ||
            normalizedDate == "待确认" ||
            normalizedSummary.EndsWith($" {normalizedDate}", StringComparison.Ordinal))
        {
            return ShortenSummary(normalizedSummary);
        }

        return ShortenSummary($"{normalizedSummary} {normalizedDate}");
    }

    private static string NormalizeSummaryDate(string dateText)
    {
        var normalized = NormalizeText(dateText);
        if (Regex.IsMatch(normalized, @"^\d{6}$", RegexOptions.CultureInvariant))
        {
            return normalized;
        }

        return ReimbursementFileName.TryParseExpenseDate(normalized, out var date)
            ? date.ToString("yyMMdd", CultureInfo.InvariantCulture)
            : normalized;
    }
}
