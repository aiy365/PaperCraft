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
