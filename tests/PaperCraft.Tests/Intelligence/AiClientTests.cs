using System.Net;
using System.Net.Http;
using System.Text.Json;
using PaperCraft.App.Services.Intelligence;

namespace PaperCraft.Tests.Intelligence;

public sealed class AiClientTests
{
    [Fact]
    public async Task AnthropicMessages_InterleavesLabelsAndImages()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            var content = body.RootElement.GetProperty("messages")[0].GetProperty("content");
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("【第 1 页 · 槽位 1】", content[1].GetProperty("text").GetString());
            Assert.Equal("image", content[2].GetProperty("type").GetString());
            Assert.Equal("image/png", content[2].GetProperty("source").GetProperty("media_type").GetString());
            Assert.Equal("AQID", content[2].GetProperty("source").GetProperty("data").GetString());
            return FakeHttpMessageHandler.JsonResponse(
                """{"content":[{"type":"text","text":"{\"entries\":[]}"}]}""");
        });
        using var httpClient = new HttpClient(handler);

        var profile = new AiProviderProfile(
            "claude-vision",
            "Claude Vision",
            new Uri("https://api.anthropic.com/"),
            "claude-vision-model",
            AiProtocol.AnthropicMessages,
            "anthropic",
            SupportsImageInput: true);
        var result = await new AiClient(httpClient).SendPromptAsync(
            profile,
            "key",
            new AiPrompt(
                "读取图片",
                Images: [new AiImageInput([1, 2, 3], "【第 1 页 · 槽位 1】")],
                RequireJsonObject: true));

        Assert.Equal("{\"entries\":[]}", result.Text);
    }

    [Fact]
    public async Task MiniMaxTokenPlan_RejectsImageInputBeforeSendingRequest()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            throw new InvalidOperationException("HTTP request must not be sent."));
        using var httpClient = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AiClient(httpClient).SendPromptAsync(
                ProviderProfiles.MiniMaxTokenPlan("minimax"),
                "key",
                new AiPrompt(
                    "读取图片",
                    Images: [new AiImageInput([1, 2, 3], "【图片】")])));

        Assert.Contains("未声明支持图片输入", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnthropicMessages_WritesStrictJsonSchemaForDirectClaude()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            var format = body.RootElement
                .GetProperty("output_config")
                .GetProperty("format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
            return FakeHttpMessageHandler.JsonResponse(
                """{"content":[{"type":"text","text":"{\"entries\":[]}"}]}""");
        });
        using var httpClient = new HttpClient(handler);
        var profile = new AiProviderProfile(
            "claude",
            "Claude",
            new Uri("https://api.anthropic.com/"),
            "claude-model",
            AiProtocol.AnthropicMessages,
            "anthropic",
            SupportsImageInput: true,
            StructuredOutputMode: AiStructuredOutputMode.JsonSchema);

        await new AiClient(httpClient).SendPromptAsync(
            profile,
            "key",
            new AiPrompt(
                "输出报销明细",
                RequireJsonObject: true,
                JsonSchema: ReimbursementJsonSchema.Create()));
    }

    [Fact]
    public async Task OpenAiResponses_WritesStrictJsonSchemaFormat()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            var format = body.RootElement.GetProperty("text").GetProperty("format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.Equal("papercraft_reimbursement_entries", format.GetProperty("name").GetString());
            Assert.True(format.GetProperty("strict").GetBoolean());
            return FakeHttpMessageHandler.JsonResponse(
                """{"output_text":"{\"entries\":[]}"}""");
        });
        using var httpClient = new HttpClient(handler);
        var profile = new AiProviderProfile(
            "openai",
            "OpenAI",
            new Uri("https://api.openai.com/v1"),
            "vision-model",
            AiProtocol.OpenAiResponses,
            "openai",
            SupportsImageInput: true,
            StructuredOutputMode: AiStructuredOutputMode.JsonSchema);

        await new AiClient(httpClient).SendPromptAsync(
            profile,
            "key",
            new AiPrompt(
                "输出报销明细",
                RequireJsonObject: true,
                JsonSchema: ReimbursementJsonSchema.Create()));
    }

    [Fact]
    public async Task OpenAiChatCompletions_WritesVisionAndJsonObjectRequest()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(
                "json_object",
                body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
            var content = body.RootElement.GetProperty("messages")[1].GetProperty("content");
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("image_url", content[2].GetProperty("type").GetString());
            Assert.Equal(
                "data:image/jpeg;base64,AQID",
                content[2].GetProperty("image_url").GetProperty("url").GetString());
            return FakeHttpMessageHandler.JsonResponse(
                """{"choices":[{"message":{"content":"{\"entries\":[]}"}}]}""");
        });
        using var httpClient = new HttpClient(handler);
        var profile = ProviderProfiles.QwenFlash("qwen");

        await new AiClient(httpClient).SendPromptAsync(
            profile,
            "key",
            new AiPrompt(
                "读取图片",
                "只输出 JSON",
                Images: [new AiImageInput([1, 2, 3], "image/jpeg", "【图片 1】")],
                RequireJsonObject: true));
    }

    [Fact]
    public async Task AnthropicMessages_WritesCompatibleRequestAndSeparatesThinking()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(
                new Uri("https://api.minimax.io/anthropic/v1/messages"),
                request.RequestUri);
            Assert.Equal("plan-key", Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Equal("2023-06-01", Assert.Single(request.Headers.GetValues("anthropic-version")));

            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("MiniMax-M3", body.RootElement.GetProperty("model").GetString());
            Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal(
                "整理 OCR 文本",
                body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());

            return FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "id": "body-id",
                  "content": [
                    { "type": "thinking", "thinking": "internal plan" },
                    { "type": "text", "text": "最终文本" }
                  ],
                  "usage": { "input_tokens": 12, "output_tokens": 7 }
                }
                """,
                requestId: "header-id");
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.SendPromptAsync(
            ProviderProfiles.MiniMaxTokenPlan("minimax"),
            "plan-key",
            new AiPrompt("整理 OCR 文本"));

        Assert.Equal("最终文本", result.Text);
        Assert.Equal("internal plan", result.Thinking);
        Assert.Equal("header-id", result.RequestId);
        Assert.Equal(new TokenUsage(12, 7, 19), result.Tokens);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }

    [Fact]
    public async Task OpenAiChatCompletions_WritesBearerRequestAndParsesReasoning()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(
                new Uri("https://ark.cn-beijing.volces.com/api/v3/chat/completions"),
                request.RequestUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("ark-key", request.Headers.Authorization.Parameter);

            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            var messages = body.RootElement.GetProperty("messages");
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            Assert.False(body.RootElement.GetProperty("stream").GetBoolean());

            return FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "id": "chat-id",
                  "choices": [{
                    "message": {
                      "role": "assistant",
                      "reasoning_content": "分析过程",
                      "content": "自由提示词结果"
                    }
                  }],
                  "usage": {
                    "prompt_tokens": 9,
                    "completion_tokens": 5,
                    "total_tokens": 14
                  }
                }
                """);
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.SendPromptAsync(
            ProviderProfiles.VolcanoArk("ark", "ep-model"),
            "ark-key",
            new AiPrompt("任意提示", "只返回最终结果"));

        Assert.Equal("自由提示词结果", result.Text);
        Assert.Equal("分析过程", result.Thinking);
        Assert.Equal(new TokenUsage(9, 5, 14), result.Tokens);
    }

    [Fact]
    public async Task OpenAiResponses_UsesInputAndParsesOutputText()
    {
        var profile = new AiProviderProfile(
            "responses",
            "Responses",
            new Uri("https://api.openai.com/v1"),
            "model-r",
            AiProtocol.OpenAiResponses,
            "openai");
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(new Uri("https://api.openai.com/v1/responses"), request.RequestUri);
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("原始自由提示词", body.RootElement.GetProperty("input").GetString());
            Assert.Equal(32, body.RootElement.GetProperty("max_output_tokens").GetInt32());

            return FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "id": "response-id",
                  "output": [
                    {
                      "type": "reasoning",
                      "summary": [{ "type": "summary_text", "text": "简短推理摘要" }]
                    },
                    {
                      "type": "message",
                      "content": [{ "type": "output_text", "text": "最终响应" }]
                    }
                  ],
                  "usage": { "input_tokens": 6, "output_tokens": 4, "total_tokens": 10 }
                }
                """);
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.SendPromptAsync(
            profile,
            "responses-key",
            new AiPrompt("原始自由提示词", MaxOutputTokens: 32));

        Assert.Equal("最终响应", result.Text);
        Assert.Equal("简短推理摘要", result.Thinking);
        Assert.Equal("response-id", result.RequestId);
    }

    [Fact]
    public async Task LocalCompatibleEndpoint_AllowsEmptyApiKeyAndOmitsAuthorization()
    {
        var profile = new AiProviderProfile(
            "lan",
            "LAN model",
            new Uri("http://127.0.0.1:11434/v1"),
            "local-model",
            AiProtocol.OpenAiChatCompletions,
            string.Empty);
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-api-key"));
            return Task.FromResult(FakeHttpMessageHandler.JsonResponse(
                """{"choices":[{"message":{"content":"本地结果"}}]}"""));
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.SendPromptAsync(profile, string.Empty, new AiPrompt("本地提示"));

        Assert.Equal("本地结果", result.Text);
    }

    [Fact]
    public async Task AnthropicCompatibleEndpoint_AllowsEmptyApiKeyAndOmitsXApiKey()
    {
        var profile = new AiProviderProfile(
            "lan-anthropic",
            "LAN Anthropic model",
            new Uri("http://127.0.0.1:8080"),
            "local-model",
            AiProtocol.AnthropicMessages,
            string.Empty);
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-api-key"));
            Assert.Equal(
                new Uri("http://127.0.0.1:8080/v1/messages"),
                request.RequestUri);
            return Task.FromResult(FakeHttpMessageHandler.JsonResponse(
                """{"content":[{"type":"text","text":"无密钥结果"}]}"""));
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.SendPromptAsync(profile, string.Empty, new AiPrompt("本地提示"));

        Assert.Equal("无密钥结果", result.Text);
    }

    [Fact]
    public async Task TestConnection_ReturnsStatusLatencyRequestIdAndTokens()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "choices": [{ "message": { "content": "OK" } }],
                  "usage": { "prompt_tokens": 3, "completion_tokens": 1, "total_tokens": 4 }
                }
                """,
                requestId: "connection-request")));
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.TestConnectionAsync(
            ProviderProfiles.VolcanoArk("ark", "endpoint"),
            "api-key");

        Assert.True(result.IsSuccess);
        Assert.Equal(ConnectionStatus.Succeeded, result.Status);
        Assert.Equal(HttpStatusCode.OK, result.HttpStatusCode);
        Assert.True(result.Latency >= TimeSpan.Zero);
        Assert.Equal("connection-request", result.RequestId);
        Assert.Equal(new TokenUsage(3, 1, 4), result.Tokens);
    }

    [Fact]
    public async Task TestConnection_RedactsSecretFromProviderError()
    {
        const string apiKey = "test-api-key-never-log";
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeHttpMessageHandler.JsonResponse(
                "{\"error\":{\"message\":\"bad key " + apiKey + "\"}}",
                HttpStatusCode.Unauthorized,
                "failed-request")));
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);

        var result = await client.TestConnectionAsync(
            ProviderProfiles.VolcanoArk("ark", "endpoint"),
            apiKey);

        Assert.Equal(ConnectionStatus.Unauthorized, result.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, result.HttpStatusCode);
        Assert.Equal("failed-request", result.RequestId);
        Assert.DoesNotContain(apiKey, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendPrompt_HonorsCallerCancellation()
    {
        var handler = new FakeHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return FakeHttpMessageHandler.JsonResponse("{}");
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.SendPromptAsync(
                ProviderProfiles.VolcanoArk("ark", "endpoint"),
                "api-key",
                new AiPrompt("cancel"),
                cancellation.Token));
    }

    [Fact]
    public async Task SendPrompt_UsesProfileTimeout()
    {
        var handler = new FakeHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return FakeHttpMessageHandler.JsonResponse("{}");
        });
        using var httpClient = new HttpClient(handler);
        var client = new AiClient(httpClient);
        var profile = ProviderProfiles
            .VolcanoArk("ark", "endpoint")
            with
        {
            TimeoutSeconds = 1,
        };

        await Assert.ThrowsAsync<TimeoutException>(() =>
            client.SendPromptAsync(profile, "api-key", new AiPrompt("timeout")));
    }
}
