using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    public string GetLedgerPath(string archiveRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        return Path.Combine(archiveRoot, LedgerFileName);
    }

    public async Task<ReimbursementLedger> LoadAsync(
        string archiveRoot,
        CancellationToken cancellationToken = default)
    {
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

        return ledger.SchemaVersion == ReimbursementLedger.CurrentSchemaVersion
            ? ledger
            : ledger with { SchemaVersion = ReimbursementLedger.CurrentSchemaVersion };
    }

    public async Task SaveAsync(
        string archiveRoot,
        ReimbursementLedger ledger,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        ArgumentNullException.ThrowIfNull(ledger);
        Directory.CreateDirectory(archiveRoot);
        var path = GetLedgerPath(archiveRoot);
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer
                    .SerializeAsync(stream, ledger, _jsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
