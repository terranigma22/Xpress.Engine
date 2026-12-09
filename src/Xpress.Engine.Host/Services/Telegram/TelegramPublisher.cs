using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>
/// Decide qué se publica en el canal a partir de lo que ve la página en vivo: un mensaje por
/// dispositivo que se edita mientras copia (las ediciones no suenan) y, al acabar, el mensaje cerrado
/// más un aviso nuevo, que sí suena. Lo llama un solo bucle (<see cref="TelegramNotifier"/>), nunca a la vez.
/// </summary>
internal sealed class TelegramPublisher(TelegramClient client, TimeProvider time)
{
    private sealed class Post(long messageId, string text, DateTimeOffset started)
    {
        public long MessageId { get; set; } = messageId;
        public string Text { get; set; } = text;
        public DateTimeOffset Started { get; } = started;
        public DateTimeOffset LastCall { get; set; } = started;
        public bool Closed { get; set; }

        /// <summary>Cómo acabó (totales): si cambia estando cerrado, hubo otra copia que acabó entre dos vueltas.</summary>
        public string? Signature { get; set; }
    }

    private static string SignatureOf(LiveTarget t) => $"{t.State}:{t.FilesTotal}:{t.FilesDone}:{t.BytesDone}:{t.FilesFailed}:{t.FilesNoRoom}";

    private readonly Dictionary<int, Post> _posts = [];
    private string? _chat;
    private bool _baseline;
    private DateTimeOffset _quietUntil;

    /// <summary>El último error de Telegram, o null si la última llamada fue bien.</summary>
    public string? LastError { get; private set; }

    /// <summary>Cuándo se publicó o editó algo por última vez.</summary>
    public DateTimeOffset? LastSent { get; private set; }

    /// <summary>Se olvidan los mensajes: lo siguiente que copie tendrá uno nuevo.</summary>
    public void Reset()
    {
        _posts.Clear();
        _baseline = false;
    }

    /// <summary>
    /// Una vuelta: cierra lo que acabó, publica lo que empieza y edita lo que cambió, con
    /// <paramref name="budget"/> llamadas como mucho. Ante un error se para hasta la siguiente vuelta;
    /// si Telegram pide calma (429), no llama nada hasta que pase.
    /// </summary>
    public async Task PublishAsync(LiveState state, string token, string chat, int budget, CancellationToken ct)
    {
        if (chat != _chat)
        {
            Reset();
            _chat = chat;
        }
        var now = time.GetUtcNow();
        if (now < _quietUntil) return;

        // Los que ya no salen (quitados, desconectados sin trabajo) se olvidan.
        var ids = state.Targets.Select(t => t.Id).ToHashSet();
        foreach (var gone in _posts.Keys.Where(id => !ids.Contains(id)).ToList()) _posts.Remove(gone);

        // Al encender, lo que ya había terminado no se anuncia: es de antes.
        if (!_baseline)
        {
            foreach (var t in state.Targets.Where(TelegramTexts.IsFinished))
                _posts[t.Id] = new Post(0, "", now) { Closed = true, Signature = SignatureOf(t) };
            _baseline = true;
        }

        // Empezó y acabó entre dos vueltas (una copia corta): solo el aviso, sin mensaje que editar.
        var quick = state.Targets.Where(t => TelegramTexts.IsFinished(t) && t.FilesTotal > 0
            && _posts.GetValueOrDefault(t.Id) is not { Closed: false } && _posts.GetValueOrDefault(t.Id)?.Signature != SignatureOf(t)).ToList();
        var finishing = state.Targets.Where(t => TelegramTexts.IsFinished(t) && _posts.GetValueOrDefault(t.Id) is { Closed: false }).ToList();
        var starting = state.Targets.Where(t => TelegramTexts.IsActive(t) && _posts.GetValueOrDefault(t.Id) is null or { Closed: true }).ToList();
        var changed = state.Targets
            .Where(t => TelegramTexts.IsActive(t) && _posts.GetValueOrDefault(t.Id) is { Closed: false } p && p.Text != TelegramTexts.Progress(t, state.Paused))
            .OrderBy(t => _posts[t.Id].LastCall)
            .ToList();

        // Primero lo que acaba (el aviso que espera el cliente), luego lo nuevo y al final las ediciones.
        foreach (var t in finishing)
        {
            if (budget < 2) return;
            budget -= 2;
            var post = _posts[t.Id];
            var final = TelegramTexts.Final(t);
            var edit = await client.EditAsync(token, chat, post.MessageId, final, ct);
            if (!edit.Missing && !Went(edit)) return;
            var notice = await client.SendAsync(token, chat, TelegramTexts.Finished(t, now - post.Started), silent: false, ct);
            if (!Went(notice)) return;
            post.Text = final;
            post.Closed = true;
            post.LastCall = now;
            post.Signature = SignatureOf(t);
        }
        foreach (var t in quick)
        {
            if (budget < 1) return;
            budget--;
            var notice = await client.SendAsync(token, chat, TelegramTexts.Finished(t, null), silent: false, ct);
            if (!Went(notice)) return;
            _posts[t.Id] = new Post(0, "", now) { Closed = true, Signature = SignatureOf(t) };
        }
        foreach (var t in starting)
        {
            if (budget < 1) return;
            budget--;
            var text = TelegramTexts.Progress(t, state.Paused);
            var sent = await client.SendAsync(token, chat, text, silent: true, ct);
            if (!Went(sent)) return;
            _posts[t.Id] = new Post(sent.Value, text, now);
        }
        foreach (var t in changed)
        {
            if (budget < 1) return;
            budget--;
            var post = _posts[t.Id];
            var text = TelegramTexts.Progress(t, state.Paused);
            var edit = await client.EditAsync(token, chat, post.MessageId, text, ct);
            if (edit.Missing)
            {
                // Lo borraron del canal: la siguiente vuelta publica otro (con su hora de inicio).
                _posts.Remove(t.Id);
                continue;
            }
            if (!Went(edit)) return;
            post.Text = text;
            post.LastCall = now;
        }
    }

    private bool Went<T>(TelegramResult<T> result)
    {
        if (result.Ok)
        {
            LastError = null;
            LastSent = time.GetUtcNow();
            return true;
        }
        if (result.RetryAfter is { } seconds) _quietUntil = time.GetUtcNow().AddSeconds(Math.Max(1, seconds));
        LastError = result.Error;
        return false;
    }
}
