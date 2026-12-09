namespace Xpress.Engine.Desktop.Telegram.Tests;

public sealed class TelegramSettingsTests
{
    [Fact]
    public void Settings_survive_a_reload_and_the_token_stays_out_of_the_json()
    {
        var dir = Directory.CreateTempSubdirectory("xpress-telegram-settings-").FullName;
        try
        {
            var settings = TelegramSettings.Load(dir);
            Assert.Null(settings.Set(false, "https://t.me/canal", 30, "123:token", "bot_prueba"));
            Assert.False(settings.Enabled);

            var reloaded = TelegramSettings.Load(dir);
            var snapshot = reloaded.Snapshot();
            Assert.Equal("@canal", snapshot.Chat);
            Assert.Equal(30, snapshot.Interval);
            Assert.Equal("bot_prueba", snapshot.Bot);
            Assert.Equal("123:token", reloaded.Token());
            Assert.DoesNotContain("123:token", File.ReadAllText(Path.Combine(dir, "settings.json")), StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, "telegram-token")));

            // Encender pide bot y canal; quitar el token también apaga.
            Assert.Null(reloaded.Set(null, null, null, "", null));
            Assert.False(reloaded.Snapshot().Enabled);
            Assert.False(File.Exists(Path.Combine(dir, "telegram-token")));
            Assert.Contains("token del bot y el canal", reloaded.Set(true, null, null, null, null), StringComparison.Ordinal);

            // Con bot y canal, se enciende.
            Assert.Null(reloaded.Set(false, "@micanal", null, "123:token", "bot_prueba"));
            Assert.Null(reloaded.Set(true, null, null, null, null));
            Assert.True(reloaded.Snapshot().Enabled);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // En Windows un fichero puede seguir abierto: la carpeta temporal se queda.
            }
        }
    }

    [Fact]
    public void A_saved_interval_out_of_range_is_read_back_within_limits()
    {
        var dir = Directory.CreateTempSubdirectory("xpress-telegram-interval-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"interval":9999}""");
            Assert.Equal(TelegramSettings.IntervalMax, TelegramSettings.Load(dir).Snapshot().Interval);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // En Windows un fichero puede seguir abierto: la carpeta temporal se queda.
            }
        }
    }
}
