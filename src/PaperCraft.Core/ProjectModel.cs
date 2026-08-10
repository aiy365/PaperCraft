using System.Text.Json.Serialization;

namespace PaperCraft.Core;

public enum AssetKind
{
    Image,
    PdfPage,
}

public sealed record PdfPageInfo
{
    [JsonConstructor]
    public PdfPageInfo(int pageNumber, int pageCount)
    {
        if (pageCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageCount));
        }

        if (pageNumber <= 0 || pageNumber > pageCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageNumber),
                "The page number must be within the PDF page count.");
        }

        PageNumber = pageNumber;
        PageCount = pageCount;
    }

    public int PageNumber { get; }

    public int PageCount { get; }
}

public sealed record ProjectAsset
{
    [JsonConstructor]
    public ProjectAsset(
        Guid id,
        Guid sourceFileId,
        string originalPath,
        string packagePath,
        AssetKind kind,
        PdfPageInfo? pdfPage = null,
        string? ocrText = null,
        IReadOnlyDictionary<string, string>? ocrCache = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("The asset ID cannot be empty.", nameof(id));
        }

        if (sourceFileId == Guid.Empty)
        {
            throw new ArgumentException("The source-file ID cannot be empty.", nameof(sourceFileId));
        }

        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if ((kind == AssetKind.PdfPage) != (pdfPage is not null))
        {
            throw new ArgumentException(
                "PDF-page assets require PDF page information, and image assets must not have it.",
                nameof(pdfPage));
        }

        Id = id;
        SourceFileId = sourceFileId;
        OriginalPath = DomainValidation.EnsureNotBlank(originalPath, nameof(originalPath));
        PackagePath = PackagePathValidation.EnsureAssetPath(packagePath, nameof(packagePath));
        Kind = kind;
        PdfPage = pdfPage;
        OcrText = DomainValidation.EnsureOptionalText(ocrText, nameof(ocrText));
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ocrCache is not null)
        {
            foreach (var entry in ocrCache)
            {
                var key = DomainValidation.EnsureNotBlank(entry.Key, nameof(ocrCache));
                var text = DomainValidation.EnsureNotBlank(entry.Value, nameof(ocrCache));
                if (!cache.TryAdd(key, text))
                {
                    throw new ArgumentException(
                        "OCR cache keys must be unique.",
                        nameof(ocrCache));
                }
            }
        }

        OcrCache = cache;
    }

    public Guid Id { get; }

    public Guid SourceFileId { get; }

    public string OriginalPath { get; }

    public string PackagePath { get; }

    public AssetKind Kind { get; }

    public PdfPageInfo? PdfPage { get; }

    public string? OcrText { get; }

    public IReadOnlyDictionary<string, string> OcrCache { get; }
}

public sealed record ProjectPage
{
    [JsonConstructor]
    public ProjectPage(
        int number,
        IReadOnlyList<PageSlot> slots,
        IReadOnlyList<double>? rowWeights = null,
        IReadOnlyList<double>? columnWeights = null)
    {
        if (number <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(number));
        }

        ArgumentNullException.ThrowIfNull(slots);
        Number = number;
        Slots = slots.ToArray();
        RowWeights = ValidateWeights(rowWeights, nameof(rowWeights));
        ColumnWeights = ValidateWeights(columnWeights, nameof(columnWeights));
    }

    public int Number { get; }

    public IReadOnlyList<PageSlot> Slots { get; }

    public IReadOnlyList<double>? RowWeights { get; }

    public IReadOnlyList<double>? ColumnWeights { get; }

    private static IReadOnlyList<double>? ValidateWeights(
        IReadOnlyList<double>? weights,
        string parameterName)
    {
        if (weights is null)
        {
            return null;
        }

        var values = weights.ToArray();
        if (values.Length == 0 ||
            values.Any(static value => !double.IsFinite(value) || value <= 0))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Page grid weights must be finite and greater than zero.");
        }

        return values;
    }
}

public sealed record ProjectManifest
{
    public const int CurrentFormatVersion = 3;

    [JsonConstructor]
    public ProjectManifest(
        int formatVersion,
        string name,
        PageSetup pageSetup,
        IReadOnlyList<ProjectAsset> assets,
        IReadOnlyList<ProjectPage> pages,
        FitMode defaultFitMode = FitMode.Contain,
        string? prompt = null,
        string? aiOutput = null,
        string? ocrText = null,
        IReadOnlyList<ReimbursementDraftState>? reimbursementDrafts = null)
    {
        if (formatVersion is < 1 or > CurrentFormatVersion)
        {
            throw new NotSupportedException(
                $"Project format version {formatVersion} is not supported.");
        }

        Name = DomainValidation.EnsureNotBlank(name, nameof(name));
        PageSetup = pageSetup ?? throw new ArgumentNullException(nameof(pageSetup));
        if (!Enum.IsDefined(defaultFitMode))
        {
            throw new ArgumentOutOfRangeException(nameof(defaultFitMode));
        }

        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(pages);

        var assetArray = assets.ToArray();
        var pageArray = pages.ToArray();
        ValidateAssets(assetArray);
        ValidatePages(pageArray, assetArray);

        FormatVersion = formatVersion;
        Assets = assetArray;
        Pages = pageArray;
        DefaultFitMode = defaultFitMode;
        Prompt = DomainValidation.EnsureOptionalText(prompt, nameof(prompt));
        AiOutput = DomainValidation.EnsureOptionalText(aiOutput, nameof(aiOutput));
        OcrText = DomainValidation.EnsureOptionalText(ocrText, nameof(ocrText));
        ReimbursementDrafts = (reimbursementDrafts ?? []).ToArray();
    }

    public int FormatVersion { get; }

    public string Name { get; }

    public PageSetup PageSetup { get; }

    public IReadOnlyList<ProjectAsset> Assets { get; }

    public IReadOnlyList<ProjectPage> Pages { get; }

    public FitMode DefaultFitMode { get; }

    public string? Prompt { get; }

    public string? AiOutput { get; }

    public string? OcrText { get; }

    public IReadOnlyList<ReimbursementDraftState> ReimbursementDrafts { get; }

    public static ProjectManifest Create(
        string name,
        PageSetup pageSetup,
        IReadOnlyList<ProjectAsset> assets,
        IReadOnlyList<ProjectPage> pages,
        FitMode defaultFitMode = FitMode.Contain,
        string? prompt = null,
        string? aiOutput = null,
        string? ocrText = null,
        IReadOnlyList<ReimbursementDraftState>? reimbursementDrafts = null) =>
        new(
            CurrentFormatVersion,
            name,
            pageSetup,
            assets,
            pages,
            defaultFitMode,
            prompt,
            aiOutput,
            ocrText,
            reimbursementDrafts);

    private static void ValidateAssets(ProjectAsset[] assets)
    {
        if (assets.Any(asset => asset is null))
        {
            throw new ArgumentException("The asset list cannot contain null values.", nameof(assets));
        }

        if (assets.Select(asset => asset.Id).Distinct().Count() != assets.Length)
        {
            throw new ArgumentException("Asset IDs must be unique.", nameof(assets));
        }

        foreach (var sourceGroup in assets.GroupBy(asset => asset.SourceFileId))
        {
            if (sourceGroup.Select(asset => asset.OriginalPath).Distinct(StringComparer.Ordinal).Count() != 1)
            {
                throw new ArgumentException(
                    "Assets from one source-file ID must have the same original path.",
                    nameof(assets));
            }

            if (sourceGroup.Select(asset => asset.Kind == AssetKind.PdfPage).Distinct().Count() != 1)
            {
                throw new ArgumentException(
                    "One source file cannot mix image and PDF-page assets.",
                    nameof(assets));
            }

            var pdfPages = sourceGroup.Where(asset => asset.PdfPage is not null).ToArray();
            if (pdfPages.Length == 0)
            {
                continue;
            }

            if (pdfPages.Select(asset => asset.PdfPage!.PageCount).Distinct().Count() != 1)
            {
                throw new ArgumentException(
                    "PDF-page assets from one source must agree on page count.",
                    nameof(assets));
            }

            if (pdfPages.Select(asset => asset.PdfPage!.PageNumber).Distinct().Count() != pdfPages.Length)
            {
                throw new ArgumentException(
                    "The same PDF page cannot be imported twice as separate assets.",
                    nameof(assets));
            }
        }
    }

    private void ValidatePages(ProjectPage[] pages, ProjectAsset[] assets)
    {
        if (pages.Any(page => page is null))
        {
            throw new ArgumentException("The page list cannot contain null values.", nameof(pages));
        }

        var assetIds = assets.Select(asset => asset.Id).ToHashSet();
        for (var pageIndex = 0; pageIndex < pages.Length; pageIndex++)
        {
            var page = pages[pageIndex];
            if (page.Number != pageIndex + 1)
            {
                throw new ArgumentException(
                    "Project pages must be numbered consecutively from one.",
                    nameof(pages));
            }

            var expectedSlots = GridCalculator.CalculateSlots(
                PageSetup,
                page.RowWeights,
                page.ColumnWeights);
            if (page.Slots.Count != expectedSlots.Count)
            {
                throw new ArgumentException(
                    "Every project page must contain the configured grid slots.",
                    nameof(pages));
            }

            for (var slotIndex = 0; slotIndex < page.Slots.Count; slotIndex++)
            {
                var actual = page.Slots[slotIndex];
                var expected = expectedSlots[slotIndex];
                if (actual.Index != expected.Index
                    || actual.Row != expected.Row
                    || actual.Column != expected.Column
                    || actual.Bounds != expected.Bounds)
                {
                    throw new ArgumentException(
                        "Page slots must match the configured row-major grid.",
                        nameof(pages));
                }

                if (actual.AssetId is { } assetId && !assetIds.Contains(assetId))
                {
                    throw new ArgumentException(
                        "A page slot references an asset that is not in the manifest.",
                        nameof(pages));
                }
            }
        }
    }
}
