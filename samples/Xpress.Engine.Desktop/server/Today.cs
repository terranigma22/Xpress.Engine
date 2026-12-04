using System.Globalization;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Server;

/// <summary>
/// Resumen de lo hecho hoy para la página «Hoy», a partir del historial que lleva el engine
/// (<see cref="DayHistory"/>). Solo el día en curso: lo de otros días se queda en sus ficheros.
/// </summary>
public static class Today
{
    public static DayView Of(string historyDir)
    {
        var day = DateOnly.FromDateTime(DateTime.Now);
        var entries = DayHistory.Read(historyDir, day).OrderBy(e => e.At).ToList();
        static (Guid, string) Key(HistoryEntry e) => (e.Session, e.Path.ToUpperInvariant());

        // Una entrega cuenta una vez seguida por dispositivo (tras un apagón puede anotarse dos veces).
        // Si entre medias se borró, la nueva copia sí cuenta: es otra entrega (y puede ser de fuera de la app).
        var lastEvent = new Dictionary<(Guid, string), HistoryEvent>();
        var copies = new List<HistoryEntry>();
        foreach (var e in entries)
        {
            var before = lastEvent.GetValueOrDefault(Key(e), HistoryEvent.Failed);
            if (e.Event is HistoryEvent.Copied or HistoryEvent.Deleted) lastEvent[Key(e)] = e.Event;
            if (e.Event == HistoryEvent.Copied && (e.Repeat || before != HistoryEvent.Copied)) copies.Add(e);
        }
        // Errores que siguen sin copiar.
        var lastCopy = copies.GroupBy(Key).ToDictionary(g => g.Key, g => g.Max(e => e.At));
        var errors = entries.Where(e => e.Event == HistoryEvent.Failed)
            .Where(e => !lastCopy.TryGetValue(Key(e), out var last) || last < e.At)
            .DistinctBy(Key).ToList();
        // Lo borrado del dispositivo (explorador, Diferencias, Espejo, Sincronización). Un borrado
        // anotado dos veces seguidas (por la app y por la vigilancia de la carpeta) cuenta una.
        var lastDeleted = new Dictionary<(Guid, string), bool>();
        var deleted = new List<HistoryEntry>();
        foreach (var e in entries.Where(e => e.Event is HistoryEvent.Copied or HistoryEvent.Deleted))
        {
            var wasDeleted = lastDeleted.GetValueOrDefault(Key(e));
            lastDeleted[Key(e)] = e.Event == HistoryEvent.Deleted;
            if (e.Event == HistoryEvent.Deleted && !wasDeleted) deleted.Add(e);
        }

        var devices = copies.Concat(errors).Concat(deleted).GroupBy(e => e.Session).Select(g =>
        {
            var last = g.MaxBy(e => e.At)!;
            var files = g.Where(e => e.Event == HistoryEvent.Copied).ToList();
            var delivered = files.Where(e => !e.Repeat).ToList();
            var ms = files.Sum(e => e.Ms);
            var timed = files.Where(e => e.Ms > 0).Sum(e => e.Size);   // lo copiado fuera de la app no tiene tiempo
            // La lista: cada fichero una vez, con lo último que le pasó (copiado dentro o fuera, borrado o fallado).
            var latest = g.GroupBy(e => e.Path.ToUpperInvariant()).Select(x => x.MaxBy(e => e.At)!).ToList();
            var gone = latest.Where(e => e.Event == HistoryEvent.Deleted).ToList();
            return new DayDevice(g.Key, NameOf(last), KindOf(last), last.Root,
                g.Min(e => e.At - TimeSpan.FromMilliseconds(e.Ms)), last.At,
                delivered.Count, delivered.Sum(e => e.Size), files.Count(e => e.Repeat), g.Count(e => e.Event == HistoryEvent.Failed),
                ms > 0 ? timed * 1000.0 / ms : 0,
                [.. latest.OrderBy(e => e.At).Select(e => new DayFile(e.Path, e.Size, e.At, e.Repeat, e.Event == HistoryEvent.Failed, e.Reason)
                    { Deleted = e.Event == HistoryEvent.Deleted })])
            { Deleted = gone.Count, DeletedBytes = gone.Sum(e => e.Size) };
        }).OrderByDescending(d => d.End).ToList();

        var delivered = copies.Where(e => !e.Repeat).ToList();
        return new DayView(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            new DayTotals(devices.Count, delivered.Count, delivered.Sum(e => e.Size), copies.Count(e => e.Repeat), errors.Count)
            { Deleted = devices.Sum(d => d.Deleted), DeletedBytes = devices.Sum(d => d.DeletedBytes) },
            devices);
    }

    private static string NameOf(HistoryEntry e) =>
        e.Labels.TryGetValue("name", out var n) && n.Length > 0 ? n
        : Path.GetFileName(e.Root.TrimEnd('/', '\\')) is { Length: > 0 } f ? f : e.Root;

    private static string KindOf(HistoryEntry e) => e.Labels.GetValueOrDefault("kind") ?? "";
}

public sealed record DayView(string Date, DayTotals Totals, IReadOnlyList<DayDevice> Devices);
public sealed record DayTotals(int Devices, int Files, long Bytes, int Recopies, int Errors)
{
    /// <summary>Ficheros borrados del dispositivo y lo que ocupaban.</summary>
    public int Deleted { get; init; }
    public long DeletedBytes { get; init; }
}
public sealed record DayDevice(Guid Session, string Name, string Kind, string Root, DateTime Start, DateTime End,
    int Files, long Bytes, int Recopies, int Errors, double Speed, IReadOnlyList<DayFile> Items)
{
    public int Deleted { get; init; }
    public long DeletedBytes { get; init; }
}
public sealed record DayFile(string Path, long Size, DateTime At, bool Repeat, bool Failed, string? Reason)
{
    /// <summary>Borrado del dispositivo (no copiado).</summary>
    public bool Deleted { get; init; }
}
