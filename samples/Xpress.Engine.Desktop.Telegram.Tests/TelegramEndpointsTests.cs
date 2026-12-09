using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Xpress.Engine.Desktop.Telegram.Tests;

public sealed class TelegramEndpointsTests(TelegramHostFixture host) : IClassFixture<TelegramHostFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> Set(object change) => await host.Http.PostAsJsonAsync("/api/telegram", change, Ct);

    private async Task<JsonElement> SetOk(object change)
    {
        var response = await Set(change);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString()!;
    }

    [Fact]
    public async Task It_is_off_by_default_and_the_token_never_comes_back_nor_goes_to_the_settings_file()
    {
        try
        {
            var status = await host.Http.GetFromJsonAsync<JsonElement>("/api/telegram", Ct);
            Assert.True(status.GetProperty("available").GetBoolean());
            Assert.False(status.GetProperty("enabled").GetBoolean());
            Assert.False(status.GetProperty("hasToken").GetBoolean());
            Assert.Equal(15, status.GetProperty("interval").GetInt32());

            // Un token malo no se guarda, y el error se entiende.
            Assert.Contains("token no es válido", await ErrorOf(await Set(new { token = "999:malo" })), StringComparison.Ordinal);
            Assert.False((await host.Http.GetFromJsonAsync<JsonElement>("/api/telegram", Ct)).GetProperty("hasToken").GetBoolean());

            var saved = await SetOk(new { token = "  " + FakeTelegram.GoodToken + " " });
            Assert.True(saved.GetProperty("hasToken").GetBoolean());
            Assert.Equal("prueba_bot", saved.GetProperty("bot").GetString());

            var everything = await host.Http.GetStringAsync("/api/telegram", Ct);
            Assert.DoesNotContain(FakeTelegram.GoodToken, everything, StringComparison.Ordinal);
            // settings.json no lleva el token: va aparte, solo para el usuario.
            Assert.DoesNotContain(FakeTelegram.GoodToken, await File.ReadAllTextAsync(Path.Combine(host.DataDir, "settings.json"), Ct), StringComparison.Ordinal);
            var secret = Path.Combine(host.DataDir, "telegram-token");
            Assert.Equal(FakeTelegram.GoodToken, await File.ReadAllTextAsync(secret, Ct));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(secret));

            // Quitarlo lo borra y apaga.
            var cleared = await SetOk(new { token = "" });
            Assert.False(cleared.GetProperty("hasToken").GetBoolean());
            Assert.False(File.Exists(secret));
        }
        finally
        {
            await SetOk(new { token = "", chat = "" });
        }
    }

    [Fact]
    public async Task Turning_it_on_needs_bot_and_channel_and_the_channel_is_written_as_people_paste_it()
    {
        try
        {
            Assert.Contains("token del bot y el canal", await ErrorOf(await Set(new { enabled = true })), StringComparison.Ordinal);
            Assert.Contains("@nombre", await ErrorOf(await Set(new { chat = "mi canal!" })), StringComparison.Ordinal);
            Assert.Contains("entre 5 y 300", await ErrorOf(await Set(new { interval = 1 })), StringComparison.Ordinal);

            Assert.Equal("@micanal", (await SetOk(new { chat = "https://t.me/micanal" })).GetProperty("chat").GetString());
            Assert.Equal("@micanal", (await SetOk(new { chat = "micanal" })).GetProperty("chat").GetString());
            Assert.Equal("-1001234567890", (await SetOk(new { chat = "-1001234567890" })).GetProperty("chat").GetString());
            Assert.Contains("token del bot y el canal", await ErrorOf(await Set(new { enabled = true })), StringComparison.Ordinal);

            var on = await SetOk(new { token = FakeTelegram.GoodToken, chat = "@micanal", enabled = true, interval = 30 });
            Assert.True(on.GetProperty("enabled").GetBoolean());
            Assert.Equal(30, on.GetProperty("interval").GetInt32());
        }
        finally
        {
            await SetOk(new { token = "", chat = "", interval = 15 });
        }
    }

    [Fact]
    public async Task Probar_sends_a_message_to_the_channel_and_explains_when_the_bot_is_not_admin()
    {
        try
        {
            Assert.Contains("Primero", await ErrorOf(await host.Http.PostAsync("/api/telegram/test", null, Ct)), StringComparison.Ordinal);
            await SetOk(new { token = FakeTelegram.GoodToken, chat = "@micanal" });
            host.Telegram.Clear();

            var ok = await host.Http.PostAsync("/api/telegram/test", null, Ct);
            Assert.True(ok.IsSuccessStatusCode);
            var call = Assert.Single(host.Telegram.Calls);
            Assert.Equal("sendMessage", call.Method);
            Assert.Equal("@micanal", call.Body.GetProperty("chat_id").GetString());
            Assert.Contains("conectado", call.Text, StringComparison.Ordinal);

            host.Telegram.FailNext(403, "Forbidden: bot is not a member of the channel chat");
            Assert.Contains("hazlo administrador", await ErrorOf(await host.Http.PostAsync("/api/telegram/test", null, Ct)), StringComparison.Ordinal);
        }
        finally
        {
            await SetOk(new { token = "", chat = "" });
        }
    }

    [Fact]
    public async Task A_copy_gets_a_progress_message_and_a_notice_without_paths_or_file_names()
    {
        try
        {
            await SetOk(new { token = FakeTelegram.GoodToken, chat = "@micanal", enabled = true });
            // La primera vuelta toma nota de lo que ya había: eso no se anuncia.
            await host.Service.TickAsync(Ct);
            host.Telegram.Clear();

            host.Engine.Set(new EngineTarget(1, "cliente-tg", "copy", 20, 2, 10,
                BytesDone: 2_000_000, BytesTotal: 10_000_000, CurrentSpeed: 5_000_000, EtaSeconds: 120,
                Kind: "memory", CurrentFile: "Boda Ana y Luis/secreto-1.jpg"));
            await host.Service.TickAsync(Ct);
            var progress = Assert.Single(host.Telegram.Calls);
            Assert.Equal("sendMessage", progress.Method);
            Assert.True(progress.Silent);
            Assert.Contains("💾 cliente-tg", progress.Text, StringComparison.Ordinal);
            Assert.Contains("Copiando · 20 %", progress.Text, StringComparison.Ordinal);

            host.Engine.Set(new EngineTarget(1, "cliente-tg", "done", 100, 10, 10,
                BytesDone: 10_000_000, BytesTotal: 10_000_000, Kind: "memory",
                CurrentFile: "Boda Ana y Luis/secreto-1.jpg"));
            await host.Service.TickAsync(Ct);
            var calls = host.Telegram.Calls.ToList();
            Assert.Equal(["sendMessage", "deleteMessage", "sendMessage"], calls.Select(c => c.Method));
            Assert.False(calls[2].Silent);
            Assert.Contains("terminó: 10 ficheros", calls[2].Text, StringComparison.Ordinal);

            // Otra vuelta sin cambios: nada más.
            var before = host.Telegram.Calls.Count;
            await host.Service.TickAsync(Ct);
            Assert.Equal(before, host.Telegram.Calls.Count);

            foreach (var call in host.Telegram.Calls)
            {
                Assert.DoesNotContain(host.DataDir, call.Text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secreto", call.Text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Boda", call.Text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            await SetOk(new { token = "", chat = "" });
        }
    }

    [Fact]
    public async Task A_wrong_channel_shows_the_error_and_recovers_on_the_next_round()
    {
        try
        {
            await SetOk(new { token = FakeTelegram.GoodToken, chat = "@otrocanal", enabled = true });
            host.Engine.Set(new EngineTarget(1, "cliente-tg", "copy", 10, 1, 10,
                BytesDone: 1_000_000, BytesTotal: 10_000_000, Kind: "memory"));

            host.Telegram.FailNext(400, "Bad Request: chat not found");
            await host.Service.TickAsync(Ct);
            Assert.Contains("No se encuentra el canal", host.Service.Status().Error, StringComparison.Ordinal);

            // Se arregla solo en la siguiente vuelta.
            await host.Service.TickAsync(Ct);
            Assert.Null(host.Service.Status().Error);
        }
        finally
        {
            await SetOk(new { token = "", chat = "" });
        }
    }
}
