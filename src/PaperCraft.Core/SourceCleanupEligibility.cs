namespace PaperCraft.Core;

public readonly record struct PrintPageRange
{
    public PrintPageRange(int from, int to)
    {
        if (from <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }

        if (to < from)
        {
            throw new ArgumentOutOfRangeException(nameof(to), "The end page cannot precede the start page.");
        }

        From = from;
        To = to;
    }

    public int From { get; }

    public int To { get; }

    public bool Contains(int pageNumber) => pageNumber >= From && pageNumber <= To;
}

public sealed record EligibleSourceFile(Guid SourceFileId, string OriginalPath);

public static class SourceCleanupEligibility
{
    public static IReadOnlyList<EligibleSourceFile> FindEligibleSources(
        ProjectManifest project,
        PrintPageRange printRange) =>
        FindEligibleSources(
            project,
            project.Pages
                .Select(page => page.Number)
                .Where(printRange.Contains));

    public static IReadOnlyList<EligibleSourceFile> FindEligibleSources(
        ProjectManifest project,
        IEnumerable<int> printedPageNumbers)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(printedPageNumbers);

        var printedPages = printedPageNumbers.ToHashSet();
        if (printedPages.Any(pageNumber => pageNumber <= 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(printedPageNumbers),
                "Printed page numbers must be greater than zero.");
        }

        if (printedPages.Count == 0)
        {
            return [];
        }

        var placements = new Dictionary<Guid, List<int>>();
        foreach (var page in project.Pages)
        {
            foreach (var assetId in page.Slots
                         .Where(slot => slot.AssetId.HasValue)
                         .Select(slot => slot.AssetId!.Value))
            {
                if (!placements.TryGetValue(assetId, out var pageNumbers))
                {
                    pageNumbers = [];
                    placements.Add(assetId, pageNumbers);
                }

                pageNumbers.Add(page.Number);
            }
        }

        var eligible = new List<EligibleSourceFile>();
        foreach (var source in project.Assets.GroupBy(asset => asset.SourceFileId))
        {
            var allImportedItemsWerePrinted = source.All(asset =>
                placements.TryGetValue(asset.Id, out var pageNumbers)
                && pageNumbers.Count > 0
                && pageNumbers.All(printedPages.Contains));

            if (allImportedItemsWerePrinted)
            {
                eligible.Add(new EligibleSourceFile(
                    source.Key,
                    source.First().OriginalPath));
            }
        }

        return eligible;
    }
}
