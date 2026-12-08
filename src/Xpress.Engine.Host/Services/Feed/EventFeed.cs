using System.Threading.Channels;

namespace Xpress.Engine.Host.Services;

/// <summary>
/// Guarda los últimos eventos del engine redactados en español, para que la interfaz los pida
/// desde el último que ya tiene (<c>/api/events?after=N</c>). El fichero del día se escribe en
/// segundo plano y por lotes: con miles de ficheros copiados por minuto, una escritura por línea
/// esperaba al disco en el que también se copiaba.
/// </summary>
public sealed class EventFeed : IAsyncDisposable
{
    private readonly Lock _sync = new();
    private readonly LinkedList<FeedItem> _items = new();
    private long _seq;
    /// <summary>Una línea para el fichero, o una espera de <see cref="FlushAsync"/> (sin línea).</summary>
    private readonly record struct Line(FeedItem? Item, TaskCompletionSource? Written);

    private readonly Channel<Line> _lines = Channel.CreateUnbounded<Line>(new UnboundedChannelOptions { SingleReader = true });
    private Task? _writer;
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
            if (LogDir is null) return;
            _writer ??= Task.Run(WriteAsync);
            // Bajo el candado, para que el fichero tenga el mismo orden que la memoria. No bloquea ni
            // continúa al escritor en este hilo (canal sin continuaciones síncronas).
            _lines.Writer.TryWrite(new Line(item, null));
        }
    }

    /// <summary>
    /// Espera a que todo lo anotado hasta ahora esté en el fichero del día (para exportarlo).
    /// </summary>
    public Task FlushAsync()
    {
        lock (_sync)
        {
            if (_writer is null) return Task.CompletedTask;
        }
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Va detrás de todo lo anotado: cuando el escritor llega a ella, lo anterior ya está escrito.
        if (!_lines.Writer.TryWrite(new Line(null, written))) return Task.CompletedTask;
        return written.Task;
    }

    /// <summary>El escritor del fichero: todo lo que haya en cola, una sola escritura al disco.</summary>
    private async Task WriteAsync()
    {
        var reader = _lines.Reader;
        var waiting = new List<TaskCompletionSource>();
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var line))
            {
                if (line.Item is { } item) Append(item);
                if (line.Written is { } written) waiting.Add(written);
            }
            try { _file?.Flush(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { CloseFile(); }
            foreach (var w in waiting) w.TrySetResult();
            waiting.Clear();
        }
        CloseFile();
    }

    private void CloseFile()
    {
        try { _file?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* lo que no se pudo escribir se queda en memoria */ }
        _file = null;
    }

    public async ValueTask DisposeAsync()
    {
        _lines.Writer.TryComplete();
        Task? writer;
        lock (_sync) writer = _writer;
        if (writer is not null) await writer.ConfigureAwait(false);
    }

    public IReadOnlyList<FeedItem> Since(long after)
    {
        lock (_sync) return [.. _items.Where(i => i.Seq > after)];
    }

    /// <summary>Una línea en el fichero del día. Si no se puede escribir, el registro sigue en memoria. Solo el escritor.</summary>
    private void Append(FeedItem item)
    {
        try
        {
            var day = DateOnly.FromDateTime(item.At);
            if (_file is null || day != _fileDay)
            {
                CloseFile();
                Directory.CreateDirectory(LogDir!);
                _file = new StreamWriter(FileOf(day)!, append: true);
                _fileDay = day;
            }
            _file.WriteLine($"{item.At.ToString("hh:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture)} {LevelName(item.Level),-7} {item.Text}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CloseFile();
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
            FilesNoRoom n => ($"Destino {n.TargetId}: {n.Files} fichero{(n.Files == 1 ? "" : "s")} ({Format.Size(n.Bytes)}) no cabe{(n.Files == 1 ? "" : "n")}: van a «No caben»", "warn"),
            NoRoomRequeued { Auto: true } q => ($"Destino {q.TargetId}: hay sitio, se encolan solos {q.Files} de «No caben»", "acc"),
            NoRoomRequeued q => ($"Destino {q.TargetId}: {q.Files} de «No caben» encolado{(q.Files == 1 ? "" : "s")} otra vez", "acc"),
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
