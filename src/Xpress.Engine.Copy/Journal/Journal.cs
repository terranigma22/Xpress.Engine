using System.Text.Json;
using Xpress.Engine.Copy.Internal;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Copy;

/// <summary>
/// Diario de la sesión: lo que el engine aún tiene por copiar, por destino. Lo escribe el propio
/// engine (<see cref="EngineOptions.JournalPath"/>) para recuperar el trabajo si se va la luz o se
/// apaga el equipo a mitad de copia. Con <see cref="CopyEngine.Restore"/> se continúa.
/// También sirve para guardar una sesión con nombre y cargarla más tarde, como el Copier.
/// </summary>
/// <param name="SavedUtc">Cuándo se escribió.</param>
/// <param name="Targets">Los destinos con trabajo pendiente o ficheros con errores.</param>
/// <param name="Moves">Los orígenes que se están moviendo y aún no se han quitado: al continuar, se
/// quitan solo cuando todos sus destinos los tengan (nunca antes por haberse ido la luz).</param>
public sealed record JournalSession(DateTime SavedUtc, IReadOnlyList<JournalTarget> Targets, IReadOnlyList<JournalMove>? Moves = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Ficheros sin copiar (pendientes, con errores y que no cabían) de todos los destinos.</summary>
    [JsonIgnore]
    public int Files => Targets.Sum(t => t.Pending.Count + t.Failed.Count + (t.NoRoom?.Count ?? 0));

    /// <summary>Bytes sin copiar de todos los destinos.</summary>
    [JsonIgnore]
    public long Bytes => Targets.Sum(t => t.Pending.Sum(f => f.Length) + t.Failed.Sum(f => f.Length) + (t.NoRoom?.Sum(f => f.Length) ?? 0));

    /// <summary>Lee un diario. Null si no existe o está dañado (nunca lanza por eso).</summary>
    public static JournalSession? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var session = JsonSerializer.Deserialize<JournalSession>(stream, Json);
            return session?.Targets is { } targets && targets.All(t => t is { Root: not null, Pending: not null, Failed: not null, Delivered: not null, Config: not null })
                ? session
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Escribe el diario de forma atómica (fichero temporal volcado al disco y renombrado): un
    /// apagón a mitad deja el anterior entero, nunca uno a medias.
    /// </summary>
    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, this, Json);
            // Al dispositivo como los ficheros copiados (fsync; en macOS, sin F_FULLFSYNC, que vacía
            // la caché del disco entero y frena la copia que corre en él).
            stream.Flush(flushToDisk: false);
            Sync.Flush(stream.SafeFileHandle);
        }
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Un destino del diario: su sesión, su dispositivo, lo entregado y lo que le falta.</summary>
/// <param name="SessionId">El de su marca en el dispositivo: así se reconoce al volver.</param>
/// <param name="Root">Dónde estaba.</param>
/// <param name="Identity">Los datos del dispositivo que dio el cliente.</param>
/// <param name="Config">Cómo lee y escribe.</param>
/// <param name="MarkerFailed">El dispositivo no admitió la marca: se reconoce por sus ficheros.</param>
/// <param name="Delivered">Lo ya entregado en la sesión (base de estadísticas y cobros).</param>
/// <param name="Pending">Lo que falta por copiar.</param>
/// <param name="Failed">Lo que falló por un error definitivo («Copiar ficheros con errores» lo vuelve a intentar).</param>
/// <param name="Labels">Los datos libres del cliente (<see cref="Target.Labels"/>).</param>
/// <param name="NoRoom">La lista «No caben», en orden (null en diarios de antes).</param>
/// <param name="Alias">El alias del destino (<see cref="Target.Alias"/>), o null.</param>
public sealed record JournalTarget(
    Guid SessionId,
    string Root,
    IReadOnlyDictionary<string, string> Identity,
    JournalConfig Config,
    bool MarkerFailed,
    IReadOnlyList<DeliveredFile> Delivered,
    IReadOnlyList<JournalFile> Pending,
    IReadOnlyList<JournalFile> Failed,
    IReadOnlyDictionary<string, string>? Labels = null,
    IReadOnlyList<JournalFile>? NoRoom = null,
    string? Alias = null)
{
    internal TargetConfig ToConfig() => new()
    {
        Read = Config.Isolated ? new IsolatedRead(Config.Chunk ?? 2.MB(), Config.MaxRam ?? 200.MB()) : new SharedRead(Config.MaxRam),
        WriteMode = Config.WriteMode,
        Verify = Config.Verify,
        SessionMarker = Config.SessionMarker,
        AutoRequeueNoRoom = Config.AutoRequeueNoRoom,
        SmallFiles = Config.SmallFiles,
        SmallFileLimit = Config.SmallFileLimit > 0 ? Config.SmallFileLimit : 1.MB(),
    };
}

/// <summary>La configuración de un destino, tal cual se guarda.</summary>
/// <remarks>
/// <c>SmallFiles</c>: cómo copia los pequeños (diarios de antes: <see cref="SmallFileCopy.Direct"/>). <c>SmallFileLimit</c>:
/// hasta qué tamaño un fichero es pequeño (0 en diarios de antes: 1 MB).
/// </remarks>
public sealed record JournalConfig(bool Isolated, long? Chunk, long? MaxRam, WriteMode WriteMode, VerifyMode Verify, bool SessionMarker,
    bool AutoRequeueNoRoom = true, SmallFileCopy SmallFiles = SmallFileCopy.Direct, long SmallFileLimit = 0)
{
    internal static JournalConfig Of(TargetConfig config) => config.Read switch
    {
        IsolatedRead i => new(true, i.Chunk, i.MaxRam, config.WriteMode, config.Verify, config.SessionMarker, config.AutoRequeueNoRoom,
            config.SmallFiles, config.SmallFileLimit),
        SharedRead s => new(false, null, s.MaxRam, config.WriteMode, config.Verify, config.SessionMarker, config.AutoRequeueNoRoom,
            config.SmallFiles, config.SmallFileLimit),
        _ => new(false, null, null, config.WriteMode, config.Verify, config.SessionMarker, config.AutoRequeueNoRoom,
            config.SmallFiles, config.SmallFileLimit),
    };
}

/// <summary>Un fichero por copiar: de dónde viene y dónde va dentro del destino.</summary>
/// <param name="Source">Ruta completa del origen.</param>
/// <param name="Length">Tamaño del origen cuando se tiró.</param>
/// <param name="LastWriteUtc">Fecha del origen cuando se tiró.</param>
/// <param name="Destination">Ruta dentro del destino (ya con su estructura).</param>
public sealed record JournalFile(string Source, long Length, DateTime LastWriteUtc, string Destination);

/// <summary>Un origen que se está moviendo.</summary>
/// <param name="Source">Ruta completa del origen.</param>
/// <param name="Length">Tamaño del origen cuando se tiró.</param>
/// <param name="LastWriteUtc">Fecha del origen cuando se tiró.</param>
/// <param name="Removal">Cómo se quita.</param>
/// <param name="RemoveEmptyFolders">Si se quitan las carpetas que queden vacías.</param>
/// <param name="DropFolder">La carpeta tirada (hasta dónde se quitan carpetas vacías), o null.</param>
/// <param name="Legs">Sus destinos.</param>
public sealed record JournalMove(string Source, long Length, DateTime LastWriteUtc, SourceRemoval Removal, bool RemoveEmptyFolders,
    string? DropFolder, IReadOnlyList<JournalMoveLeg> Legs);

/// <summary>Un destino de un origen que se mueve.</summary>
/// <param name="SessionId">La sesión del destino (<see cref="JournalTarget.SessionId"/>).</param>
/// <param name="Destination">Ruta dentro del destino.</param>
/// <param name="Done">Ya lo tiene completo.</param>
/// <param name="Root">La raíz del destino al guardar: para comprobar lo entregado aunque ese destino ya no tenga trabajo.</param>
public sealed record JournalMoveLeg(Guid SessionId, string Destination, bool Done, string? Root = null);
