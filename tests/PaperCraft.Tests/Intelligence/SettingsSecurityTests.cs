using System.IO;
using PaperCraft.App.Services.Intelligence;
using PaperCraft.App.Services.Settings;

namespace PaperCraft.Tests.Intelligence;

public sealed class SettingsSecurityTests
{
    [Fact]
    public void DpapiCurrentUser_RoundTripsWithoutEmbeddingPlaintext()
    {
        const string secret = "test-sensitive-dpapi-value";
        var protector = new DpapiSecretProtector();

        var encrypted = protector.Protect(secret);
        var decrypted = protector.Unprotect(encrypted);

        Assert.StartsWith("dpapi:v1:", encrypted, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, encrypted, StringComparison.Ordinal);
        Assert.Equal(secret, decrypted);
    }

    [Fact]
    public async Task LocalSettingsStore_PersistsOnlyEncryptedCredentials()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        var store = new LocalSettingsStore(path);
        var settings = new ApplicationSettings
        {
            AiProviders = [ProviderProfiles.QwenFlash("qwen")],
            OcrProviders = [ProviderProfiles.TencentGeneralAccurateOcr("tencent")],
            SelectedAiProviderId = "qwen-flash",
            FallbackAiProviderId = "qwen-flash",
            TextOrganizerAiProviderId = "qwen-flash",
            VisionOcrAiProviderId = "qwen-ocr",
            ReimbursementAiRetryCount = 2,
            SelectedOcrProviderId = "tencent-general-accurate",
            LastPrinterName = "Brother DCP-L2550DW",
            LastGridRows = 4,
            LastGridColumns = 5,
            CustomPaperWidthMm = 180,
            CustomPaperHeightMm = 260,
        };
        await store.SaveAsync(settings);
        await store.SetApiKeyAsync("minimax", "test-plain-api-key");
        await store.SetTencentCredentialsAsync(
            "tencent",
            new TencentCredentials(
                "test-plain-secret-id",
                "plain-secret-key",
                "plain-security-token"));

        var fileText = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("test-plain-api-key", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain("test-plain-secret-id", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain("plain-secret-key", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain("plain-security-token", fileText, StringComparison.Ordinal);
        Assert.Contains("dpapi:v1:", fileText, StringComparison.Ordinal);

        var loadedSettings = await store.LoadAsync();
        var apiKey = await store.GetApiKeyAsync("minimax");
        var tencent = await store.GetTencentCredentialsAsync("tencent");

        Assert.Equal("qwen-flash", loadedSettings.SelectedAiProviderId);
        Assert.True(Assert.Single(loadedSettings.AiProviders).SupportsImageInput);
        Assert.Equal(
            AiStructuredOutputMode.JsonObject,
            Assert.Single(loadedSettings.AiProviders).StructuredOutputMode);
        Assert.Equal("qwen-flash", loadedSettings.FallbackAiProviderId);
        Assert.Equal("qwen-flash", loadedSettings.TextOrganizerAiProviderId);
        Assert.Equal("qwen-ocr", loadedSettings.VisionOcrAiProviderId);
        Assert.Equal(2, loadedSettings.ReimbursementAiRetryCount);
        Assert.Equal("Brother DCP-L2550DW", loadedSettings.LastPrinterName);
        Assert.Equal(4, loadedSettings.LastGridRows);
        Assert.Equal(5, loadedSettings.LastGridColumns);
        Assert.Equal(180, loadedSettings.CustomPaperWidthMm);
        Assert.Equal(260, loadedSettings.CustomPaperHeightMm);
        Assert.Equal("test-plain-api-key", apiKey);
        Assert.NotNull(tencent);
        Assert.Equal("test-plain-secret-id", tencent.SecretId);
        Assert.Equal("plain-secret-key", tencent.SecretKey);
        Assert.Equal("plain-security-token", tencent.SecurityToken);
        Assert.DoesNotContain("plain-secret-key", tencent.ToString(), StringComparison.Ordinal);

        loadedSettings.LastPrinterName = "HP CP2025dn";
        loadedSettings.LastGridRows = 2;
        loadedSettings.LastGridColumns = 6;
        loadedSettings.AiProviders[0] = loadedSettings.AiProviders[0] with
        {
            DefaultPrompt = "新的默认报销提示词",
        };
        await store.SaveAsync(loadedSettings);

        var updatedSettings = await store.LoadAsync();
        Assert.Equal(
            "新的默认报销提示词",
            updatedSettings.AiProviders[0].DefaultPrompt);
        Assert.Equal(
            "qwen3.6-flash",
            updatedSettings.AiProviders[0].Model);
        Assert.Equal("test-plain-api-key", await store.GetApiKeyAsync("minimax"));
        Assert.Equal(
            "plain-secret-key",
            (await store.GetTencentCredentialsAsync("tencent"))!.SecretKey);
    }

    [Fact]
    public async Task LocalSettingsStore_DeletesCredentialCiphertextWithRemovedProfiles()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        var store = new LocalSettingsStore(path);
        await store.SetApiKeyAsync("ai-to-remove", "api-secret");
        await store.SetTencentCredentialsAsync(
            "ocr-to-remove",
            new TencentCredentials("secret-id", "secret-key", "temporary-token"));

        await store.DeleteApiKeyAsync("ai-to-remove");
        await store.DeleteTencentCredentialsAsync("ocr-to-remove");

        Assert.Null(await store.GetApiKeyAsync("ai-to-remove"));
        Assert.Null(await store.GetTencentCredentialsAsync("ocr-to-remove"));
        var fileText = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("ai:ai-to-remove", fileText, StringComparison.Ordinal);
        Assert.DoesNotContain("ocr:ocr-to-remove", fileText, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticRedactor_RemovesHeadersJsonQueryAndKnownValues()
    {
        const string knownSecret = "standalone-secret";
        var diagnostic =
            """
            Authorization: Bearer bearer-secret
            {"api_key":"json-secret","SecretId":"test-secret-id","password":"pass-secret"}
            https://example.test/path?access_token=query-secret&mode=safe
            standalone-secret
            """;

        var redacted = DiagnosticRedactor.Redact(diagnostic, knownSecret);

        Assert.DoesNotContain("bearer-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("json-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("test-secret-id", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("pass-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("query-secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(knownSecret, redacted, StringComparison.Ordinal);
        Assert.Contains("***", redacted, StringComparison.Ordinal);

        var headers = DiagnosticRedactor.RedactHeaders(
            new Dictionary<string, IEnumerable<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Authorization"] = ["Bearer another-secret"],
                ["User-Agent"] = ["PaperCraft.Tests"],
            });
        Assert.Equal("***", headers["Authorization"]);
        Assert.Equal("PaperCraft.Tests", headers["User-Agent"]);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"PaperCraft.Intelligence.Tests.{Guid.NewGuid():N}");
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
