namespace PaperCraft.App.Services.Intelligence;

public static class ProviderProfiles
{
    public static bool RequiresApiKey(AiProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var host = profile.BaseUri.IdnHost.TrimEnd('.');
        return IsHost(host, "api.minimax.io") ||
               IsHost(host, "api.minimaxi.com") ||
               IsHost(host, "dashscope.aliyuncs.com") ||
               host.EndsWith(".maas.aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
               IsHost(host, "ark.cn-beijing.volces.com") ||
               IsHost(host, "api.openai.com");
    }

    private static bool IsHost(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    public static OcrProviderProfile WindowsLocalOcr(string? languageTag = null) =>
        new(
            "windows-local",
            "Windows 本地 OCR",
            OcrProviderKind.WindowsLocal,
            LanguageTag: languageTag);

    public static OcrProviderProfile TencentGeneralAccurateOcr(string credentialName) =>
        new(
            "tencent-general-accurate",
            "腾讯云通用印刷体识别（高精度版）",
            OcrProviderKind.TencentGeneralAccurate,
            credentialName);

    public static OcrProviderProfile TencentGeneralInvoiceOcr(string credentialName) =>
        new(
            "tencent-general-invoice",
            "腾讯云通用票据识别（高级版）",
            OcrProviderKind.TencentGeneralInvoice,
            credentialName);

    public static AiProviderProfile MiniMaxTokenPlan(
        string credentialName,
        string model = "MiniMax-M3") =>
        new(
            "minimax-token-plan",
            "MiniMax Token Plan",
            new Uri("https://api.minimax.io/anthropic", UriKind.Absolute),
            model,
            AiProtocol.AnthropicMessages,
            credentialName);

    public static AiProviderProfile MiniMaxTokenPlanChina(
        string credentialName,
        string model = "MiniMax-M3") =>
        new(
            "minimax-token-plan-cn",
            "MiniMax Token Plan（中国区）",
            new Uri("https://api.minimaxi.com/anthropic", UriKind.Absolute),
            model,
            AiProtocol.AnthropicMessages,
            credentialName);

    public static AiProviderProfile QwenFlash(
        string credentialName,
        string model = "qwen3.6-flash") =>
        new(
            "qwen-flash",
            "Qwen 3.6 Flash（视觉·经济）",
            new Uri("https://dashscope.aliyuncs.com/compatible-mode/v1", UriKind.Absolute),
            model,
            AiProtocol.OpenAiChatCompletions,
            credentialName,
            Temperature: 0,
            DefaultPrompt: null,
            SupportsImageInput: true,
            StructuredOutputMode: AiStructuredOutputMode.JsonObject);

    public static AiProviderProfile QwenPlus(
        string credentialName,
        string model = "qwen3.7-plus") =>
        new(
            "qwen-plus",
            "Qwen 3.7 Plus（视觉·高精度）",
            new Uri("https://dashscope.aliyuncs.com/compatible-mode/v1", UriKind.Absolute),
            model,
            AiProtocol.OpenAiChatCompletions,
            credentialName,
            Temperature: 0,
            DefaultPrompt: null,
            SupportsImageInput: true,
            StructuredOutputMode: AiStructuredOutputMode.JsonObject);

    public static AiProviderProfile QwenOcr(
        string credentialName,
        string model = "qwen3.5-ocr") =>
        new(
            "qwen-ocr",
            "Qwen 3.5 OCR（仅 OCR）",
            new Uri("https://dashscope.aliyuncs.com/compatible-mode/v1", UriKind.Absolute),
            model,
            AiProtocol.OpenAiChatCompletions,
            credentialName,
            Temperature: 0,
            MaxOutputTokens: 8192,
            SupportsImageInput: true,
            StructuredOutputMode: AiStructuredOutputMode.PromptOnly);

    public static AiProviderProfile VolcanoArk(
        string credentialName,
        string model,
        AiProtocol protocol = AiProtocol.OpenAiChatCompletions) =>
        new(
            "volcano-ark",
            "火山方舟",
            new Uri("https://ark.cn-beijing.volces.com/api/v3", UriKind.Absolute),
            model,
            protocol,
            credentialName);
}
