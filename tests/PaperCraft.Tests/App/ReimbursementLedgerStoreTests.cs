using PaperCraft.App.Services.Reimbursement;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementLedgerStoreTests
{
    [Fact]
    public async Task LedgerStore_RoundTripsLedgerInArchiveRoot()
    {
        using var temporary = new TemporaryDirectory();
        var store = new ReimbursementLedgerStore();
        var timestamp = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var entry = new ReimbursementEntry(
            Guid.NewGuid(),
            12,
            "办公用品",
            "260803",
            "打印纸",
            18.2m,
            "第 1 页 · 槽位 1")
            .MarkPrinted(
                ReimbursementBatch.CreateBatchId(timestamp),
                Path.Combine(temporary.Path, "260803_0012.png"),
                timestamp);
        var ledger = ReimbursementLedger.Empty().AddPrintedEntries([entry]);

        await store.SaveAsync(temporary.Path, ledger);
        var loaded = await store.LoadAsync(temporary.Path);

        Assert.Equal(13, loaded.NextNumber);
        Assert.Single(loaded.Entries);
        Assert.Equal("办公用品", loaded.Entries[0].Category);
        Assert.Equal(ReimbursementStatus.Printed, loaded.Entries[0].Status);
        Assert.True(File.Exists(Path.Combine(temporary.Path, ReimbursementLedgerStore.LedgerFileName)));
    }

    [Fact]
    public void RemoveEntries_RemovesRecordWithoutRewindingNumberSequence()
    {
        var first = new ReimbursementEntry(
            Guid.NewGuid(),
            41,
            "办公用品",
            "260803",
            "打印纸",
            18.2m,
            "第 1 页 · 槽位 1");
        var second = first with
        {
            Id = Guid.NewGuid(),
            Number = 42,
            Summary = "墨盒",
        };
        var ledger = ReimbursementLedger.Empty().AddPrintedEntries([first, second]);

        var removed = ledger.RemoveEntries([first.Id]);

        Assert.Single(removed.Entries);
        Assert.Equal(second.Id, removed.Entries[0].Id);
        Assert.Equal(43, removed.NextNumber);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"PaperCraft.Reimbursement.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
