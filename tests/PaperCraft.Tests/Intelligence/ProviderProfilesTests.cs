using PaperCraft.App.Services.Intelligence;

namespace PaperCraft.Tests.Intelligence;

public sealed class ProviderProfilesTests
{
    [Theory]
    [InlineData("https://api.minimax.io/anthropic")]
    [InlineData("https://api.minimaxi.com/anthropic")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3")]
    [InlineData("https://api.openai.com/v1")]
    public void RequiresApiKey_RecognizesKnownCloudServiceByActualAddress(string baseUrl)
    {
        var profile = CreateProfile("custom", baseUrl);

        Assert.True(ProviderProfiles.RequiresApiKey(profile));
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://192.168.1.20:8080/v1")]
    [InlineData("https://custom.example.test/v1")]
    public void RequiresApiKey_AllowsCompatibleEndpointWithoutMandatoryAuthentication(string baseUrl)
    {
        var profile = CreateProfile("volcano-ark", baseUrl);

        Assert.False(ProviderProfiles.RequiresApiKey(profile));
    }

    private static AiProviderProfile CreateProfile(string id, string baseUrl) =>
        new(
            id,
            "测试连接",
            new Uri(baseUrl, UriKind.Absolute),
            "test-model",
            AiProtocol.OpenAiChatCompletions,
            string.Empty);
}
