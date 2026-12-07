using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Xpress.Engine.Server.Services;

/// <summary>
/// Exportar para enviarlo si hay problemas: un .zip en Descargas con un resumen (equipo, dispositivos,
/// destinos), el registro y el historial de los últimos días, los ajustes y las sesiones.
/// </summary>
public sealed class LogExporter(CopyEngine engine, EventFeed feed, Sessions sessions, DeviceCatalog devices, ServerInfo info)
{
    private const int Days = 7;

    /// <summary>Escribe el .zip y devuelve su ruta. Lanza <see cref="IOException"/> o <see cref="UnauthorizedAccessException"/> si no puede.</summary>
    public string Export()
    {
        var now = DateTime.Now;
        var summary = Summary(now);
        var path = Path.Combine(ServerPaths.DownloadsFolder(), $"Registro Xpress Copy {now.ToString("yyyy-MM-dd h.mm tt", CultureInfo.InvariantCulture)}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("resumen.txt").Open())) writer.Write(summary);
        for (var i = Days - 1; i >= 0; i--)
        {
            var day = DateOnly.FromDateTime(now).AddDays(-i);
            Add(zip, feed.FileOf(day), $"registro/{day:yyyy-MM-dd}.log");
            Add(zip, Path.Combine(ServerPaths.HistoryDir, $"{day:yyyy-MM-dd}.jsonl"), $"historial/{day:yyyy-MM-dd}.jsonl");
        }
        Add(zip, Path.Combine(Settings.DataDir, "settings.json"), "ajustes.json");
        Add(zip, sessions.JournalPath, "sesiones/actual.json");
        Add(zip, sessions.RecoveryPath, "sesiones/sin-terminar.json");
        if (Directory.Exists(sessions.SavedDir))
            foreach (var saved in Directory.EnumerateFiles(sessions.SavedDir))
                Add(zip, saved, $"sesiones/guardadas/{Path.GetFileName(saved)}");
        return path;
    }

    private string Summary(DateTime now)
    {
        var text = new StringBuilder();
        text.AppendLine($"Xpress Copy — {now.ToString("yyyy-MM-dd h:mm:ss tt", CultureInfo.InvariantCulture)}");
        text.AppendLine($"Sistema: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        text.AppendLine($".NET: {Environment.Version} · Engine: {typeof(CopyEngine).Assembly.GetName().Version} · Abierta desde: {info.StartedAt.ToString("yyyy-MM-dd h:mm:ss tt", CultureInfo.InvariantCulture)}");
        text.AppendLine($"RAM: {Format.Size(MemoryProbe.Default?.AvailableBytes() ?? 0)} libres de {Format.Size(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)}");
        text.AppendLine();
        text.AppendLine("== Dispositivos ==");
        foreach (var d in devices.Scan())
            text.AppendLine($"{d.Name} · {Format.KindText(d.Kind)} ({d.Bus}, {d.Format}) · {d.Root} · {Format.Size(d.FreeBytes)} libres de {Format.Size(d.TotalBytes)}{(d.Visible ? "" : " · oculto")}{(d.TargetId is { } id ? $" · destino {id}" : "")}");
        text.AppendLine();
        text.AppendLine("== Destinos ==");
        var snapshot = engine.GetSnapshot();
        text.AppendLine(snapshot.IsPaused ? "Todo en pausa" : "En marcha");
        foreach (var t in snapshot.Targets)
            text.AppendLine($"{t.Id}: {devices.NameOf(t.Root)} · {Format.StateText(TargetStates.StateOf(t))} · {t.FilesDone}/{t.FilesTotal} ficheros · {Format.Size(t.BytesDone)} de {Format.Size(t.BytesTotal)} · {t.FilesFailed} con error{(t.IsConnected ? "" : " · desconectado")}");
        text.AppendLine();
        text.AppendLine($"En el .zip: registro/ (lo que se ve en Registro) e historial/ (cada fichero copiado o fallido), de los últimos {Days} días; ajustes.json y sesiones/.");
        return text.ToString();
    }

    // Ficheros que pueden estar escribiéndose ahora: se leen compartidos. Si alguno falla, va el resto.
    private static void Add(ZipArchive zip, string? file, string entry)
    {
        if (file is null || !File.Exists(file)) return;
        try
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = zip.CreateEntry(entry).Open();
            source.CopyTo(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Un fichero que no se puede leer se queda fuera; el .zip sigue con el resto.
        }
    }
}
