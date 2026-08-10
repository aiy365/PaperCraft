using PaperCraft.App.Services.Data;
using PaperCraft.Core;
using Xunit;

namespace PaperCraft.Tests.App;

public sealed class AccountSetStoreTests
{
    [Fact]
    public async Task AccountSet_PersistsSingleWorkspaceAcrossInstances()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "account-set.db");
        var backupDirectory = Path.Combine(temporary.Path, "backups");
        var firstStore = new AccountSetStore(databasePath, backupDirectory);

        await firstStore.SaveWorkspaceAsync(CreatePayload("首次保存"));
        await firstStore.SaveWorkspaceAsync(CreatePayload("最后现场"));

        var reopenedStore = new AccountSetStore(databasePath, backupDirectory);
        var workspace = await reopenedStore.LoadWorkspaceAsync();
        var snapshot = await reopenedStore.GetSnapshotAsync();

        Assert.NotNull(workspace);
        Assert.Equal("最后现场", workspace.Manifest.Name);
        Assert.True(snapshot.HasWorkspace);
        Assert.NotNull(snapshot.LastSavedAt);
    }

    [Fact]
    public async Task AccountSet_RestoreCreatesSafetyBackupAndRestoresWorkspace()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "account-set.db");
        var backupDirectory = Path.Combine(temporary.Path, "backups");
        var store = new AccountSetStore(databasePath, backupDirectory);

        await store.SaveWorkspaceAsync(CreatePayload("备份内现场"));
        var originalLedger = ReimbursementLedger.Empty().AddPrintedEntries(
        [
            new ReimbursementEntry(
                Guid.NewGuid(),
                9,
                "其他",
                "260806",
                "备份内报销记录",
                12.34m,
                "人工录入"),
        ]);
        await store.SaveReimbursementLedgerAsync(originalLedger);
        var backup = await store.CreateBackupAsync();
        await store.SaveWorkspaceAsync(CreatePayload("备份后现场"));
        await store.SaveReimbursementLedgerAsync(ReimbursementLedger.Empty());

        await store.RestoreBackupAsync(backup.Path);

        var restored = await store.LoadWorkspaceAsync();
        Assert.NotNull(restored);
        Assert.Equal("备份内现场", restored.Manifest.Name);
        var restoredLedger = await store.LoadReimbursementLedgerAsync();
        Assert.NotNull(restoredLedger);
        Assert.Equal("备份内报销记录", Assert.Single(restoredLedger.Entries).Summary);
        Assert.True(store.ListBackups().Count >= 2);
    }

    [Fact]
    public async Task AccountSet_InvalidBackupDoesNotChangeCurrentWorkspace()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "account-set.db");
        var backupDirectory = Path.Combine(temporary.Path, "backups");
        var invalidBackup = Path.Combine(temporary.Path, "invalid.db");
        await File.WriteAllTextAsync(invalidBackup, "not a sqlite database");
        var store = new AccountSetStore(databasePath, backupDirectory);
        await store.SaveWorkspaceAsync(CreatePayload("应当保留"));

        await Assert.ThrowsAnyAsync<Exception>(() => store.RestoreBackupAsync(invalidBackup));

        var workspace = await store.LoadWorkspaceAsync();
        Assert.NotNull(workspace);
        Assert.Equal("应当保留", workspace.Manifest.Name);
        Assert.Empty(store.ListBackups());
    }

    private static ProjectPackage CreatePayload(string name)
    {
        var setup = new PageSetup(
            PaperDefinition.A4(PageOrientation.Landscape),
            new GridDefinition(
                1,
                1,
                ThicknessMm.Uniform(3),
                0,
                0,
                LayoutAreaMode.FullSheet));
        var manifest = ProjectManifest.Create(
            name,
            setup,
            [],
            [new ProjectPage(1, GridCalculator.CalculateSlots(setup))]);
        return new ProjectPackage(manifest, new Dictionary<string, byte[]>());
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"PaperCraft.AccountSet.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
