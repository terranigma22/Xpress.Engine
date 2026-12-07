namespace Xpress.Engine.Host.Services;

/// <summary>
/// Guarda los últimos eventos del engine redactados en español, para que la interfaz los pida
/// desde el último que ya tiene (<c>/api/events?after=N</c>).
/// </summary>
public sealed class EventFeed
{
    private readonly Lock _sync = new();
    private readonly LinkedList<FeedItem> _items = new();
    private long _seq;
    private StreamWriter? _file;
    private DateOnly _fileDay;

    /// <summary>
    /// Carpeta donde se guarda cada día del registro (un .log por día), para exportarlo aunque la
    /// interfaz solo guarde los últimos. Null: solo en memoria.
    /// </summary>
    public string? LogDir { get; init; }

    /// <summary>El fichero del registro de un día (exista o no).</summary>
    public string? FileOf(DateOnly day) => LogDir is null ? null : Path.Combine(LogDir, $"{day:yyyy-MM-dd}.log");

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
            var item = new FeedItem(++_seq, DateTime.Now, level, text);
            _items.AddLast(item);
            while (_items.Count > 300) _items.RemoveFirst();
            Append(item);
        }
    }

    public IReadOnlyList<FeedItem> Since(long after)
    {
        lock (_sync) return [.. _items.Where(i => i.Seq > after)];
    }

    /// <summary>Una línea en el fichero del día. Si no se puede escribir, el registro sigue en memoria. Bajo _sync.</summary>
    private void Append(FeedItem item)
    {
        if (LogDir is null) return;
        try
        {
            var day = DateOnly.FromDateTime(item.At);
            if (_file is null || day != _fileDay)
            {
                _file?.Dispose();
                Directory.CreateDirectory(LogDir);
                _file = new StreamWriter(FileOf(day)!, append: true) { AutoFlush = true };
                _fileDay = day;
            }
            _file.WriteLine($"{item.At.ToString("hh:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture)} {LevelName(item.Level),-7} {item.Text}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    public static string LevelName(string level) => level switch
    {
        "bad" => "ERROR",
        "warn" => "AVISO",
        "ok" => "OK",
        _ => "INFO",
    };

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
            FileDeleted { JobId: 0 } => null,   // borrado desde el explorador: el servidor anota un resumen
            FileDeleted d => ($"Destino {d.TargetId}: borrado {d.Path} (no está en lo tirado)", "warn"),
            FileMoved m => ($"Destino {m.TargetId}: movido {m.From} → {m.To}", "mute"),
            ItemFailed i => ($"{i.Path}: {i.Reason}", "bad"),
            SourceRemoved r => (r.Recycled ? $"{N(r.Path)} movido: el origen va a la papelera" : $"{N(r.Path)} movido: origen borrado", "ok"),
            SourceKept k => ($"{N(k.Path)}: el origen se queda ({k.Reason})", "warn"),
            TargetDisconnected d => ($"Destino {d.TargetId} desconectado: su trabajo espera a que vuelva", "bad"),
            TargetReconnected r => ($"Destino {r.TargetId} reconectado ({r.How}): continúa", "ok"),
            ReconnectAmbiguous a => ($"Un dispositivo podría ser de varias sesiones ({string.Join(", ", a.CandidateTargetIds)}): decide tú", "warn"),
            DuplicateIdentity d => ($"El destino {d.NewTargetId} tiene los mismos datos que el {d.ExistingTargetId}", "warn"),
            _ => null,
        };
    }
}
