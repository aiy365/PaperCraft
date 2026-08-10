using System.Collections.ObjectModel;
using System.Reflection;
using System.Threading;
using System.Windows;
using PaperCraft.App.Services.Data;
using PaperCraft.App.Services.Intelligence;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.Views;

namespace PaperCraft.Tests.App;

public sealed class SettingsWindowTests
{
    [Fact]
    public void AiConfigurationHelp_OmitsSecretsPromptAndUrlCredentials()
    {
        Exception? failure = null;
        using var completed = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                "PaperCraft.Settings.Help.Tests",
                Guid.NewGuid().ToString("N"));
            try
            {
                var window = new SettingsWindow(
                    new LocalSettingsStore(Path.Combine(root, "settings.json")),
                    new AccountSetStore(
                        Path.Combine(root, "data", "account-set.db"),
                        Path.Combine(root, "backups")));
                var profilesField = typeof(SettingsWindow).GetField(
                    "_aiProfiles",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var profiles = Assert.IsType<ObservableCollection<AiProfileDraft>>(
                    profilesField?.GetValue(window));
                profiles.Add(AiProfileDraft.FromProfile(
                    new AiProviderProfile(
                        "test",
                        "测试连接",
                        new Uri("https://name:password@example.com/v1?token=query-secret"),
                        "vision-model",
                        AiProtocol.OpenAiChatCompletions,
                        "test",
                        DefaultPrompt: "private prompt body"),
                    "test-secret-value",
                    isDefault: true,
                    isFallback: false,
                    isVisionOcr: false));

                var buildMethod = typeof(SettingsWindow).GetMethod(
                    "BuildRedactedAiConfigurationHelp",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var report = Assert.IsType<string>(buildMethod?.Invoke(window, null));

                Assert.Contains("https://example.com/v1", report, StringComparison.Ordinal);
                Assert.Contains("Key=已填写（值已省略）", report, StringComparison.Ordinal);
                Assert.DoesNotContain("test-secret-value", report, StringComparison.Ordinal);
                Assert.DoesNotContain("private prompt body", report, StringComparison.Ordinal);
                Assert.DoesNotContain("password", report, StringComparison.Ordinal);
                Assert.DoesNotContain("query-secret", report, StringComparison.Ordinal);
                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }

                completed.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(completed.Wait(TimeSpan.FromSeconds(10)), "Settings help did not finish.");
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void AccountSetNavigationAndSettingsContent_CanMeasureTogether()
    {
        Exception? failure = null;
        using var completed = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                "PaperCraft.Settings.Tests",
                Guid.NewGuid().ToString("N"));
            try
            {
                var settingsStore = new LocalSettingsStore(Path.Combine(root, "settings.json"));
                var accountSetStore = new AccountSetStore(
                    Path.Combine(root, "data", "account-set.db"),
                    Path.Combine(root, "backups"));
                var window = new SettingsWindow(settingsStore, accountSetStore);

                Assert.NotNull(window.FindName("AccountSetDatabasePathText"));
                Assert.NotNull(window.FindName("WorkspaceStateText"));
                Assert.NotNull(window.FindName("AiProfilesList"));
                Assert.NotNull(window.FindName("OcrProfilesList"));
                Assert.NotNull(window.FindName("CopyAiConfigurationHelpButton"));
                Assert.NotNull(window.FindName("OpenAiConfigurationGuideButton"));

                window.Measure(new Size(1120, 780));
                window.Arrange(new Rect(0, 0, 1120, 780));
                window.UpdateLayout();
                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }

                completed.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(completed.Wait(TimeSpan.FromSeconds(10)), "Settings window did not finish layout.");
        thread.Join();
        Assert.Null(failure);
    }
}
