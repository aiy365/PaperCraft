using PaperCraft.App;
using PaperCraft.App.Services.Intelligence;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.Views;

namespace PaperCraft.Tests.App;

public sealed class AiRoleMigrationTests
{
    [Fact]
    public void EnsureDefaultProfiles_SeparatesLegacyTextAndVisionRoles()
    {
        var settings = new ApplicationSettings
        {
            AiProviders =
            [
                ProviderProfiles.MiniMaxTokenPlanChina("minimax"),
                ProviderProfiles.QwenFlash("qwen"),
                ProviderProfiles.QwenOcr("qwen"),
            ],
            SelectedAiProviderId = "minimax-token-plan-cn",
            FallbackAiProviderId = "qwen-flash",
            VisionOcrAiProviderId = "qwen-ocr",
        };

        Assert.True(MainWindow.EnsureDefaultProfiles(settings));

        Assert.Equal("minimax-token-plan-cn", settings.TextOrganizerAiProviderId);
        Assert.Equal("qwen-flash", settings.SelectedAiProviderId);
        Assert.Null(settings.FallbackAiProviderId);
        Assert.Equal("qwen-ocr", settings.VisionOcrAiProviderId);
    }

    [Fact]
    public void EnsureDefaultProfiles_NewInstallCreatesTaskSpecificDefaults()
    {
        var settings = new ApplicationSettings();

        Assert.True(MainWindow.EnsureDefaultProfiles(settings));

        Assert.Equal("qwen-plus", settings.SelectedAiProviderId);
        Assert.Equal("qwen-flash", settings.FallbackAiProviderId);
        Assert.Equal("minimax-token-plan-cn", settings.TextOrganizerAiProviderId);
        Assert.Equal("qwen-ocr", settings.VisionOcrAiProviderId);
        Assert.True(settings.AiProviders.Single(profile => profile.Id == "qwen-plus").SupportsImageInput);
        Assert.False(settings.AiProviders.Single(profile => profile.Id == "minimax-token-plan-cn").SupportsImageInput);
    }

    [Fact]
    public void EnsureDefaultProfiles_UpgradesLegacyQwenBeforeAssigningImageRole()
    {
        var settings = new ApplicationSettings
        {
            AiProviders =
            [
                ProviderProfiles.MiniMaxTokenPlanChina("minimax"),
                new AiProviderProfile(
                    "qwen-flash",
                    "旧 Qwen Flash",
                    new Uri("https://dashscope.aliyuncs.com/compatible-mode/v1"),
                    "qwen3.7-flash",
                    AiProtocol.OpenAiChatCompletions,
                    "qwen"),
            ],
            SelectedAiProviderId = "minimax-token-plan-cn",
            FallbackAiProviderId = "qwen-flash",
        };

        Assert.True(MainWindow.EnsureDefaultProfiles(settings));

        Assert.Equal("minimax-token-plan-cn", settings.TextOrganizerAiProviderId);
        Assert.Equal("qwen-flash", settings.SelectedAiProviderId);
        var upgraded = settings.AiProviders.Single(profile => profile.Id == "qwen-flash");
        Assert.Equal("qwen3.6-flash", upgraded.Model);
        Assert.True(upgraded.SupportsImageInput);
    }

    [Fact]
    public void EnsureDefaultProfiles_DoesNotReuseOcrConnectionAsImageFallback()
    {
        var settings = new ApplicationSettings
        {
            AiProviders =
            [
                ProviderProfiles.QwenFlash("qwen"),
                ProviderProfiles.QwenOcr("qwen"),
            ],
            SelectedAiProviderId = "qwen-flash",
            FallbackAiProviderId = "qwen-ocr",
            TextOrganizerAiProviderId = "qwen-flash",
            VisionOcrAiProviderId = "qwen-ocr",
        };

        Assert.True(MainWindow.EnsureDefaultProfiles(settings));

        Assert.Null(settings.FallbackAiProviderId);
        Assert.Equal("qwen-ocr", settings.VisionOcrAiProviderId);
    }

    [Fact]
    public void AiRoleSummary_ShowsConcreteConnectionCapabilities()
    {
        var draft = AiProfileDraft.FromProfile(
            ProviderProfiles.QwenFlash("qwen"),
            apiKey: string.Empty,
            isDefault: true,
            isFallback: false,
            isVisionOcr: false);

        Assert.Contains("qwen3.6-flash", draft.RoleSummary, StringComparison.Ordinal);
        Assert.Contains("可读图", draft.RoleSummary, StringComparison.Ordinal);
        Assert.Contains("JSON Object", draft.RoleSummary, StringComparison.Ordinal);
    }
}
