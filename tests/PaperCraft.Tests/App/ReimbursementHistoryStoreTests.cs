using PaperCraft.App.Services.Data;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.Core;
using System.Text.Json;

namespace PaperCraft.Tests.App;

public sealed class ReimbursementHistoryStoreTests
{
    [Fact]
    public async Task HistoryStore_RoundTripsHistoricalIndex()
    {
        using var temporary = new TemporaryDirectory();
        var accountSet = new AccountSetStore(
            Path.Combine(temporary.Path, "account-set.db"),
            Path.Combine(temporary.Path, "backups"));
        var store = new ReimbursementHistoryStore(accountSet);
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

    [Fact]
    public async Task HistoryStore_ImportsLegacyJsonIntoAccountSet()
    {
        using var temporary = new TemporaryDirectory();
        var accountSet = new AccountSetStore(
            Path.Combine(temporary.Path, "account-set.db"),
            Path.Combine(temporary.Path, "backups"));
        var importedAt = new DateTimeOffset(2026, 8, 3, 10, 0, 0, TimeSpan.FromHours(8));
        var history = new HistoricalReimbursementIndex(
            HistoricalReimbursementIndex.CurrentSchemaVersion,
            [new HistoricalReimbursementRecord(
                Guid.NewGuid(),
                "2026-07-25",
                "旧版查重记录",
                12.30m,
                "旧台账 / 第 1 行",
                "old:1",
                HistoricalReimbursementConfidence.High,
                importedAt)],
            []);
        var legacyPath = Path.Combine(temporary.Path, ReimbursementHistoryStore.HistoryFileName);
        await File.WriteAllTextAsync(legacyPath, JsonSerializer.Serialize(history));
        var store = new ReimbursementHistoryStore(accountSet);

        _ = await store.LoadAsync(temporary.Path);
        File.Delete(legacyPath);
        var reopened = await new ReimbursementHistoryStore(accountSet).LoadAsync(temporary.Path);

        Assert.Equal("旧版查重记录", Assert.Single(reopened.Records).Summary);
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
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
