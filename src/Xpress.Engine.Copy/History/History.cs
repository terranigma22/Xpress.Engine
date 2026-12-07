using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Xpress.Engine.Copy;

/// <summary>Qué pasó con un fichero en el historial.</summary>
public enum HistoryEvent
{
    /// <summary>Copiado entero a su destino.</summary>
    Copied,
    /// <summary>Falló por un error definitivo.</summary>
    Failed,
    /// <summary>Borrado del destino por no estar en lo tirado (Diferencias, Espejo, Sincronización).</summary>
    Deleted,
    /// <summary>Movido a su sitio dentro del destino (Sincronización). <c>Source</c> es de dónde vino, dentro del destino.</summary>
    Moved,
}

/// <summary>Una línea del historial del día: un fichero copiado o fallido en un destino.</summary>
/// <param name="At">Cuándo terminó (UTC).</param>
/// <param name="Event">Copiado o fallido.</param>
/// <param name="Session">La sesión del destino (la de su marca): agrupa lo de un mismo dispositivo.</param>
/// <param name="Root">Raíz del destino.</param>
/// <param name="Device">Los datos del dispositivo que dio el cliente (<see cref="DeviceIdentity"/>).</param>
/// <param name="Labels">Los datos libres del cliente para ese destino (<see cref="Target.Labels"/>).</param>
/// <param name="Path">Ruta dentro del destino.</param>
/// <param name="Source">Ruta completa del origen.</param>
/// <param name="Size">Tamaño en bytes.</param>
/// <param name="Repeat">Ya se había entregado a ese destino en la sesión: no es una entrega nueva.</param>
/// <param name="Ms">Lo que tardó en copiarse (0 si no se sabe).</param>
/// <param name="Reason">Por qué falló.</param>
public sealed record HistoryEntry(
    DateTime At,
    HistoryEvent Event,
    Guid Session,
    string Root,
    IReadOnlyDictionary<string, string> Device,
    IReadOnlyDictionary<string, string> Labels,
    string Path,
    string Source,
    long Size,
    bool Repeat,
    long Ms,
    string? Reason);

/// <summary>
/// Historial del engine: lo copiado y lo fallido, un fichero por día (<c>aaaa-mm-dd.jsonl</c>, día
/// local) en <see cref="EngineOptions.HistoryDir"/>. Solo se añade: nunca se reescribe ni se borra.
/// Cada línea se vuelca al disco en cuanto se escribe, así que un apagón no se lleva lo anotado; una
/// línea a medias (el corte la pilló escribiéndose) se salta al leer. Qué hacer con él (estadísticas,
/// meses, cobros) lo decide el cliente.
/// </summary>
public static class DayHistory
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>El fichero de un día.</summary>
    public static string PathOf(string dir, DateOnly day) =>
        Path.Combine(dir, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

    /// <summary>Lo anotado un día, en orden. Vacío si no hay nada. Nunca lanza por una línea dañada.</summary>
    public static IReadOnlyList<HistoryEntry> Read(string dir, DateOnly day)
    {
        var path = PathOf(dir, day);
        var entries = new List<HistoryEntry>();
        if (!File.Exists(path)) return entries;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<HistoryEntry>(line, Json) is { Path: not null, Source: not null, Root: not null } e)
                    entries.Add(e with { Device = e.Device ?? new Dictionary<string, string>(), Labels = e.Labels ?? new Dictionary<string, string>() });
            }
            catch (JsonException) { /* línea a medias */ }
        }
        return entries;
    }
}
