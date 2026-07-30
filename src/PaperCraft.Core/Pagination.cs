namespace PaperCraft.Core;

public static class AutoPaginator
{
    public static IReadOnlyList<ProjectPage> Paginate(
        IEnumerable<ProjectAsset> assets,
        PageSetup pageSetup)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return Paginate(assets.Select(asset =>
            asset?.Id ?? throw new ArgumentException("Assets cannot contain null values.", nameof(assets))),
            pageSetup);
    }

    public static IReadOnlyList<ProjectPage> Paginate(
        IEnumerable<Guid> assetIds,
        PageSetup pageSetup)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        ArgumentNullException.ThrowIfNull(pageSetup);

        var ids = assetIds.ToArray();
        if (ids.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException("Asset IDs cannot be empty.", nameof(assetIds));
        }

        if (ids.Length == 0)
        {
            return [];
        }

        var emptySlots = GridCalculator.CalculateSlots(pageSetup);
        var pageCount = (ids.Length + emptySlots.Count - 1) / emptySlots.Count;
        var pages = new ProjectPage[pageCount];
        for (var pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            var slots = emptySlots.ToArray();
            var firstAssetIndex = pageIndex * slots.Length;
            var assignedCount = Math.Min(slots.Length, ids.Length - firstAssetIndex);
            for (var slotIndex = 0; slotIndex < assignedCount; slotIndex++)
            {
                slots[slotIndex] = slots[slotIndex].Assign(ids[firstAssetIndex + slotIndex]);
            }

            pages[pageIndex] = new ProjectPage(pageIndex + 1, slots);
        }

        return pages;
    }
}
