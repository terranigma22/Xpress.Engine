using Xpress.Engine.Copy;

namespace Xpress.Engine.Server;

/// <summary>Un evento ya redactado para la interfaz.</summary>
public sealed record FeedItem(long Seq, DateTime At, string Level, string Text);

/// <summary>
/// Guarda los últimos eventos del engine redactados en español, para que la interfaz los pida
/// desde el último que ya tiene (<c>/api/events?after=N</c>).
/// </summary>
public sealed class EventFeed
{
    private readonly Lock _sync = new();
    private readonly LinkedList<FeedItem> _items = new();
    private long _seq;

    public Task StartAsync(CopyEngine engine)
    {
        var listening = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            var events = engine.Events.GetAsyncEnumerator();
            var next = events.MoveNextAsync();
            listening.TrySetResult();
            try
            {
                while (await next)
                {
                    if (Describe(events.Current) is { } item) Note(item.Text, item.Level);
                    next = events.MoveNextAsync();
                }
            }
            catch (OperationCanceledException) { /* cierre */ }
            finally { await events.DisposeAsync(); }
        });
        return listening.Task;
    }

    public void Note(string text, string level)
    {
        lock (_sync)
        {
            _items.AddLast(new FeedItem(++_seq, DateTime.Now, level, text));
            while (_items.Count > 300) _items.RemoveFirst();
        }
    }

    public IReadOnlyList<FeedItem> Since(long after)
    {
        lock (_sync) return [.. _items.Where(i => i.Seq > after)];
    }

    private static (string Text, string Level)? Describe(CopyEvent e)
    {
        static string N(string path) => Path.GetFileName(path);
        return e switch
        {
            FileCompleted { Repeat: true } c => ($"{N(c.Transfer.DestinationPath)} copiado otra vez (ya se había entregado: no cuenta)", "mute"),
            FileCompleted c => ($"{N(c.Transfer.DestinationPath)} copiado", "ok"),
            FileSkipped s => ($"{N(s.Transfer.DestinationPath)}: {s.Reason}", "mute"),
            FileRetrying r => ($"{N(r.Transfer.DestinationPath)}: reintento {r.Attempt} ({r.Reason})", "warn"),
            FileFailed f => ($"{N(f.Transfer.DestinationPath)} falló: {f.Reason}", "bad"),
            FileCancelled x => ($"{N(x.Transfer.DestinationPath)} cancelado", "mute"),
            FileRequeued q => ($"{N(q.Transfer.DestinationPath)}: {q.Reason}", "warn"),
            FileDeleted d => ($"Destino {d.TargetId}: borrado {d.Path} (no está en lo tirado)", "warn"),
            FileMoved m => ($"Destino {m.TargetId}: movido {m.From} → {m.To}", "mute"),
            ItemFailed i => ($"{i.Path}: {i.Reason}", "bad"),
            TargetDisconnected d => ($"Destino {d.TargetId} desconectado: su trabajo espera a que vuelva", "bad"),
            TargetReconnected r => ($"Destino {r.TargetId} reconectado ({r.How}): continúa", "ok"),
            ReconnectAmbiguous a => ($"Un dispositivo podría ser de varias sesiones ({string.Join(", ", a.CandidateTargetIds)}): decide tú", "warn"),
            DuplicateIdentity d => ($"El destino {d.NewTargetId} tiene los mismos datos que el {d.ExistingTargetId}", "warn"),
            _ => null,
        };
    }
}
