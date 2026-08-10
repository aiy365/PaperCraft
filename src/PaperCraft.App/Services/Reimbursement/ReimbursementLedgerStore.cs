using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperCraft.App.Services.Data;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Reimbursement;

public sealed class ReimbursementLedgerStore
{
    public const string LedgerFileName = "ledger.json";
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly AccountSetStore _accountSetStore;

    public ReimbursementLedgerStore(AccountSetStore? accountSetStore = null)
    {
        _accountSetStore = accountSetStore ?? new AccountSetStore();
    }

    public string GetLedgerPath(string archiveRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        return Path.Combine(archiveRoot, LedgerFileName);
    }

    public async Task<ReimbursementLedger> LoadAsync(
        string archiveRoot,
        CancellationToken cancellationToken = default)
    {
        var accountSetLedger = await _accountSetStore
            .LoadReimbursementLedgerAsync(cancellationToken)
            .ConfigureAwait(false);
        if (accountSetLedger is not null)
        {
            return accountSetLedger;
        }

        var path = GetLedgerPath(archiveRoot);
        if (!File.Exists(path))
        {
            return ReimbursementLedger.Empty();
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var ledger = await JsonSerializer
            .DeserializeAsync<ReimbursementLedger>(stream, _jsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (ledger is null || ledger.SchemaVersion is < 1 or > ReimbursementLedger.CurrentSchemaVersion)
        {
            throw new InvalidDataException("报销台账版本不受支持。");
        }

        var normalized = ledger.SchemaVersion == ReimbursementLedger.CurrentSchemaVersion
            ? ledger
            : ledger with { SchemaVersion = ReimbursementLedger.CurrentSchemaVersion };
        await _accountSetStore.SaveReimbursementLedgerAsync(normalized, cancellationToken)
            .ConfigureAwait(false);
        return normalized;
    }

    public async Task SaveAsync(
        string archiveRoot,
        ReimbursementLedger ledger,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        ArgumentNullException.ThrowIfNull(ledger);
        await _accountSetStore.SaveReimbursementLedgerAsync(ledger, cancellationToken)
            .ConfigureAwait(false);
    }
}
