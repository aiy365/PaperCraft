using PaperCraft.App.Services.Reimbursement;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementHistoryStoreTests
{
    [Fact]
    public async Task HistoryStore_RoundTripsHistoricalIndex()
    {
        using var temporary = new TemporaryDirectory();
        var store = new ReimbursementHistoryStore();
        var importedAt = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var record = new HistoricalReimbursementRecord(
            Guid.NewGuid(),
            "2026-07-25",
            "ChatGPT Plus成品号",
            16.23m,
            "旧台账 / 第 1 行",
            "old:1",
            HistoricalReimbursementConfidence.High,
            importedAt);
        var index = new HistoricalReimbursementIndex(
            HistoricalReimbursementIndex.CurrentSchemaVersion,
            [record],
            [new HistoricalReimbursementImportBatch("HIST1", importedAt, ["old.xlsx"], 1, 0, "report.xlsx")]);

        await store.SaveAsync(temporary.Path, index);
        var loaded = await store.LoadAsync(temporary.Path);

        Assert.Equal(HistoricalReimbursementIndex.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal(HistoricalReimbursementConfidence.High, loaded.Records[0].Confidence);
        Assert.Equal(16.23m, loaded.Records[0].Amount);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"PaperCraft.History.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
