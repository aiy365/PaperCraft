using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementSplitPlannerTests
{
    [Fact]
    public void AssignEvenly_PreservesOrderAndBalancesFiveItemsAcrossTwoForms()
    {
        var entries = Enumerable.Range(1, 5).Select(CreateEntry).ToArray();

        var assignments = ReimbursementSplitPlanner.AssignEvenly(entries, 2);

        Assert.Equal([1, 1, 1, 2, 2], entries.Select(entry => assignments[entry.Id]));
    }

    [Fact]
    public void CreateGroups_RejectsAnEmptyTargetForm()
    {
        var entries = Enumerable.Range(1, 3).Select(CreateEntry).ToArray();
        var assignments = entries.ToDictionary(static entry => entry.Id, static _ => 1);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            ReimbursementSplitPlanner.CreateGroups(entries, assignments, 2));

        Assert.Contains("至少包含一项", exception.Message);
    }

    [Fact]
    public void ReassignBatches_PreservesIdentityAndDuplicateEvidenceWhileChangingOnlyGrouping()
    {
        var entries = Enumerable.Range(1, 3)
            .Select(CreateEntry)
            .Select(entry => entry.MarkPrinted("RB-OLD", $@"C:\archive\{entry.Number}.png", DateTimeOffset.Now))
            .ToArray();
        var ledger = ReimbursementLedger.Empty().AddPrintedEntries(entries);
        var assignments = new Dictionary<Guid, string>
        {
            [entries[0].Id] = "RB-NEW-1",
            [entries[1].Id] = "RB-NEW-1",
            [entries[2].Id] = "RB-NEW-2",
        };

        var updated = ledger.ReassignBatches(assignments, DateTimeOffset.Now);

        Assert.Equal(["RB-NEW-1", "RB-NEW-1", "RB-NEW-2"], updated.Entries.Select(static entry => entry.BatchId));
        Assert.Equal(entries.Select(static entry => entry.Id), updated.Entries.Select(static entry => entry.Id));
        Assert.Equal(entries.Select(static entry => entry.ArchivedEvidencePath), updated.Entries.Select(static entry => entry.ArchivedEvidencePath));
        Assert.Equal(ledger.Entries.Select(static entry => entry.DuplicateKey), updated.Entries.Select(static entry => entry.DuplicateKey));
        Assert.Equal(4, updated.NextNumber);
    }

    private static ReimbursementEntry CreateEntry(int number) =>
        new(
            Guid.NewGuid(),
            number,
            "其他",
            $"26080{number}",
            $"费用 {number}",
            number * 10,
            $"第 1 页 · 槽位 {number}");
}
