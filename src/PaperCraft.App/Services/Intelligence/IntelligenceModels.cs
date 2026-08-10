using System.Net;

namespace PaperCraft.App.Services.Intelligence;

public enum AiProtocol
{
    AnthropicMessages,
    OpenAiChatCompletions,
    OpenAiResponses,
}

public enum AiStructuredOutputMode
{
    JsonObject,
    JsonSchema,
    PromptOnly,
}

public enum OcrProviderKind
{
    WindowsLocal,
    TencentGeneralAccurate,
    TencentGeneralInvoice,
}

public sealed record AiProviderProfile(
    string Id,
    string DisplayName,
    Uri BaseUri,
    string Model,
    AiProtocol Protocol,
    string CredentialName,
    int TimeoutSeconds = 90,
    double? Temperature = null,
    int MaxOutputTokens = 4096,
    string? DefaultPrompt = null,
    bool SupportsImageInput = false,
    AiStructuredOutputMode StructuredOutputMode = AiStructuredOutputMode.JsonObject);

public sealed record OcrProviderProfile(
    string Id,
    string DisplayName,
    OcrProviderKind Kind,
    string? CredentialName = null,
    string Region = "ap-guangzhou",
    string? LanguageTag = null,
    int TimeoutSeconds = 60);

public sealed record AiPrompt(
    string Text,
    string? SystemPrompt = null,
    int MaxOutputTokens = 4096,
    double? Temperature = null,
    IReadOnlyList<AiImageInput>? Images = null,
    bool RequireJsonObject = false,
    AiJsonSchema? JsonSchema = null);

public sealed record AiJsonSchema(
    string Name,
    IReadOnlyDictionary<string, object?> Schema);

public sealed record AiImageInput(
    byte[] Content,
    string MediaType,
    string Label)
{
    public AiImageInput(byte[] content, string label)
        : this(content, "image/png", label)
    {
    }
}

public sealed record TokenUsage(int InputTokens, int OutputTokens, int TotalTokens);

public sealed record AiResult(
    string Text,
    string? Thinking,
    string? RequestId,
    TokenUsage? Tokens,
    HttpStatusCode StatusCode,
    TimeSpan Latency);

public enum ConnectionStatus
{
    Succeeded,
    Unauthorized,
    RateLimited,
    TimedOut,
    Cancelled,
    Failed,
}

public sealed record ConnectionTestResult(
    ConnectionStatus Status,
    HttpStatusCode? HttpStatusCode,
    TimeSpan Latency,
    string? RequestId,
    TokenUsage? Tokens,
    string Message)
{
    public bool IsSuccess => Status == ConnectionStatus.Succeeded;
}

public sealed class TencentCredentials
{
    public TencentCredentials(string secretId, string secretKey, string? securityToken = null)
    {
        SecretId = string.IsNullOrWhiteSpace(secretId)
            ? throw new ArgumentException("Secret ID is required.", nameof(secretId))
            : secretId;
        SecretKey = string.IsNullOrWhiteSpace(secretKey)
            ? throw new ArgumentException("Secret key is required.", nameof(secretKey))
            : secretKey;
        SecurityToken = securityToken;
    }

    public string SecretId { get; }

    public string SecretKey { get; }

    public string? SecurityToken { get; }

    public override string ToString() => "TencentCredentials { SecretId = ***, SecretKey = ***, SecurityToken = *** }";
}

public sealed class OcrInput
{
    public OcrInput(int pageNumber, int slotNumber, byte[] content, string? fileName = null)
    {
        if (pageNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }

        if (slotNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(slotNumber));
        }

        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
        {
            throw new ArgumentException("OCR input cannot be empty.", nameof(content));
        }

        PageNumber = pageNumber;
        SlotNumber = slotNumber;
        Content = content;
        FileName = fileName;
    }

    public int PageNumber { get; }

    public int SlotNumber { get; }

    public byte[] Content { get; }

    public string? FileName { get; }
}

public sealed record OcrSegmentResult(
    int PageNumber,
    int SlotNumber,
    string Text,
    string? RequestId = null);

public sealed record OcrBatchResult(
    IReadOnlyList<OcrSegmentResult> Segments,
    string Text);

public interface IOcrRecognizer
{
    Task<OcrSegmentResult> RecognizeAsync(OcrInput input, CancellationToken cancellationToken = default);
}
