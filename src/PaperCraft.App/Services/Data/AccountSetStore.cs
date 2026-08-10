using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Data;

public sealed record AccountSetSnapshot(
    string DatabasePath,
    string BackupDirectory,
    bool HasWorkspace,
    long DatabaseSizeBytes,
    DateTimeOffset? LastSavedAt,
    DateTimeOffset? LastBackupAt);

public sealed record AccountSetBackupInfo(
    string Path,
    DateTimeOffset CreatedAt,
    long SizeBytes);

public sealed class AccountSetStore
{
    private const int SchemaVersion = 1;
    private const string LedgerStateKey = "reimbursement-ledger";
    private const string HistoryStateKey = "reimbursement-history";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AccountSetStore(string? databasePath = null, string? backupDirectory = null)
    {
        DatabasePath = databasePath ?? GetDefaultDatabasePath();
        BackupDirectory = backupDirectory ?? GetDefaultBackupDirectory();
    }

    public string DatabasePath { get; }

    public string BackupDirectory { get; }

    public static string GetDefaultDatabasePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PaperCraft",
            "Data",
            "papercraft.db");

    public static string GetDefaultBackupDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PaperCraft",
            "Backups");

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ProjectPackage?> LoadWorkspaceAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT payload FROM workspace_state WHERE id = 1;";
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is byte[] payload
                ? await ProjectPackageStore.LoadAsync(payload, cancellationToken).ConfigureAwait(false)
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveWorkspaceAsync(
        ProjectPackage workspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var payload = await ProjectPackageStore.ToBytesAsync(workspace, cancellationToken)
            .ConfigureAwait(false);
        var now = FormatTimestamp(DateTimeOffset.UtcNow);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO workspace_state (id, payload, updated_utc)
                VALUES (1, $payload, $updated)
                ON CONFLICT(id) DO UPDATE SET
                    payload = excluded.payload,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.Add("$payload", SqliteType.Blob).Value = payload;
            command.Parameters.AddWithValue("$updated", now);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AccountSetSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT updated_utc FROM workspace_state WHERE id = 1;";
            var updatedText = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                as string;
            var backups = EnumerateBackups();
            var databaseSize = GetFileSizeIfPresent(DatabasePath)
                               + GetFileSizeIfPresent($"{DatabasePath}-wal")
                               + GetFileSizeIfPresent($"{DatabasePath}-shm");
            return new AccountSetSnapshot(
                DatabasePath,
                BackupDirectory,
                updatedText is not null,
                databaseSize,
                updatedText is null ? null : ParseTimestamp(updatedText),
                backups.FirstOrDefault()?.CreatedAt);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<AccountSetBackupInfo> ListBackups() => EnumerateBackups();

    public async Task<ReimbursementLedger?> LoadReimbursementLedgerAsync(
        CancellationToken cancellationToken = default)
    {
        var payload = await LoadDomainStateAsync(LedgerStateKey, cancellationToken)
            .ConfigureAwait(false);
        if (payload is null)
        {
            return null;
        }

        var ledger = JsonSerializer.Deserialize<ReimbursementLedger>(payload, JsonOptions);
        if (ledger is null || ledger.SchemaVersion is < 1 or > ReimbursementLedger.CurrentSchemaVersion)
        {
            throw new InvalidDataException("账套中的报销台账版本不受支持。");
        }

        return ledger.SchemaVersion == ReimbursementLedger.CurrentSchemaVersion
            ? ledger
            : ledger with { SchemaVersion = ReimbursementLedger.CurrentSchemaVersion };
    }

    public Task SaveReimbursementLedgerAsync(
        ReimbursementLedger ledger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        return SaveDomainStateAsync(
            LedgerStateKey,
            JsonSerializer.SerializeToUtf8Bytes(ledger, JsonOptions),
            cancellationToken);
    }

    public async Task<HistoricalReimbursementIndex?> LoadReimbursementHistoryAsync(
        CancellationToken cancellationToken = default)
    {
        var payload = await LoadDomainStateAsync(HistoryStateKey, cancellationToken)
            .ConfigureAwait(false);
        if (payload is null)
        {
            return null;
        }

        var history = JsonSerializer.Deserialize<HistoricalReimbursementIndex>(payload, JsonOptions);
        if (history is null ||
            history.SchemaVersion != HistoricalReimbursementIndex.CurrentSchemaVersion ||
            history.Records.Any(static record =>
                record.Id == Guid.Empty ||
                record.Amount <= 0 ||
                string.IsNullOrWhiteSpace(record.Summary) ||
                string.IsNullOrWhiteSpace(record.SourceKey)))
        {
            throw new InvalidDataException("账套中的历史报销查重库格式无效或版本不受支持。");
        }

        return history;
    }

    public Task SaveReimbursementHistoryAsync(
        HistoricalReimbursementIndex history,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        return SaveDomainStateAsync(
            HistoryStateKey,
            JsonSerializer.SerializeToUtf8Bytes(history, JsonOptions),
            cancellationToken);
    }

    public async Task<AccountSetBackupInfo> CreateBackupAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            return await CreateBackupCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RestoreBackupAsync(
        string backupPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        var fullBackupPath = Path.GetFullPath(backupPath);
        if (!File.Exists(fullBackupPath))
        {
            throw new FileNotFoundException("找不到所选账套备份。", fullBackupPath);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await ValidateDatabaseAsync(fullBackupPath, cancellationToken).ConfigureAwait(false);
            await CreateBackupCoreAsync(cancellationToken, "恢复前").ConfigureAwait(false);

            SqliteConnection.ClearAllPools();
            var directory = Path.GetDirectoryName(DatabasePath)!;
            Directory.CreateDirectory(directory);
            DeleteIfPresent($"{DatabasePath}-wal");
            DeleteIfPresent($"{DatabasePath}-shm");
            var temporaryPath = Path.Combine(directory, $"restore-{Guid.NewGuid():N}.db");
            try
            {
                File.Copy(fullBackupPath, temporaryPath, overwrite: false);
                File.Move(temporaryPath, DatabasePath, overwrite: true);
            }
            finally
            {
                DeleteIfPresent(temporaryPath);
            }

            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        Directory.CreateDirectory(BackupDirectory);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            PRAGMA wal_autocheckpoint = 250;
            CREATE TABLE IF NOT EXISTS metadata (
                key TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS workspace_state (
                id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
                payload BLOB NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS domain_state (
                key TEXT PRIMARY KEY NOT NULL,
                payload BLOB NOT NULL,
                updated_utc TEXT NOT NULL
            );
            INSERT INTO metadata (key, value)
            VALUES ('schema-version', '1')
            ON CONFLICT(key) DO NOTHING;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "SELECT value FROM metadata WHERE key = 'schema-version';";
        var versionText = await versionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
            as string;
        if (!int.TryParse(versionText, CultureInfo.InvariantCulture, out var version) ||
            version != SchemaVersion)
        {
            throw new InvalidDataException("账套版本不受当前 PaperCraft 支持。");
        }
    }

    private async Task<AccountSetBackupInfo> CreateBackupCoreAsync(
        CancellationToken cancellationToken,
        string? suffix = null)
    {
        Directory.CreateDirectory(BackupDirectory);
        var now = DateTimeOffset.Now;
        var suffixPart = string.IsNullOrWhiteSpace(suffix) ? string.Empty : $"-{suffix}";
        var path = Path.Combine(
            BackupDirectory,
            $"papercraft-{now:yyyyMMdd-HHmmssfff}{suffixPart}.db");
        var sourceBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
        };
        var targetBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        await using var source = new SqliteConnection(sourceBuilder.ToString());
        await using var target = new SqliteConnection(targetBuilder.ToString());
        await source.OpenAsync(cancellationToken).ConfigureAwait(false);
        await target.OpenAsync(cancellationToken).ConfigureAwait(false);
        source.BackupDatabase(target);
        var info = new FileInfo(path);
        return new AccountSetBackupInfo(path, now, info.Length);
    }

    private async Task<byte[]?> LoadDomainStateAsync(
        string key,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT payload FROM domain_state WHERE key = $key;";
            command.Parameters.AddWithValue("$key", key);
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[];
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SaveDomainStateAsync(
        string key,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO domain_state (key, payload, updated_utc)
                VALUES ($key, $payload, $updated)
                ON CONFLICT(key) DO UPDATE SET
                    payload = excluded.payload,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.Add("$payload", SqliteType.Blob).Value = payload;
            command.Parameters.AddWithValue("$updated", FormatTimestamp(DateTimeOffset.UtcNow));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<AccountSetBackupInfo> EnumerateBackups()
    {
        if (!Directory.Exists(BackupDirectory))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(BackupDirectory, "papercraft-*.db", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(static info => info.LastWriteTimeUtc)
            .Select(static info => new AccountSetBackupInfo(
                info.FullName,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero).ToLocalTime(),
                info.Length))
            .ToArray();
    }

    private static async Task ValidateDatabaseAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
        };
        await using var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var integrityCommand = connection.CreateCommand())
        {
            integrityCommand.CommandText = "PRAGMA quick_check;";
            var result = await integrityCommand.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false) as string;
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("所选账套备份未通过数据库完整性检查。");
            }
        }

        await using (var versionCommand = connection.CreateCommand())
        {
            versionCommand.CommandText = "SELECT value FROM metadata WHERE key = 'schema-version';";
            var versionText = await versionCommand.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false) as string;
            if (!int.TryParse(versionText, CultureInfo.InvariantCulture, out var version) ||
                version != SchemaVersion)
            {
                throw new InvalidDataException("所选文件不是当前版本可恢复的 PaperCraft 账套备份。");
            }
        }

        await using var payloadCommand = connection.CreateCommand();
        payloadCommand.CommandText = "SELECT payload FROM workspace_state WHERE id = 1;";
        var payloadResult = await payloadCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (payloadResult is byte[] payload)
        {
            _ = await ProjectPackageStore.LoadAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        else if (payloadResult is not null)
        {
            throw new InvalidDataException("账套备份中存在无效的工作台数据。");
        }

        await using (var tableCommand = connection.CreateCommand())
        {
            tableCommand.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'domain_state';";
            var tableCount = Convert.ToInt32(
                await tableCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (tableCount == 0)
            {
                return;
            }
        }

        await using var domainCommand = connection.CreateCommand();
        domainCommand.CommandText = "SELECT key, payload FROM domain_state;";
        await using var reader = await domainCommand.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = reader.GetString(0);
            var domainPayload = (byte[])reader[1];
            if (key == LedgerStateKey)
            {
                _ = JsonSerializer.Deserialize<ReimbursementLedger>(domainPayload, JsonOptions)
                    ?? throw new InvalidDataException("账套备份中的报销台账无效。");
            }
            else if (key == HistoryStateKey)
            {
                _ = JsonSerializer.Deserialize<HistoricalReimbursementIndex>(domainPayload, JsonOptions)
                    ?? throw new InvalidDataException("账套备份中的历史查重库无效。");
            }
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        };
        var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            .ToLocalTime();

    private static long GetFileSizeIfPresent(string path) =>
        File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void DeleteIfPresent(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
