using System.Threading;
using System.Windows;
using PaperCraft.App.Services.Data;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.Views;

namespace PaperCraft.Tests.App;

public sealed class SettingsWindowTests
{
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
