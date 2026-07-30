using PaperCraft.Core;
using Xunit;

namespace PaperCraft.Tests.Core;

public sealed class PaginationAndEligibilityTests
{
    [Fact]
    public void AutoPaginator_FillsSlotsAcrossPagesInRowMajorOrder()
    {
        var setup = CreateTwoByTwoSetup();
        var assetIds = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();

        var pages = AutoPaginator.Paginate(assetIds, setup);

        Assert.Equal(2, pages.Count);
        Assert.Equal(new[] { 1, 2 }, pages.Select(page => page.Number));
        Assert.Equal(assetIds[..4], pages[0].Slots.Select(slot => slot.AssetId!.Value));
        Assert.Equal(assetIds[4], pages[1].Slots[0].AssetId);
        Assert.All(pages[1].Slots.Skip(1), slot => Assert.Null(slot.AssetId));
        Assert.Equal(
            new[] { (0, 0), (0, 1), (1, 0), (1, 1) },
            pages[0].Slots.Select(slot => (slot.Row, slot.Column)));
    }

    [Fact]
    public void AutoPaginator_EmptyInputProducesNoBlankPage()
    {
        Assert.Empty(AutoPaginator.Paginate(Array.Empty<Guid>(), CreateTwoByTwoSetup()));
    }

    [Fact]
    public void Manifest_RejectsUnknownAssetReferencesAndNonConsecutivePages()
    {
        var setup = CreateTwoByTwoSetup();
        var unknownAsset = Guid.NewGuid();
        var page = new ProjectPage(
            1,
            GridCalculator.CalculateSlots(setup)
                .Select((slot, index) => index == 0 ? slot.Assign(unknownAsset) : slot)
                .ToArray());

        Assert.Throws<ArgumentException>(() => ProjectManifest.Create(
            "Invalid",
            setup,
            [],
            [page]));

        Assert.Throws<ArgumentException>(() => ProjectManifest.Create(
            "Invalid",
            setup,
            [],
            [new ProjectPage(2, GridCalculator.CalculateSlots(setup))]));
    }

    [Fact]
    public void PdfPageInfo_RequiresAnExistingOneBasedPage()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfPageInfo(0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfPageInfo(3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfPageInfo(1, 0));
        Assert.Equal(2, new PdfPageInfo(2, 2).PageNumber);
    }

    [Fact]
    public void CleanupEligibility_RequiresEveryImportedPdfPageInsidePrintSelection()
    {
        var setup = CreateOneByOneSetup();
        var pdfSourceId = Guid.NewGuid();
        var imageSourceId = Guid.NewGuid();
        var pdfPage1 = CreatePdfAsset(pdfSourceId, 1, 2);
        var pdfPage2 = CreatePdfAsset(pdfSourceId, 2, 2);
        var image = CreateImageAsset(imageSourceId, "photo.png");
        var assets = new[] { pdfPage1, pdfPage2, image };
        var pages = AutoPaginator.Paginate(assets, setup);
        var manifest = ProjectManifest.Create("Cleanup", setup, assets, pages);

        var firstPage = SourceCleanupEligibility.FindEligibleSources(
            manifest,
            new PrintPageRange(1, 1));
        var firstTwoPages = SourceCleanupEligibility.FindEligibleSources(
            manifest,
            new PrintPageRange(1, 2));
        var lastPage = SourceCleanupEligibility.FindEligibleSources(
            manifest,
            new PrintPageRange(3, 3));
        var allPages = SourceCleanupEligibility.FindEligibleSources(
            manifest,
            new PrintPageRange(1, 3));

        Assert.DoesNotContain(firstPage, source => source.SourceFileId == pdfSourceId);
        Assert.Contains(firstTwoPages, source => source.SourceFileId == pdfSourceId);
        Assert.DoesNotContain(firstTwoPages, source => source.SourceFileId == imageSourceId);
        Assert.DoesNotContain(lastPage, source => source.SourceFileId == pdfSourceId);
        Assert.Contains(lastPage, source => source.SourceFileId == imageSourceId);
        Assert.Equal(
            new[] { imageSourceId, pdfSourceId }.Order(),
            allPages.Select(source => source.SourceFileId).Order());
    }

    [Fact]
    public void CleanupEligibility_IsConservativeForUnplacedOrPartiallyPrintedUses()
    {
        var setup = CreateOneByOneSetup();
        var sourceId = Guid.NewGuid();
        var placed = CreateImageAsset(sourceId, "same.png");
        var unplaced = new ProjectAsset(
            Guid.NewGuid(),
            sourceId,
            placed.OriginalPath,
            placed.PackagePath,
            AssetKind.Image);
        var manifestWithUnplaced = ProjectManifest.Create(
            "Unplaced",
            setup,
            [placed, unplaced],
            AutoPaginator.Paginate([placed], setup));

        Assert.Empty(SourceCleanupEligibility.FindEligibleSources(
            manifestWithUnplaced,
            new PrintPageRange(1, 1)));

        var duplicatedPages = AutoPaginator.Paginate([placed.Id, placed.Id], setup);
        var duplicatedManifest = ProjectManifest.Create(
            "Two uses",
            setup,
            [placed],
            duplicatedPages);

        Assert.Empty(SourceCleanupEligibility.FindEligibleSources(
            duplicatedManifest,
            new PrintPageRange(1, 1)));
    }

    private static PageSetup CreateTwoByTwoSetup() => new(
        PaperDefinition.A4(),
        new GridDefinition(
            2,
            2,
            ThicknessMm.Uniform(10),
            5,
            5,
            LayoutAreaMode.FullSheet));

    private static PageSetup CreateOneByOneSetup() => new(
        PaperDefinition.A4(),
        new GridDefinition(
            1,
            1,
            ThicknessMm.Zero,
            0,
            0,
            LayoutAreaMode.FullSheet));

    private static ProjectAsset CreatePdfAsset(Guid sourceId, int page, int count) => new(
        Guid.NewGuid(),
        sourceId,
        @"C:\input\document.pdf",
        $"assets/{sourceId:N}.pdf",
        AssetKind.PdfPage,
        new PdfPageInfo(page, count));

    private static ProjectAsset CreateImageAsset(Guid sourceId, string fileName) => new(
        Guid.NewGuid(),
        sourceId,
        $@"C:\input\{fileName}",
        $"assets/{sourceId:N}.png",
        AssetKind.Image);
}
