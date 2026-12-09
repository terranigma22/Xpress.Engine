using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>
/// Decide qué se publica en el canal a partir de lo que ve la página en vivo: un mensaje por
/// dispositivo que se edita mientras copia (las ediciones no suenan) y, al acabar, se borra ese
/// mensaje y se publica un aviso nuevo, que sí suena. Un mismo final (mismos ficheros y bytes) no se
/// repite aunque el dispositivo se desconecte y vuelva a aparecer. Lo llama un solo bucle
/// (<see cref="TelegramNotifier"/>), nunca a la vez.
/// </summary>
internal sealed class TelegramPublisher(TelegramClient client, TimeProvider time)
{
    private sealed class Post(long messageId, string text, DateTimeOffset now)
    {
        public long MessageId { get; set; } = messageId;
        public string Text { get; set; } = text;
        public DateTimeOffset LastCall { get; set; } = now;
        public bool Closed { get; set; }

        /// <summary>Cuándo dejó de verse su destino; null mientras siga en la lista en vivo.</summary>
        public DateTimeOffset? MissingSince { get; set; }
    }

    /// <summary>
    /// Lo que se publica al terminar (los ficheros entregados y lo que pesan): si se repite, el aviso
    /// sería idéntico y no se manda otra vez.
    /// </summary>
    private static string DoneKey(LiveTarget t) => $"{t.FilesDone}:{t.BytesDone}";

    /// <summary>Cuánto se recuerda un destino que desaparece de la lista en vivo.</summary>
    private static readonly TimeSpan Memory = TimeSpan.FromHours(24);

    private readonly Dictionary<int, Post> _posts = [];
    // El último final publicado por destino, para no repetir el mismo aviso tras una desconexión.
    private readonly Dictionary<int, string> _announced = [];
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
        _announced.Clear();
        _baseline = false;
    }

    /// <summary>
    /// Una vuelta: borra el mensaje de lo que acabó y avisa, publica lo que empieza y edita lo que
    /// cambió, con <paramref name="budget"/> llamadas como mucho. Ante un error se para hasta la
    /// siguiente vuelta; si Telegram pide calma (429), no llama nada hasta que pase.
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

        // Un destino que ya no sale (desconectado, filtrado, quitado) no se olvida de golpe: si vuelve
        // con el mismo final, su aviso no se repite. Se limpia al cabo de un día.
        var ids = state.Targets.Select(t => t.Id).ToHashSet();
        foreach (var id in _posts.Keys.ToList())
        {
            var post = _posts[id];
            if (ids.Contains(id))
            {
                post.MissingSince = null;
                continue;
            }
            post.MissingSince ??= now;
            if (now - post.MissingSince >= Memory)
            {
                _posts.Remove(id);
                _announced.Remove(id);
            }
        }

        // Al encender, lo que ya había terminado no se anuncia: es de antes. También lo que está
        // desconectado con todo entregado: si vuelve, no es una copia nueva.
        if (!_baseline)
        {
            foreach (var t in state.Targets.Where(t => TelegramTexts.IsFinished(t) || TelegramTexts.IsDoneOff(t)))
            {
                _posts[t.Id] = new Post(0, "", now) { Closed = true };
                _announced[t.Id] = DoneKey(t);
            }
            _baseline = true;
        }

        // Empezó y acabó entre dos vueltas (una copia corta): solo el aviso, sin mensaje que borrar.
        var quick = state.Targets.Where(t => TelegramTexts.IsFinished(t) && t.FilesTotal > 0
            && _posts.GetValueOrDefault(t.Id) is not { Closed: false } && !AlreadyAnnounced(t)).ToList();
        var finishing = state.Targets.Where(t => TelegramTexts.IsFinished(t) && _posts.GetValueOrDefault(t.Id) is { Closed: false }).ToList();
        var starting = state.Targets.Where(t => TelegramTexts.IsActive(t)
            && _posts.GetValueOrDefault(t.Id) is null or { Closed: true }).ToList();
        var changed = state.Targets
            .Where(t => TelegramTexts.IsActive(t) && _posts.GetValueOrDefault(t.Id) is { Closed: false } p && p.Text != TelegramTexts.Progress(t))
            .OrderBy(t => _posts[t.Id].LastCall)
            .ToList();

        // Primero lo que acaba (el aviso que espera el cliente), luego lo nuevo y al final las ediciones.
        foreach (var t in finishing)
        {
            var announce = !AlreadyAnnounced(t);
            if (budget < (announce ? 2 : 1)) return;
            var post = _posts[t.Id];
            if (post.MessageId != 0)
            {
                var deleted = await client.DeleteAsync(token, chat, post.MessageId, ct);
                budget--;
                if (deleted.Ok)
                {
                    LastError = null;
                    LastSent = now;
                }
                else if (deleted.RetryAfter is { } seconds)
                {
                    // Telegram pide calma: se deja para la siguiente vuelta.
                    _quietUntil = time.GetUtcNow().AddSeconds(Math.Max(1, seconds));
                    LastError = deleted.Error;
                    return;
                }
                // Otro error (mensaje viejo, ya borrado) no impide avisar: el aviso es lo que importa.
            }
            post.MessageId = 0;
            post.Text = "";
            post.Closed = true;
            post.LastCall = now;
            // El mismo final ya se avisó (una desconexión, un reintento que no cambió nada): se quitó
            // el mensaje de progreso, pero no se manda otro aviso igual.
            if (!announce) continue;
            var notice = await client.SendAsync(token, chat, TelegramTexts.Finished(t), silent: false, ct);
            if (!Went(notice)) return;
            budget--;
            _announced[t.Id] = DoneKey(t);
        }
        foreach (var t in quick)
        {
            if (budget < 1) return;
            budget--;
            var notice = await client.SendAsync(token, chat, TelegramTexts.Finished(t), silent: false, ct);
            if (!Went(notice)) return;
            _posts[t.Id] = new Post(0, "", now) { Closed = true };
            _announced[t.Id] = DoneKey(t);
        }
        foreach (var t in starting)
        {
            if (budget < 1) return;
            budget--;
            var text = TelegramTexts.Progress(t);
            var sent = await client.SendAsync(token, chat, text, silent: true, ct);
            if (!Went(sent)) return;
            _posts[t.Id] = new Post(sent.Value, text, now);
        }
        foreach (var t in changed)
        {
            if (budget < 1) return;
            budget--;
            var post = _posts[t.Id];
            var text = TelegramTexts.Progress(t);
            var edit = await client.EditAsync(token, chat, post.MessageId, text, ct);
            if (edit.Missing)
            {
                // Lo borraron del canal: la siguiente vuelta publica otro.
                _posts.Remove(t.Id);
                continue;
            }
            if (!Went(edit)) return;
            post.Text = text;
            post.LastCall = now;
        }
    }

    /// <summary>¿Ese destino ya publicó un final con los mismos números?</summary>
    private bool AlreadyAnnounced(LiveTarget t) =>
        _announced.TryGetValue(t.Id, out var key) && key == DoneKey(t);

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
