using System.Windows.Media.Imaging;
using System.IO;
using PaperCraft.App.Controls;
using PaperCraft.App.Infrastructure;
using PaperCraft.App.Services.Importing;
using PaperCraft.Core;

namespace PaperCraft.App.ViewModels;

public sealed class AssetItemViewModel : ObservableObject
{
    private string _ocrText;
    private bool _isRecycleConfirmationVisible;
    private readonly Dictionary<string, string> _ocrCache;

    public AssetItemViewModel(WorkingAsset workingAsset)
    {
        WorkingAsset = workingAsset ?? throw new ArgumentNullException(nameof(workingAsset));
        _ocrText = workingAsset.Asset.OcrText ?? string.Empty;
        _ocrCache = new Dictionary<string, string>(
            workingAsset.Asset.OcrCache,
            StringComparer.Ordinal);
    }

    public WorkingAsset WorkingAsset { get; }

    public Guid Id => WorkingAsset.Asset.Id;

    public string DisplayName => WorkingAsset.DisplayName;

    public BitmapSource Thumbnail => WorkingAsset.Thumbnail;

    public string SourcePath => WorkingAsset.Asset.OriginalPath;

    public bool SourceFileExists =>
        Path.IsPathFullyQualified(SourcePath) &&
        File.Exists(SourcePath);

    public bool CanRecycleSource
    {
        get
        {
            if (!SourceFileExists)
            {
                return false;
            }

            var clipboardDirectory = Path.GetFullPath(Path.Combine(
                Path.GetTempPath(),
                "PaperCraft",
                "Clipboard"));
            var sourcePath = Path.GetFullPath(SourcePath);
            return !sourcePath.StartsWith(
                clipboardDirectory + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsRecycleConfirmationVisible
    {
        get => _isRecycleConfirmationVisible;
        set
        {
            if (SetProperty(ref _isRecycleConfirmationVisible, value))
            {
                OnPropertyChanged(nameof(IsNormalActionsVisible));
            }
        }
    }

    public bool IsNormalActionsVisible => !IsRecycleConfirmationVisible;

    public void RefreshSourceAvailability()
    {
        OnPropertyChanged(nameof(SourceFileExists));
        OnPropertyChanged(nameof(CanRecycleSource));
    }

    public string OcrText
    {
        get => _ocrText;
        set => SetProperty(ref _ocrText, value ?? string.Empty);
    }

    public bool TryGetCachedOcr(string key, out string text) =>
        _ocrCache.TryGetValue(key, out text!);

    public void CacheOcr(string key, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        _ocrCache[key] = text;
    }

    public IReadOnlyDictionary<string, string> GetOcrCacheSnapshot() =>
        new Dictionary<string, string>(_ocrCache, StringComparer.Ordinal);

    public ProjectAsset ToProjectAsset() =>
        new(
            WorkingAsset.Asset.Id,
            WorkingAsset.Asset.SourceFileId,
            WorkingAsset.Asset.OriginalPath,
            WorkingAsset.Asset.PackagePath,
            WorkingAsset.Asset.Kind,
            WorkingAsset.Asset.PdfPage,
            string.IsNullOrWhiteSpace(OcrText) ? null : OcrText,
            _ocrCache);
}

public sealed class PageItemViewModel(int number, ProjectPage page) : ObservableObject
{
    private ProjectPage _page = page ?? throw new ArgumentNullException(nameof(page));
    private PaperPreviewModel? _preview;

    public int Number { get; private set; } = number;

    public string Label => $"第 {Number} 页";

    public ProjectPage Page
    {
        get => _page;
        set
        {
            if (SetProperty(ref _page, value))
            {
                OnPropertyChanged(nameof(Label));
            }
        }
    }

    public PaperPreviewModel? Preview
    {
        get => _preview;
        set => SetProperty(ref _preview, value);
    }

    public void Renumber(int number)
    {
        Number = number;
        OnPropertyChanged(nameof(Number));
        OnPropertyChanged(nameof(Label));
    }
}

public sealed class ReimbursementEntryItemViewModel : ObservableObject
{
    private Guid _id;
    private int _number;
    private string _category;
    private string _dateText;
    private string _summary;
    private decimal _amount;
    private string _sourceLabel;
    private int _attachmentCount;
    private int? _sourcePageNumber;
    private int? _sourceSlotNumber;
    private Guid? _sourceAssetId;
    private string _archivedEvidencePath;
    private ReimbursementStatus _status;
    private string _batchId;
    private string _paymentTimeText;
    private string _merchant;
    private string _orderNumber;
    private string _invoiceNumber;
    private string _duplicateKey;
    private string _evidenceImageHash;
    private string _ocrTextHash;
    private int _reprintCount;
    private DateTimeOffset? _lastReprintedAt;
    private bool _includeInIssue = true;

    public ReimbursementEntryItemViewModel(ReimbursementEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _id = entry.Id;
        _number = entry.Number;
        _category = entry.Category;
        _dateText = entry.DateText;
        _summary = entry.Summary;
        _amount = entry.Amount;
        _sourceLabel = entry.SourceLabel;
        _attachmentCount = entry.AttachmentCount;
        _sourcePageNumber = entry.SourcePageNumber;
        _sourceSlotNumber = entry.SourceSlotNumber;
        _sourceAssetId = entry.SourceAssetId;
        _archivedEvidencePath = entry.ArchivedEvidencePath ?? string.Empty;
        _status = entry.Status;
        _batchId = entry.BatchId ?? string.Empty;
        _paymentTimeText = entry.PaymentTimeText ?? string.Empty;
        _merchant = entry.Merchant ?? string.Empty;
        _orderNumber = entry.OrderNumber ?? string.Empty;
        _invoiceNumber = entry.InvoiceNumber ?? string.Empty;
        _duplicateKey = entry.DuplicateKey ?? string.Empty;
        _evidenceImageHash = entry.EvidenceImageHash ?? string.Empty;
        _ocrTextHash = entry.OcrTextHash ?? string.Empty;
        _reprintCount = entry.ReprintCount;
        _lastReprintedAt = entry.LastReprintedAt;
    }

    public Guid Id
    {
        get => _id;
        set => SetProperty(ref _id, value == Guid.Empty ? Guid.NewGuid() : value);
    }

    public int Number
    {
        get => _number;
        set => SetProperty(ref _number, Math.Max(1, value));
    }

    public string Category
    {
        get => _category;
        set => SetProperty(ref _category, value ?? string.Empty);
    }

    public string DateText
    {
        get => _dateText;
        set => SetProperty(ref _dateText, value ?? string.Empty);
    }

    public string Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value ?? string.Empty);
    }

    public decimal Amount
    {
        get => _amount;
        set => SetProperty(ref _amount, value < 0 ? 0 : value);
    }

    public string SourceLabel
    {
        get => _sourceLabel;
        set => SetProperty(ref _sourceLabel, value ?? string.Empty);
    }

    public int AttachmentCount
    {
        get => _attachmentCount;
        set => SetProperty(ref _attachmentCount, Math.Max(1, value));
    }

    public int? SourcePageNumber
    {
        get => _sourcePageNumber;
        set => SetProperty(ref _sourcePageNumber, value is > 0 ? value : null);
    }

    public int? SourceSlotNumber
    {
        get => _sourceSlotNumber;
        set => SetProperty(ref _sourceSlotNumber, value is > 0 ? value : null);
    }

    public Guid? SourceAssetId
    {
        get => _sourceAssetId;
        set => SetProperty(ref _sourceAssetId, value == Guid.Empty ? null : value);
    }

    public string ArchivedEvidencePath
    {
        get => _archivedEvidencePath;
        set => SetProperty(ref _archivedEvidencePath, value ?? string.Empty);
    }

    public ReimbursementStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => ReimbursementStatusRules.ToDisplayText(Status);

    public string BatchId
    {
        get => _batchId;
        set => SetProperty(ref _batchId, value ?? string.Empty);
    }

    public string PaymentTimeText
    {
        get => _paymentTimeText;
        set => SetProperty(ref _paymentTimeText, value ?? string.Empty);
    }

    public string Merchant
    {
        get => _merchant;
        set => SetProperty(ref _merchant, value ?? string.Empty);
    }

    public string OrderNumber
    {
        get => _orderNumber;
        set => SetProperty(ref _orderNumber, value ?? string.Empty);
    }

    public string InvoiceNumber
    {
        get => _invoiceNumber;
        set => SetProperty(ref _invoiceNumber, value ?? string.Empty);
    }

    public string DuplicateKey
    {
        get => _duplicateKey;
        set => SetProperty(ref _duplicateKey, value ?? string.Empty);
    }

    public string EvidenceImageHash
    {
        get => _evidenceImageHash;
        set => SetProperty(ref _evidenceImageHash, value ?? string.Empty);
    }

    public string OcrTextHash
    {
        get => _ocrTextHash;
        set => SetProperty(ref _ocrTextHash, value ?? string.Empty);
    }

    public int ReprintCount
    {
        get => _reprintCount;
        set => SetProperty(ref _reprintCount, Math.Max(0, value));
    }

    public DateTimeOffset? LastReprintedAt
    {
        get => _lastReprintedAt;
        set => SetProperty(ref _lastReprintedAt, value);
    }

    public bool IncludeInIssue
    {
        get => _includeInIssue;
        set => SetProperty(ref _includeInIssue, value);
    }

    public ReimbursementEntry ToEntry() =>
        new(
            Id,
            Number,
            Category,
            DateText,
            Summary,
            Amount,
            SourceLabel,
            AttachmentCount,
            SourcePageNumber,
            SourceSlotNumber,
            SourceAssetId,
            string.IsNullOrWhiteSpace(ArchivedEvidencePath) ? null : ArchivedEvidencePath,
            Status,
            string.IsNullOrWhiteSpace(BatchId) ? null : BatchId,
            paymentTimeText: string.IsNullOrWhiteSpace(PaymentTimeText) ? null : PaymentTimeText,
            merchant: string.IsNullOrWhiteSpace(Merchant) ? null : Merchant,
            orderNumber: string.IsNullOrWhiteSpace(OrderNumber) ? null : OrderNumber,
            invoiceNumber: string.IsNullOrWhiteSpace(InvoiceNumber) ? null : InvoiceNumber,
            duplicateKey: string.IsNullOrWhiteSpace(DuplicateKey) ? null : DuplicateKey,
            evidenceImageHash: string.IsNullOrWhiteSpace(EvidenceImageHash) ? null : EvidenceImageHash,
            ocrTextHash: string.IsNullOrWhiteSpace(OcrTextHash) ? null : OcrTextHash,
            lastReprintedAt: LastReprintedAt,
            reprintCount: ReprintCount);
}
