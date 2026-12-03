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

        // Una entrega cuenta una vez por dispositivo (tras un apagón puede anotarse dos veces).
        var seen = new HashSet<(Guid, string)>();
        var copies = entries.Where(e => e.Event == HistoryEvent.Copied && (e.Repeat || seen.Add(Key(e)))).ToList();
        // Errores que siguen sin copiar.
        var lastCopy = copies.GroupBy(Key).ToDictionary(g => g.Key, g => g.Max(e => e.At));
        var errors = entries.Where(e => e.Event == HistoryEvent.Failed)
            .Where(e => !lastCopy.TryGetValue(Key(e), out var last) || last < e.At)
            .DistinctBy(Key).ToList();

        var devices = copies.Concat(errors).GroupBy(e => e.Session).Select(g =>
        {
            var last = g.MaxBy(e => e.At)!;
            var files = g.Where(e => e.Event == HistoryEvent.Copied).ToList();
            var delivered = files.Where(e => !e.Repeat).ToList();
            var ms = files.Sum(e => e.Ms);
            return new DayDevice(g.Key, NameOf(last), KindOf(last), last.Root,
                g.Min(e => e.At - TimeSpan.FromMilliseconds(e.Ms)), last.At,
                delivered.Count, delivered.Sum(e => e.Size), files.Count(e => e.Repeat), g.Count(e => e.Event == HistoryEvent.Failed),
                ms > 0 ? files.Sum(e => e.Size) * 1000.0 / ms : 0,
                [.. g.OrderBy(e => e.At).Select(e => new DayFile(e.Path, e.Size, e.At, e.Repeat, e.Event == HistoryEvent.Failed, e.Reason))]);
        }).OrderByDescending(d => d.End).ToList();

        var delivered = copies.Where(e => !e.Repeat).ToList();
        var hourly = new long[24];
        foreach (var e in delivered) hourly[e.At.ToLocalTime().Hour] += e.Size;

        var byKind = devices.GroupBy(d => d.Kind)
            .Select(g => new DayKind(g.Key, g.Count(), g.Sum(d => d.Files), g.Sum(d => d.Bytes)))
            .OrderByDescending(k => k.Bytes).ToList();

        // Las carpetas (series, películas) que más dispositivos se llevaron.
        var top = delivered.GroupBy(e => Path.GetFileName(Path.GetDirectoryName(e.Source)) ?? "")
            .Where(g => g.Key.Length > 0)
            .Select(g => new DayFolder(g.Key, g.Select(e => e.Session).Distinct().Count(), g.Count(), g.Sum(e => e.Size)))
            .OrderByDescending(f => f.Devices).ThenByDescending(f => f.Bytes).Take(8).ToList();

        return new DayView(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            new DayTotals(devices.Count, delivered.Count, delivered.Sum(e => e.Size), copies.Count(e => e.Repeat), errors.Count),
            byKind, hourly, top, devices);
    }

    private static string NameOf(HistoryEntry e) =>
        e.Labels.TryGetValue("name", out var n) && n.Length > 0 ? n
        : Path.GetFileName(e.Root.TrimEnd('/', '\\')) is { Length: > 0 } f ? f : e.Root;

    private static string KindOf(HistoryEntry e) => e.Labels.GetValueOrDefault("kind") ?? "";
}

public sealed record DayView(string Date, DayTotals Totals, IReadOnlyList<DayKind> ByKind, long[] Hourly, IReadOnlyList<DayFolder> Top, IReadOnlyList<DayDevice> Devices);
public sealed record DayTotals(int Devices, int Files, long Bytes, int Recopies, int Errors);
public sealed record DayKind(string Kind, int Devices, int Files, long Bytes);
public sealed record DayFolder(string Name, int Devices, int Files, long Bytes);
public sealed record DayDevice(Guid Session, string Name, string Kind, string Root, DateTime Start, DateTime End,
    int Files, long Bytes, int Recopies, int Errors, double Speed, IReadOnlyList<DayFile> Items);
public sealed record DayFile(string Path, long Size, DateTime At, bool Repeat, bool Failed, string? Reason);
