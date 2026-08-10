using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperCraft.App.Services.Intelligence;

namespace PaperCraft.App.Services.Settings;

public sealed class ApplicationSettings
{
    public List<AiProviderProfile> AiProviders { get; set; } = [];

    public List<OcrProviderProfile> OcrProviders { get; set; } = [];

    public string? SelectedAiProviderId { get; set; }

    public string? FallbackAiProviderId { get; set; }

    public string? TextOrganizerAiProviderId { get; set; }

    public string? VisionOcrAiProviderId { get; set; }

    public int ReimbursementAiRetryCount { get; set; } = 1;

    public string? SelectedOcrProviderId { get; set; }

    public string? LastPrinterName { get; set; }

    public string? LastReimbursementPrinterName { get; set; }

    public int LastGridRows { get; set; } = 2;

    public int LastGridColumns { get; set; } = 3;

    public double CustomPaperWidthMm { get; set; } = 210;

    public double CustomPaperHeightMm { get; set; } = 297;

    public string ReimbursementArchiveRoot { get; set; } =
        @"C:\证件\纸匠报销归档";

    public string ReimbursementUnit { get; set; } = "IT";

    public double ReimbursementFormWidthMm { get; set; } = 210;

    public double ReimbursementFormHeightMm { get; set; } = 110;

    public double ReimbursementFormOffsetXmm { get; set; }

    public double ReimbursementFormOffsetYmm { get; set; }

    public double ReimbursementFormScale { get; set; } = 1;

    public List<ReimbursementFormFieldOffsetSetting> ReimbursementFormFieldOffsets { get; set; } = [];

    public string? ReimbursementFormBlankBackgroundPath { get; set; }

    public int ReimbursementFormBlankBackgroundRotationDegrees { get; set; }

    public List<CalibrationImageCornerSetting> ReimbursementFormBlankBackgroundCorners { get; set; } = [];

    public string? ReimbursementFormPrintedCalibrationBackgroundPath { get; set; }

    public int ReimbursementFormPrintedCalibrationBackgroundRotationDegrees { get; set; }

    public List<CalibrationImageCornerSetting> ReimbursementFormPrintedCalibrationBackgroundCorners { get; set; } = [];

    public List<double> ReimbursementFormObservedVerticalGuidePositionsMm { get; set; } = [];

    public List<double> ReimbursementFormObservedHorizontalGuidePositionsMm { get; set; } = [];
}

public sealed class CalibrationImageCornerSetting
{
    public double X { get; set; }

    public double Y { get; set; }
}

public sealed class ReimbursementFormFieldOffsetSetting
{
    public string FieldKey { get; set; } = string.Empty;

    public double OffsetXmm { get; set; }

    public double OffsetYmm { get; set; }
}

public sealed class LocalSettingsStore
{
    private const int CurrentSchemaVersion = 1;
    private readonly string _path;
    private readonly ISecretProtector _secretProtector;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public LocalSettingsStore(string? path = null, ISecretProtector? secretProtector = null)
    {
        _path = path ?? GetDefaultPath();
        _secretProtector = secretProtector ?? new DpapiSecretProtector();
    }

    public string FilePath => _path;

    public static string GetDefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PaperCraft",
            "settings.json");

    public async Task<ApplicationSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (await ReadDocumentAsync(cancellationToken).ConfigureAwait(false)).Settings;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        ApplicationSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            document.Settings = settings;
            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task SetApiKeyAsync(
        string credentialName,
        string apiKey,
        CancellationToken cancellationToken = default) =>
        SetSecretAsync(GetApiKeyName(credentialName), apiKey, cancellationToken);

    public Task<string?> GetApiKeyAsync(
        string credentialName,
        CancellationToken cancellationToken = default) =>
        GetSecretAsync(GetApiKeyName(credentialName), cancellationToken);

    public Task DeleteApiKeyAsync(
        string credentialName,
        CancellationToken cancellationToken = default) =>
        DeleteSecretsAsync([GetApiKeyName(credentialName)], cancellationToken);

    public async Task SetTencentCredentialsAsync(
        string credentialName,
        TencentCredentials credentials,
        CancellationToken cancellationToken = default)
    {
        ValidateSecretName(credentialName);
        ArgumentNullException.ThrowIfNull(credentials);

        var protectedSecretId = _secretProtector.Protect(credentials.SecretId);
        var protectedSecretKey = _secretProtector.Protect(credentials.SecretKey);
        var protectedToken = string.IsNullOrWhiteSpace(credentials.SecurityToken)
            ? null
            : _secretProtector.Protect(credentials.SecurityToken);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            document.EncryptedSecrets[GetTencentSecretIdName(credentialName)] = protectedSecretId;
            document.EncryptedSecrets[GetTencentSecretKeyName(credentialName)] = protectedSecretKey;
            if (protectedToken is null)
            {
                document.EncryptedSecrets.Remove(GetTencentTokenName(credentialName));
            }
            else
            {
                document.EncryptedSecrets[GetTencentTokenName(credentialName)] = protectedToken;
            }

            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TencentCredentials?> GetTencentCredentialsAsync(
        string credentialName,
        CancellationToken cancellationToken = default)
    {
        ValidateSecretName(credentialName);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = (await ReadDocumentAsync(cancellationToken).ConfigureAwait(false)).EncryptedSecrets;
            if (!secrets.TryGetValue(GetTencentSecretIdName(credentialName), out var protectedSecretId) ||
                !secrets.TryGetValue(GetTencentSecretKeyName(credentialName), out var protectedSecretKey))
            {
                return null;
            }

            secrets.TryGetValue(GetTencentTokenName(credentialName), out var protectedToken);
            return new TencentCredentials(
                _secretProtector.Unprotect(protectedSecretId),
                _secretProtector.Unprotect(protectedSecretKey),
                protectedToken is null ? null : _secretProtector.Unprotect(protectedToken));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeleteTencentCredentialsAsync(
        string credentialName,
        CancellationToken cancellationToken = default)
    {
        ValidateSecretName(credentialName);
        return DeleteSecretsAsync(
            [
                GetTencentSecretIdName(credentialName),
                GetTencentSecretKeyName(credentialName),
                GetTencentTokenName(credentialName),
            ],
            cancellationToken);
    }

    public async Task SetSecretAsync(
        string name,
        string plaintext,
        CancellationToken cancellationToken = default)
    {
        ValidateSecretName(name);
        ArgumentNullException.ThrowIfNull(plaintext);
        var protectedValue = _secretProtector.Protect(plaintext);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            document.EncryptedSecrets[name] = protectedValue;
            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetSecretAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ValidateSecretName(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            return document.EncryptedSecrets.TryGetValue(name, out var protectedValue)
                ? _secretProtector.Unprotect(protectedValue)
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DeleteSecretsAsync(
        IEnumerable<string> names,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var validatedNames = names
            .Select(name =>
            {
                ValidateSecretName(name);
                return name;
            })
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = await ReadDocumentAsync(cancellationToken).ConfigureAwait(false);
            foreach (var name in validatedNames)
            {
                document.EncryptedSecrets.Remove(name);
            }

            await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SettingsDocument> ReadDocumentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return new SettingsDocument();
        }

        try
        {
            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var document = await JsonSerializer
                .DeserializeAsync<SettingsDocument>(stream, _jsonOptions, cancellationToken)
                .ConfigureAwait(false);
            if (document is null || document.SchemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException("PaperCraft settings use an unsupported schema version.");
            }

            document.Settings ??= new ApplicationSettings();
            document.EncryptedSecrets ??= new Dictionary<string, string>(StringComparer.Ordinal);
            return document;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("PaperCraft settings file is not valid JSON.", exception);
        }
    }

    private async Task WriteDocumentAsync(
        SettingsDocument document,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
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
                    .SerializeAsync(stream, document, _jsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string GetApiKeyName(string credentialName)
    {
        ValidateSecretName(credentialName);
        return $"ai:{credentialName}:api-key";
    }

    private static string GetTencentSecretIdName(string credentialName) =>
        $"ocr:{credentialName}:secret-id";

    private static string GetTencentSecretKeyName(string credentialName) =>
        $"ocr:{credentialName}:secret-key";

    private static string GetTencentTokenName(string credentialName) =>
        $"ocr:{credentialName}:security-token";

    private static void ValidateSecretName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Secret name is required.", nameof(name));
        }
    }

    private sealed class SettingsDocument
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        public ApplicationSettings Settings { get; set; } = new();

        public Dictionary<string, string> EncryptedSecrets { get; set; } =
            new(StringComparer.Ordinal);
    }
}
