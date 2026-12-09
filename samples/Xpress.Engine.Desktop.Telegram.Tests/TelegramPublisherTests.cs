namespace Xpress.Engine.Desktop.Telegram.Tests;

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
        _client = new TelegramClient(new TelegramHostOptions { ApiBase = _telegram.BaseUri, Timeout = TimeSpan.FromSeconds(5) });
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _telegram.DisposeAsync();
    }

    private static LiveTarget Target(string state, int done, int total = 10, int failed = 0, int noRoom = 0, int id = 1) =>
        new(id, "Pendrive Juan", "memory", state, 100.0 * done / total, done, total, failed, noRoom,
            done * 1_000_000L, total * 1_000_000L, state == "copy" ? 5_000_000 : 0, state == "copy" ? 120 : null);

    private static LiveState State(params LiveTarget[] targets) => new(targets);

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
        Assert.Equal(chat, TelegramSettings.NormalizeChat(pasted));
}
