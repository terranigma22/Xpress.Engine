using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xpress.Engine.Copy;
using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Host.Models;
using Xpress.Engine.Host.Services;
using Xpress.Engine.Host.Services.Live;
using Xpress.Engine.Host.Services.Telegram;

namespace Xpress.Engine.Host.Tests;

/// <summary>
/// Una Bot API de mentira en 127.0.0.1: anota cada llamada y contesta como Telegram. El token bueno
/// es <see cref="GoodToken"/>; se le puede pedir que la siguiente llamada falle.
/// </summary>
public sealed class FakeTelegram : IAsyncDisposable
{
    public const string GoodToken = "123456:AAH-bueno_de_prueba";

    public sealed record Call(string Method, JsonElement Body)
    {
        public string Text => Body.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        public bool Silent => Body.TryGetProperty("disable_notification", out var s) && s.GetBoolean();
    }

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<(int Status, string Body)> _failures = new();
    private long _nextId = 100;

    public ConcurrentQueue<Call> Calls { get; } = new();
    public Uri BaseUri { get; }

    private FakeTelegram(WebApplication app, Uri baseUri)
    {
        _app = app;
        BaseUri = baseUri;
    }

    public static async Task<FakeTelegram> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeTelegram? fake = null;
        app.MapPost("/{bot}/{method}", async (string bot, string method, HttpContext context) =>
        {
            var body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body);
            return fake!.Answer(bot, method, body);
        });
        await app.StartAsync();
        fake = new FakeTelegram(app, new Uri(app.Urls.First() + "/"));
        return fake;
    }

    /// <summary>La siguiente llamada (con token bueno) contesta esto.</summary>
    public void FailNext(int status, string description, int? retryAfter = null) =>
        _failures.Enqueue((status, JsonSerializer.Serialize(new
        {
            ok = false, error_code = status, description,
            parameters = retryAfter is { } r ? new { retry_after = r } : null,
        })));

    public void Clear() => Calls.Clear();

    private IResult Answer(string bot, string method, JsonElement body)
    {
        if (bot != "bot" + GoodToken)
            return Results.Json(new { ok = false, error_code = 401, description = "Unauthorized" }, statusCode: 401);
        Calls.Enqueue(new Call(method, body));
        if (_failures.TryDequeue(out var failure)) return Results.Content(failure.Body, "application/json", statusCode: failure.Status);
        return method switch
        {
            "getMe" => Results.Json(new { ok = true, result = new { id = 123456, is_bot = true, username = "prueba_bot" } }),
            "sendMessage" => Results.Json(new { ok = true, result = new { message_id = Interlocked.Increment(ref _nextId) } }),
            "editMessageText" => Results.Json(new { ok = true, result = new { message_id = body.GetProperty("message_id").GetInt64() } }),
            "deleteMessage" => Results.Json(new { ok = true, result = true }),
            _ => Results.Json(new { ok = false, error_code = 404, description = "Not Found" }, statusCode: 404),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>El host con Telegram disponible, hablando con la Bot API de mentira.</summary>
public sealed class TelegramHostFixture : HostFixture
{
    public FakeTelegram Telegram { get; private set; } = null!;

    public override async ValueTask InitializeAsync()
    {
        Telegram = await FakeTelegram.StartAsync();
        await base.InitializeAsync();
    }

    protected override void Configure(XpressEngineHostOptions o)
    {
        base.Configure(o);
        o.Telegram = new XpressTelegramOptions { ApiBase = Telegram.BaseUri, Timeout = TimeSpan.FromSeconds(5) };
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Telegram.DisposeAsync();
    }
}

[Collection("host")]
public sealed class TelegramTests(TelegramHostFixture host) : IClassFixture<TelegramHostFixture>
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

            var everything = await host.Http.GetStringAsync("/api/telegram", Ct) + await host.Http.GetStringAsync("/api/settings", Ct);
            Assert.DoesNotContain(FakeTelegram.GoodToken, everything, StringComparison.Ordinal);
            // settings.json sale en el .zip del registro: el token va aparte, solo para el usuario.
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
    public async Task A_copy_that_ends_between_two_rounds_gets_its_notice_without_paths()
    {
        var notifier = host.Services.GetRequiredService<TelegramNotifier>();
        var engine = host.Services.GetRequiredService<CopyEngine>();
        try
        {
            await SetOk(new { token = FakeTelegram.GoodToken, chat = "@micanal", enabled = true });
            // La primera vuelta toma nota de lo que ya había: eso no se anuncia.
            await notifier.TickAsync(Ct);
            host.Telegram.Clear();

            var source = Path.Combine(host.DataDir, "origen-tg", "Boda Ana y Luis");
            Directory.CreateDirectory(source);
            File.WriteAllBytes(Path.Combine(source, "secreto-1.jpg"), new byte[300_000]);
            File.WriteAllBytes(Path.Combine(source, "secreto-2.jpg"), new byte[200_000]);
            var root = Path.Combine(host.DataDir, "cliente-tg");
            Directory.CreateDirectory(root);
            var target = engine.AddTarget(root);
            await engine.Copy([source], [target]).Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            await notifier.TickAsync(Ct);
            var notice = Assert.Single(host.Telegram.Calls, c => c.Method == "sendMessage" && c.Text.Contains("cliente-tg", StringComparison.Ordinal));
            Assert.False(notice.Silent);
            Assert.Contains("terminó: 2 ficheros", notice.Text, StringComparison.Ordinal);

            // Otra vuelta sin cambios: nada más.
            var before = host.Telegram.Calls.Count;
            await notifier.TickAsync(Ct);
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
    public async Task A_wrong_channel_is_noted_in_the_log_once_and_nothing_else_breaks()
    {
        var notifier = host.Services.GetRequiredService<TelegramNotifier>();
        var feed = host.Services.GetRequiredService<EventFeed>();
        var engine = host.Services.GetRequiredService<CopyEngine>();
        try
        {
            await SetOk(new { token = FakeTelegram.GoodToken, chat = "@otrocanal", enabled = true });
            await notifier.TickAsync(Ct);

            var source = Path.Combine(host.DataDir, "origen-tg-mal");
            Directory.CreateDirectory(source);
            File.WriteAllBytes(Path.Combine(source, "a.bin"), new byte[1000]);
            var root = Path.Combine(host.DataDir, "cliente-tg-mal");
            Directory.CreateDirectory(root);
            var target = engine.AddTarget(root);
            await engine.Copy([source], [target]).Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            host.Telegram.FailNext(400, "Bad Request: chat not found");
            await notifier.TickAsync(Ct);
            Assert.Contains("No se encuentra el canal", notifier.Status().Error, StringComparison.Ordinal);
            var notes = feed.Since(0).Count(i => i.Text.Contains("No se encuentra el canal", StringComparison.Ordinal));
            Assert.Equal(1, notes);

            // Se arregla solo en la siguiente vuelta, y el registro lo dice.
            await notifier.TickAsync(Ct);
            Assert.Null(notifier.Status().Error);
            Assert.Contains(feed.Since(0), i => i.Text == "Telegram vuelve a publicar");
        }
        finally
        {
            await SetOk(new { token = "", chat = "" });
        }
    }
}

/// <summary>Qué decide publicar, con lo que vería la página en vivo hecho a mano.</summary>
public sealed class TelegramPublisherTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Chat = "@micanal";

    private FakeTelegram _telegram = null!;
    private TelegramClient _client = null!;
    private readonly Clock _clock = new();

    public async ValueTask InitializeAsync()
    {
        _telegram = await FakeTelegram.StartAsync();
        _client = new TelegramClient(new XpressTelegramOptions { ApiBase = _telegram.BaseUri, Timeout = TimeSpan.FromSeconds(5) });
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _telegram.DisposeAsync();
    }

    private static LiveTarget Target(string state, int done, int total = 10, int failed = 0, int noRoom = 0, int id = 1, CurrentFile? file = null) =>
        new(id, "Pendrive Juan", "memory", state, 100.0 * done / total, done, total, failed, noRoom,
            done * 1_000_000L, total * 1_000_000L, state == "copy" ? 5_000_000 : 0, state == "copy" ? 120 : null, file);

    private static LiveState State(params LiveTarget[] targets) => new(false, targets, DateTimeOffset.Now);

    private TelegramPublisher Publisher() => new(_client, _clock);

    [Fact]
    public async Task One_message_per_device_edited_while_it_copies_and_a_notice_that_sounds_when_it_ends()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);

        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        var first = Assert.Single(_telegram.Calls);
        Assert.Equal("sendMessage", first.Method);
        Assert.True(first.Silent);
        Assert.Contains("💾 Pendrive Juan", first.Text, StringComparison.Ordinal);
        Assert.Contains("Copiando · 20 %", first.Text, StringComparison.Ordinal);
        Assert.Contains("2 de 10 ficheros", first.Text, StringComparison.Ordinal);
        Assert.Contains("quedan ~2 min", first.Text, StringComparison.Ordinal);

        // Lo mismo: ninguna llamada. Cambia: se edita el mismo mensaje.
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Single(_telegram.Calls);
        _clock.Now = _clock.Now.AddMinutes(3);
        await publisher.PublishAsync(State(Target("copy", 7, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        var edit = _telegram.Calls.Last();
        Assert.Equal("editMessageText", edit.Method);
        Assert.Equal(101, edit.Body.GetProperty("message_id").GetInt64());
        Assert.Contains("7 de 10 ficheros", edit.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("con error", edit.Text, StringComparison.Ordinal);

        _clock.Now = _clock.Now.AddMinutes(3);
        _telegram.Clear();
        await publisher.PublishAsync(State(Target("errors", 9, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        var calls = _telegram.Calls.ToList();
        Assert.Equal(["deleteMessage", "sendMessage"], calls.Select(c => c.Method));
        Assert.Equal(101, calls[0].Body.GetProperty("message_id").GetInt64());
        Assert.False(calls[1].Silent);
        Assert.StartsWith("✅ Pendrive Juan terminó: 9 ficheros, ", calls[1].Text, StringComparison.Ordinal);
        Assert.EndsWith(".", calls[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("error", calls[1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" en ", calls[1].Text, StringComparison.Ordinal);

        // Acabado, no se repite; si vuelve a copiar, mensaje nuevo.
        await publisher.PublishAsync(State(Target("errors", 9, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal(2, _telegram.Calls.Count);
        await publisher.PublishAsync(State(Target("copy", 9, total: 20)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal("sendMessage", _telegram.Calls.Last().Method);
    }

    [Fact]
    public async Task What_had_already_ended_when_it_was_turned_on_is_not_announced()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(Target("done", 10), Target("done", 5, total: 5, id: 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10), Target("done", 5, total: 5, id: 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task What_was_already_finished_and_disconnected_is_not_announced_when_it_returns()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(Target("off", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task A_finished_device_that_disappears_and_returns_is_not_announced_again()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.Clear();

        // Se cae de la lista (desconectado) y vuelve igual: mismo final, sin otro aviso.
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task A_finished_device_that_disconnects_and_reconnects_is_not_announced_again()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.Clear();

        // Desconectado con todo entregado: ni «Desconectado» ni otro «terminó».
        await publisher.PublishAsync(State(Target("off", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task A_finished_device_with_failures_does_not_repeat_after_a_reconnect()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("errors", 9, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.Clear();

        // Se desconecta con trabajo pendiente y vuelve a terminar igual: no se repite el aviso.
        await publisher.PublishAsync(State(Target("off", 9, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("errors", 9, failed: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task A_new_copy_with_the_same_result_does_not_repeat_the_notice()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.Clear();

        // Vuelve a copiar lo mismo: habrá mensaje de progreso, pero no otro aviso igual.
        await publisher.PublishAsync(State(Target("copy", 3)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal(2, _telegram.Calls.Count);
        Assert.DoesNotContain(_telegram.Calls, c => c.Text.Contains("terminó", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_copy_with_different_numbers_gets_a_new_notice()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 10)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.Clear();

        await publisher.PublishAsync(State(Target("copy", 3, total: 12)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("done", 12, total: 12)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal(3, _telegram.Calls.Count);
        Assert.Contains("terminó", _telegram.Calls.Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_file_name_is_never_published()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 1, file: new CurrentFile("IMG_0001.jpg", 40))), FakeTelegram.GoodToken, Chat, 10, Ct);
        var sent = _telegram.Calls.Last();
        Assert.DoesNotContain("📄", sent.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("IMG_0001.jpg", sent.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Progress_never_shows_pause_disconnected_or_problems()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 2, failed: 1, noRoom: 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        var text = _telegram.Calls.Last().Text;
        Assert.DoesNotContain("pausa", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("desconectado", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("con error", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("no caben", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Paused_and_disconnected_devices_are_not_published()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("paused", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("off", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Empty(_telegram.Calls);
    }

    [Fact]
    public async Task When_Telegram_asks_to_wait_nothing_is_called_until_it_passes()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.FailNext(429, "Too Many Requests: retry after 30", retryAfter: 30);
        await publisher.PublishAsync(State(Target("copy", 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Single(_telegram.Calls);
        Assert.Contains("esperar 30 s", publisher.LastError, StringComparison.Ordinal);

        _clock.Now = _clock.Now.AddSeconds(29);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Single(_telegram.Calls);

        _clock.Now = _clock.Now.AddSeconds(2);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal(2, _telegram.Calls.Count);
        Assert.Null(publisher.LastError);
    }

    [Fact]
    public async Task Many_devices_at_once_respect_the_budget_and_the_ends_go_first()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        var copying = Enumerable.Range(1, 6).Select(i => Target("copy", 1, id: i)).ToArray();
        await publisher.PublishAsync(State(copying), FakeTelegram.GoodToken, Chat, 3, Ct);
        Assert.Equal(3, _telegram.Calls.Count);
        await publisher.PublishAsync(State(copying), FakeTelegram.GoodToken, Chat, 3, Ct);
        Assert.Equal(6, _telegram.Calls.Count);

        // Uno acaba y los demás avanzan: con 2 llamadas, primero el aviso del que acabó.
        _telegram.Clear();
        var next = Enumerable.Range(1, 6).Select(i => i == 4 ? Target("done", 10, id: 4) : Target("copy", 5, id: i)).ToArray();
        await publisher.PublishAsync(State(next), FakeTelegram.GoodToken, Chat, 2, Ct);
        Assert.Equal(["deleteMessage", "sendMessage"], _telegram.Calls.Select(c => c.Method));
        Assert.Contains("terminó", _telegram.Calls.Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task If_someone_deletes_the_message_from_the_channel_a_new_one_is_published()
    {
        var publisher = Publisher();
        await publisher.PublishAsync(State(), FakeTelegram.GoodToken, Chat, 10, Ct);
        await publisher.PublishAsync(State(Target("copy", 1)), FakeTelegram.GoodToken, Chat, 10, Ct);
        _telegram.FailNext(400, "Bad Request: message to edit not found");
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Null(publisher.LastError);
        await publisher.PublishAsync(State(Target("copy", 2)), FakeTelegram.GoodToken, Chat, 10, Ct);
        Assert.Equal(["sendMessage", "editMessageText", "sendMessage"], _telegram.Calls.Select(c => c.Method));
    }

    [Theory]
    [InlineData(30, "menos de 1 min")]
    [InlineData(61, "~2 min")]
    [InlineData(3_900, "~1 h 5 min")]
    public void The_time_left_reads_like_a_person_says_it(int seconds, string text) =>
        Assert.Equal(text, TelegramTexts.Eta(seconds));

    [Theory]
    [InlineData("@micanal", "@micanal")]
    [InlineData("t.me/micanal", "@micanal")]
    [InlineData("https://telegram.me/Mi_Canal", "@Mi_Canal")]
    [InlineData("-1001234567890", "-1001234567890")]
    [InlineData("", "")]
    [InlineData("mi canal", null)]
    [InlineData("@ab", null)]
    public void The_channel_is_understood_however_it_is_pasted(string pasted, string? chat) =>
        Assert.Equal(chat, Settings.NormalizeChat(pasted));
}
