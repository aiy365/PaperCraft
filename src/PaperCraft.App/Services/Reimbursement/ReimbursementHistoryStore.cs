using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Reimbursement;

public sealed class ReimbursementHistoryStore
{
    public const string HistoryFileName = "history.json";
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string GetHistoryPath(string archiveRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        return Path.Combine(archiveRoot, HistoryFileName);
    }

    public async Task<HistoricalReimbursementIndex> LoadAsync(
        string archiveRoot,
        CancellationToken cancellationToken = default)
    {
        var path = GetHistoryPath(archiveRoot);
        if (!File.Exists(path))
        {
            return HistoricalReimbursementIndex.Empty();
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var history = await JsonSerializer
            .DeserializeAsync<HistoricalReimbursementIndex>(stream, _jsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (history is null ||
            history.SchemaVersion != HistoricalReimbursementIndex.CurrentSchemaVersion ||
            history.Records.Any(static record =>
                record.Id == Guid.Empty ||
                record.Amount <= 0 ||
                string.IsNullOrWhiteSpace(record.Summary) ||
                string.IsNullOrWhiteSpace(record.SourceKey)))
        {
            throw new InvalidDataException("历史报销查重库格式无效或版本不受支持。");
        }

        return history;
    }

    public async Task SaveAsync(
        string archiveRoot,
        HistoricalReimbursementIndex history,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);
        ArgumentNullException.ThrowIfNull(history);
        Directory.CreateDirectory(archiveRoot);
        var path = GetHistoryPath(archiveRoot);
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
                    .SerializeAsync(stream, history, _jsonOptions, cancellationToken)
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
