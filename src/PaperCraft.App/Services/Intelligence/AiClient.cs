using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaperCraft.App.Services.Intelligence;

public sealed class AiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;

    public AiClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<AiResult> SendPromptAsync(
        AiProviderProfile profile,
        string apiKey,
        AiPrompt prompt,
        CancellationToken cancellationToken = default)
    {
        Validate(profile, apiKey, prompt);
        cancellationToken.ThrowIfCancellationRequested();

        using var request = CreateRequest(profile, apiKey, prompt);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(profile.TimeoutSeconds));
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            var requestId = GetRequestId(response, body);

            if (!response.IsSuccessStatusCode)
            {
                throw new IntelligenceRequestException(
                    GetErrorMessage(body, response.StatusCode, apiKey),
                    response.StatusCode,
                    requestId,
                    stopwatch.Elapsed);
            }

            try
            {
                return ParseResponse(profile.Protocol, body, response.StatusCode, requestId, stopwatch.Elapsed);
            }
            catch (JsonException exception)
            {
                throw new IntelligenceRequestException(
                    "AI 服务返回了无法解析的 JSON。",
                    response.StatusCode,
                    requestId,
                    stopwatch.Elapsed,
                    exception);
            }
            catch (InvalidDataException exception)
            {
                throw new IntelligenceRequestException(
                    exception.Message,
                    response.StatusCode,
                    requestId,
                    stopwatch.Elapsed,
                    exception);
            }
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested &&
            timeout.IsCancellationRequested)
        {
            stopwatch.Stop();
            throw new TimeoutException(
                $"AI 请求在 {profile.TimeoutSeconds.ToString(CultureInfo.InvariantCulture)} 秒后超时。",
                exception);
        }
        catch (HttpRequestException exception)
        {
            stopwatch.Stop();
            throw new IntelligenceRequestException(
                DiagnosticRedactor.Redact(exception.Message, apiKey),
                exception.StatusCode,
                null,
                stopwatch.Elapsed,
                exception);
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        AiProviderProfile profile,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var result = await SendPromptAsync(
                    profile,
                    apiKey,
                    new AiPrompt("Reply with OK only.", MaxOutputTokens: 8),
                    cancellationToken)
                .ConfigureAwait(false);
            return new ConnectionTestResult(
                ConnectionStatus.Succeeded,
                result.StatusCode,
                result.Latency,
                result.RequestId,
                result.Tokens,
                "连接成功");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ConnectionTestResult(
                ConnectionStatus.Cancelled,
                null,
                stopwatch.Elapsed,
                null,
                null,
                "连接测试已取消");
        }
        catch (TimeoutException)
        {
            stopwatch.Stop();
            return new ConnectionTestResult(
                ConnectionStatus.TimedOut,
                null,
                stopwatch.Elapsed,
                null,
                null,
                "连接超时");
        }
        catch (IntelligenceRequestException exception)
        {
            stopwatch.Stop();
            var status = exception.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ConnectionStatus.Unauthorized,
                HttpStatusCode.TooManyRequests => ConnectionStatus.RateLimited,
                _ => ConnectionStatus.Failed,
            };
            return new ConnectionTestResult(
                status,
                exception.StatusCode,
                exception.Latency,
                exception.RequestId,
                null,
                DiagnosticRedactor.Redact(exception.Message, apiKey));
        }
    }

    private static HttpRequestMessage CreateRequest(
        AiProviderProfile profile,
        string apiKey,
        AiPrompt prompt)
    {
        var (endpoint, body) = profile.Protocol switch
        {
            AiProtocol.AnthropicMessages => (
                BuildEndpoint(profile.BaseUri, "v1/messages", "messages"),
                CreateAnthropicBody(profile, prompt)),
            AiProtocol.OpenAiChatCompletions => (
                BuildEndpoint(profile.BaseUri, "v1/chat/completions", "chat/completions"),
                CreateChatCompletionsBody(profile, prompt)),
            AiProtocol.OpenAiResponses => (
                BuildEndpoint(profile.BaseUri, "v1/responses", "responses"),
                CreateResponsesBody(profile, prompt)),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.Protocol, "Unsupported AI protocol."),
        };

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body, JsonOptions),
                Encoding.UTF8,
                "application/json"),
        };

        if (profile.Protocol == AiProtocol.AnthropicMessages)
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
            }

            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        }
        else if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        return request;
    }

    private static Dictionary<string, object?> CreateAnthropicBody(
        AiProviderProfile profile,
        AiPrompt prompt)
    {
        object content = prompt.Text;
        if (prompt.Images is { Count: > 0 })
        {
            var blocks = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["type"] = "text",
                    ["text"] = prompt.Text,
                },
            };
            foreach (var image in prompt.Images)
            {
                blocks.Add(new Dictionary<string, object?>
                {
                    ["type"] = "text",
                    ["text"] = image.Label,
                });
                blocks.Add(new Dictionary<string, object?>
                {
                    ["type"] = "image",
                    ["source"] = new Dictionary<string, object?>
                    {
                        ["type"] = "base64",
                        ["media_type"] = image.MediaType,
                        ["data"] = Convert.ToBase64String(image.Content),
                    },
                });
            }

            content = blocks;
        }

        var body = new Dictionary<string, object?>
        {
            ["model"] = profile.Model,
            ["max_tokens"] = prompt.MaxOutputTokens,
            ["stream"] = false,
            ["messages"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["content"] = content,
                },
            },
        };
        AddOptionalValues(body, prompt);
        if (prompt.RequireJsonObject &&
            profile.StructuredOutputMode == AiStructuredOutputMode.JsonSchema)
        {
            var schema = GetRequiredJsonSchema(prompt);
            body["output_config"] = new Dictionary<string, object?>
            {
                ["format"] = new Dictionary<string, object?>
                {
                    ["type"] = "json_schema",
                    ["schema"] = schema.Schema,
                },
            };
        }

        return body;
    }

    private static Dictionary<string, object?> CreateChatCompletionsBody(
        AiProviderProfile profile,
        AiPrompt prompt)
    {
        var messages = new List<Dictionary<string, object?>>();
        if (!string.IsNullOrWhiteSpace(prompt.SystemPrompt))
        {
            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "system",
                ["content"] = prompt.SystemPrompt,
            });
        }

        object userContent = prompt.Text;
        if (prompt.Images is { Count: > 0 })
        {
            var blocks = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["type"] = "text",
                    ["text"] = prompt.Text,
                },
            };
            foreach (var image in prompt.Images)
            {
                blocks.Add(new Dictionary<string, object?>
                {
                    ["type"] = "text",
                    ["text"] = image.Label,
                });
                blocks.Add(new Dictionary<string, object?>
                {
                    ["type"] = "image_url",
                    ["image_url"] = new Dictionary<string, object?>
                    {
                        ["url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Content)}",
                    },
                });
            }

            userContent = blocks;
        }

        messages.Add(new Dictionary<string, object?>
        {
            ["role"] = "user",
            ["content"] = userContent,
        });

        var body = new Dictionary<string, object?>
        {
            ["model"] = profile.Model,
            ["messages"] = messages,
            ["max_tokens"] = prompt.MaxOutputTokens,
            ["stream"] = false,
        };
        if (prompt.Temperature is not null)
        {
            body["temperature"] = prompt.Temperature;
        }

        if (prompt.RequireJsonObject &&
            profile.StructuredOutputMode != AiStructuredOutputMode.PromptOnly)
        {
            body["response_format"] = profile.StructuredOutputMode switch
            {
                AiStructuredOutputMode.JsonObject => new Dictionary<string, object?>
                {
                    ["type"] = "json_object",
                },
                AiStructuredOutputMode.JsonSchema => CreateChatJsonSchemaFormat(GetRequiredJsonSchema(prompt)),
                _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.StructuredOutputMode, null),
            };
        }

        return body;
    }

    private static Dictionary<string, object?> CreateResponsesBody(
        AiProviderProfile profile,
        AiPrompt prompt)
    {
        object input = prompt.Text;
        if (prompt.Images is { Count: > 0 })
        {
            var content = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["type"] = "input_text",
                    ["text"] = prompt.Text,
                },
            };
            foreach (var image in prompt.Images)
            {
                content.Add(new Dictionary<string, object?>
                {
                    ["type"] = "input_text",
                    ["text"] = image.Label,
                });
                content.Add(new Dictionary<string, object?>
                {
                    ["type"] = "input_image",
                    ["image_url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Content)}",
                });
            }

            input = new[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["content"] = content,
                },
            };
        }

        var body = new Dictionary<string, object?>
        {
            ["model"] = profile.Model,
            ["input"] = input,
            ["max_output_tokens"] = prompt.MaxOutputTokens,
            ["stream"] = false,
        };
        if (!string.IsNullOrWhiteSpace(prompt.SystemPrompt))
        {
            body["instructions"] = prompt.SystemPrompt;
        }

        if (prompt.Temperature is not null)
        {
            body["temperature"] = prompt.Temperature;
        }

        if (prompt.RequireJsonObject &&
            profile.StructuredOutputMode != AiStructuredOutputMode.PromptOnly)
        {
            body["text"] = new Dictionary<string, object?>
            {
                ["format"] = profile.StructuredOutputMode switch
                {
                    AiStructuredOutputMode.JsonObject => new Dictionary<string, object?>
                    {
                        ["type"] = "json_object",
                    },
                    AiStructuredOutputMode.JsonSchema => CreateResponsesJsonSchemaFormat(GetRequiredJsonSchema(prompt)),
                    _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.StructuredOutputMode, null),
                },
            };
        }

        return body;
    }

    private static Dictionary<string, object?> CreateChatJsonSchemaFormat(AiJsonSchema schema) =>
        new()
        {
            ["type"] = "json_schema",
            ["json_schema"] = new Dictionary<string, object?>
            {
                ["name"] = schema.Name,
                ["strict"] = true,
                ["schema"] = schema.Schema,
            },
        };

    private static Dictionary<string, object?> CreateResponsesJsonSchemaFormat(AiJsonSchema schema) =>
        new()
        {
            ["type"] = "json_schema",
            ["name"] = schema.Name,
            ["strict"] = true,
            ["schema"] = schema.Schema,
        };

    private static AiJsonSchema GetRequiredJsonSchema(AiPrompt prompt) =>
        prompt.JsonSchema ?? throw new ArgumentException(
            "The selected AI provider requires a JSON Schema for structured output.",
            nameof(prompt));

    private static void AddOptionalValues(
        Dictionary<string, object?> body,
        AiPrompt prompt)
    {
        if (!string.IsNullOrWhiteSpace(prompt.SystemPrompt))
        {
            body["system"] = prompt.SystemPrompt;
        }

        if (prompt.Temperature is not null)
        {
            body["temperature"] = prompt.Temperature;
        }
    }

    private static AiResult ParseResponse(
        AiProtocol protocol,
        string body,
        HttpStatusCode statusCode,
        string? requestId,
        TimeSpan latency)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        requestId ??= GetString(root, "id");

        var (text, thinking) = protocol switch
        {
            AiProtocol.AnthropicMessages => ParseAnthropicContent(root),
            AiProtocol.OpenAiChatCompletions => ParseChatContent(root),
            AiProtocol.OpenAiResponses => ParseResponsesContent(root),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, "Unsupported AI protocol."),
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("AI 服务成功响应中没有最终文本。");
        }

        return new AiResult(
            text.Trim(),
            string.IsNullOrWhiteSpace(thinking) ? null : thinking.Trim(),
            requestId,
            ParseTokenUsage(root),
            statusCode,
            latency);
    }

    private static (string Text, string? Thinking) ParseAnthropicContent(JsonElement root)
    {
        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return (string.Empty, null);
        }

        var text = new List<string>();
        var thinking = new List<string>();
        foreach (var block in content.EnumerateArray())
        {
            var type = GetString(block, "type");
            if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
            {
                AddIfPresent(text, GetString(block, "text"));
            }
            else if (string.Equals(type, "thinking", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(type, "reasoning", StringComparison.OrdinalIgnoreCase))
            {
                AddIfPresent(thinking, GetString(block, "thinking") ?? GetString(block, "text"));
            }
        }

        return (string.Join(Environment.NewLine, text), JoinOrNull(thinking));
    }

    private static (string Text, string? Thinking) ParseChatContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0 ||
            !choices[0].TryGetProperty("message", out var message))
        {
            return (string.Empty, null);
        }

        var text = ReadTextValue(message, "content");
        var thinking = ReadTextValue(message, "reasoning_content") ??
                       ReadTextValue(message, "reasoning") ??
                       ReadTextValue(message, "thinking");

        if (string.IsNullOrWhiteSpace(thinking) &&
            message.TryGetProperty("reasoning_details", out var details) &&
            details.ValueKind == JsonValueKind.Array)
        {
            thinking = string.Join(
                Environment.NewLine,
                details.EnumerateArray()
                    .Select(static item => ReadTextValue(item, "text") ?? ReadTextValue(item, "content"))
                    .Where(static item => !string.IsNullOrWhiteSpace(item)));
        }

        return (text ?? string.Empty, thinking);
    }

    private static (string Text, string? Thinking) ParseResponsesContent(JsonElement root)
    {
        var finalText = new List<string>();
        var thinking = new List<string>();
        AddIfPresent(finalText, GetString(root, "output_text"));

        if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                var itemType = GetString(item, "type");
                if (string.Equals(itemType, "reasoning", StringComparison.OrdinalIgnoreCase))
                {
                    AddReasoningSummary(item, thinking);
                }

                if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var block in content.EnumerateArray())
                {
                    var blockType = GetString(block, "type");
                    if (string.Equals(blockType, "output_text", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(blockType, "text", StringComparison.OrdinalIgnoreCase))
                    {
                        AddIfPresent(finalText, GetString(block, "text"));
                    }
                    else if (string.Equals(blockType, "reasoning_text", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(blockType, "thinking", StringComparison.OrdinalIgnoreCase))
                    {
                        AddIfPresent(thinking, GetString(block, "text") ?? GetString(block, "thinking"));
                    }
                }
            }
        }

        return (string.Join(Environment.NewLine, finalText.Distinct(StringComparer.Ordinal)), JoinOrNull(thinking));
    }

    private static void AddReasoningSummary(JsonElement item, List<string> thinking)
    {
        if (!item.TryGetProperty("summary", out var summary))
        {
            return;
        }

        if (summary.ValueKind == JsonValueKind.String)
        {
            AddIfPresent(thinking, summary.GetString());
            return;
        }

        if (summary.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in summary.EnumerateArray())
            {
                AddIfPresent(thinking, ReadTextValue(entry, "text") ?? ReadTextValue(entry, "content"));
            }
        }
    }

    private static TokenUsage? ParseTokenUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var input = GetInt32(usage, "input_tokens") ?? GetInt32(usage, "prompt_tokens") ?? 0;
        var output = GetInt32(usage, "output_tokens") ?? GetInt32(usage, "completion_tokens") ?? 0;
        var total = GetInt32(usage, "total_tokens") ?? input + output;
        return new TokenUsage(input, output, total);
    }

    private static string? GetRequestId(HttpResponseMessage response, string body)
    {
        foreach (var headerName in new[] { "x-request-id", "request-id", "x-trace-id" })
        {
            if (response.Headers.TryGetValues(headerName, out var values))
            {
                var value = values.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return GetString(document.RootElement, "id") ??
                   GetString(document.RootElement, "request_id");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string GetErrorMessage(string body, HttpStatusCode statusCode, string apiKey)
    {
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                message = error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : GetString(error, "message") ?? GetString(error, "code");
            }

            message ??= GetString(root, "message");
            if (message is null &&
                root.TryGetProperty("base_resp", out var baseResponse))
            {
                message = GetString(baseResponse, "status_msg");
            }
        }
        catch (JsonException)
        {
            // The status code remains useful even when a provider returns HTML.
        }

        message = string.IsNullOrWhiteSpace(message)
            ? $"AI 服务返回 HTTP {(int)statusCode} ({statusCode})。"
            : message;
        return DiagnosticRedactor.Redact(message, apiKey);
    }

    private static Uri BuildEndpoint(Uri baseUri, string versionedPath, string leafPath)
    {
        var absolute = baseUri.AbsoluteUri.TrimEnd('/');
        var currentPath = baseUri.AbsolutePath.TrimEnd('/');
        if (currentPath.EndsWith($"/{leafPath}", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(absolute, UriKind.Absolute);
        }

        var lastSegment = currentPath[(currentPath.LastIndexOf('/') + 1)..];
        if (string.Equals(lastSegment, "v1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lastSegment, "v3", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri($"{absolute}/{leafPath}", UriKind.Absolute);
        }

        return new Uri($"{absolute}/{versionedPath}", UriKind.Absolute);
    }

    private static string? ReadTextValue(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return string.Join(
            Environment.NewLine,
            value.EnumerateArray()
                .Select(static item => item.ValueKind == JsonValueKind.String
                    ? item.GetString()
                    : GetString(item, "text"))
                .Where(static item => !string.IsNullOrWhiteSpace(item)));
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var result)
            ? result
            : null;

    private static void AddIfPresent(List<string> target, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target.Add(value);
        }
    }

    private static string? JoinOrNull(List<string> values) =>
        values.Count == 0 ? null : string.Join(Environment.NewLine, values);

    private static void Validate(AiProviderProfile profile, string apiKey, AiPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(prompt);

        if (!profile.BaseUri.IsAbsoluteUri ||
            (profile.BaseUri.Scheme != Uri.UriSchemeHttps &&
             profile.BaseUri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException("AI provider BaseUri must be an absolute HTTP(S) URI.", nameof(profile));
        }

        if (string.IsNullOrWhiteSpace(profile.Model))
        {
            throw new ArgumentException("AI model is required.", nameof(profile));
        }

        if (profile.TimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), "TimeoutSeconds must be positive.");
        }

        if (string.IsNullOrWhiteSpace(prompt.Text))
        {
            throw new ArgumentException("Prompt text is required.", nameof(prompt));
        }

        if (prompt.MaxOutputTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(prompt), "MaxOutputTokens must be positive.");
        }

        if (prompt.Images is not null)
        {
            if (prompt.Images.Count > 0 && !profile.SupportsImageInput)
            {
                throw new InvalidOperationException(
                    $"AI 配置“{profile.DisplayName}”未声明支持图片输入。请在设置中核对模型能力并运行 AI 读图测试。");
            }

            foreach (var image in prompt.Images)
            {
                ArgumentNullException.ThrowIfNull(image);
                if (image.Content.Length == 0)
                {
                    throw new ArgumentException("AI image content cannot be empty.", nameof(prompt));
                }

                if (!image.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("AI image media type must start with image/.", nameof(prompt));
                }

                if (string.IsNullOrWhiteSpace(image.Label))
                {
                    throw new ArgumentException("AI image label is required.", nameof(prompt));
                }
            }
        }

        if (prompt.RequireJsonObject &&
            profile.StructuredOutputMode == AiStructuredOutputMode.JsonSchema &&
            prompt.JsonSchema is null)
        {
            throw new ArgumentException(
                "A JSON Schema is required by the selected AI provider configuration.",
                nameof(prompt));
        }
    }
}

public sealed class IntelligenceRequestException : Exception
{
    public IntelligenceRequestException(
        string message,
        HttpStatusCode? statusCode,
        string? requestId,
        TimeSpan latency,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        RequestId = requestId;
        Latency = latency;
    }

    public HttpStatusCode? StatusCode { get; }

    public string? RequestId { get; }

    public TimeSpan Latency { get; }
}
