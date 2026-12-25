using System.Globalization;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Copy;

/// <summary>Ajustes del motor. Todo tiene un valor por defecto pensado para un PC modesto.</summary>
internal sealed record EngineOptions
{
    /// <summary>Copiar los ficheros vacíos (0 bytes). Por defecto se omiten, con su razón.</summary>
    public bool CopyEmptyFiles { get; init; }

    /// <summary>El idioma de los textos (razones, eventos, errores). Por defecto, el neutro (inglés).</summary>
    public CultureInfo? Culture { get; init; }

    private readonly int _sharedChunk = 7 * 1024 * 1024;

    /// <summary>El trozo del lector compartido: uno para todos los destinos. Por defecto 7 MB; de 64 KB a 64 MB.</summary>
    public int SharedChunk
    {
        get => _sharedChunk;
        init
        {
            if (value is < 64 * 1024 or > 64 * 1024 * 1024)
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(SharedChunk), m), TextKey.SharedChunkOutOfRange);
            }

            _sharedChunk = value;
        }
    }

    private readonly TimeSpan _stallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Cuánto puede estar un disco sin contestar a una operación (abrir, leer o escribir un trozo, volcar, renombrar), además
    /// de lo que tardaría uno muy lento en mover sus bytes. Lo que no responde en ese tiempo se abandona y el intento se reintenta: el motor nunca se queda atascado
    /// esperando a un disco. Las esperas legítimas (pausa, RAM, turno) no cuentan. Por defecto 30 segundos.
    /// </summary>
    public TimeSpan StallTimeout
    {
        get => _stallTimeout;
        init
        {
            if (value <= TimeSpan.Zero)
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(StallTimeout), m), TextKey.StallTimeoutPositive);
            }

            _stallTimeout = value;
        }
    }

    private readonly int? _planBatch;

    /// <summary>
    /// Cuántos ficheros entrega el recorrido de una tirada de cada vez. Null (por defecto): la tirada entra
    /// entera al terminar de recorrerla. Con un número, la copia empieza con el primer lote, sin esperar a
    /// recorrerlo todo (útil al tirar carpetas enormes). Las tiradas se resuelven siempre de una en una y
    /// en el orden en que se tiraron, con lotes o sin ellos.
    /// </summary>
    public int? PlanBatch
    {
        get => _planBatch;
        init
        {
            if (value is <= 0)
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(PlanBatch), m), TextKey.PlanBatchPositive);
            }

            _planBatch = value;
        }
    }

    /// <summary>
    /// Cuánto vale la marca de una sesión que este motor no tiene (de otro arranque): dentro del plazo, el
    /// dispositivo vuelve con esa sesión (<see cref="SessionFound"/>); pasado, entra como nuevo. Por
    /// defecto 24 horas.
    /// </summary>
    public TimeSpan SessionMarkerValidity
    {
        get => _markerValidity;
        init
        {
            if (value <= TimeSpan.Zero)
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(SessionMarkerValidity), m), TextKey.SessionMarkerValidityPositive);
            }

            _markerValidity = value;
        }
    }

    private readonly TimeSpan _markerValidity = TimeSpan.FromHours(24);

    /// <summary>
    /// Fichero donde el motor guarda la sesión mientras copia, para seguir tras cerrar o tras un apagón
    /// (<see cref="SavedSession"/>). Null, no guarda nada (por defecto).
    /// </summary>
    public string? JournalPath { get; init; }

    /// <summary>
    /// Carpeta del historial: un fichero por día (<see cref="DayHistory"/>) con lo copiado, fallido, borrado y movido.
    /// Null, no se guarda (por defecto).
    /// </summary>
    public string? HistoryDir { get; init; }

    /// <summary>
    /// Que el equipo no se duerma solo mientras quede trabajo, también en pausa o si se espera a que vuelva un disco. La pantalla sí
    /// puede apagarse. Por defecto, sí.
    /// </summary>
    public bool KeepAwake { get; init; } = true;

    private readonly TimeSpan? _pauseLimit;

    /// <summary>
    /// Cuánto puede durar una pausa: pasado ese tiempo el motor la quita él solo y avisa (<see cref="PauseExpired"/>). Para quien
    /// pausa, se pone con otra cosa y se le olvida. Vale para la de un destino, la general y la de un disco de origen; cada una
    /// cuenta lo suyo. Null (por defecto): dura hasta que alguien la quite. Se puede cambiar
    /// (<see cref="CopyEngine.SetPauseLimit"/>).
    /// </summary>
    public TimeSpan? PauseLimit
    {
        get => _pauseLimit;
        init => _pauseLimit = CheckPauseLimit(value);
    }

    internal static TimeSpan? CheckPauseLimit(TimeSpan? limit) => limit <= TimeSpan.Zero
        ? throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(PauseLimit), m), TextKey.PauseLimitPositive) : limit;

    /// <summary>Los tiempos de las sondas (<see cref="EngineTimings"/>).</summary>
    public EngineTimings Timings { get; init; } = new();

    /// <summary>La memoria de la copia (<see cref="MemoryOptions"/>).</summary>
    public MemoryOptions Memory { get; init; } = new();
}

/// <summary>Las piezas enchufables del motor. Lo que no se da usa el del sistema.</summary>
internal sealed record EngineServices
{
    /// <summary>La hora y los temporizadores.</summary>
    public TimeProvider? Time { get; init; }

    /// <summary>En qué volumen está cada ruta (decide la estructura «Preserve» y los lectores).</summary>
    public IVolumes? Volumes { get; init; }

    /// <summary>Qué se copia de una carpeta tirada. Por defecto, todo menos lo oculto y lo del sistema.</summary>
    public IFileFilter? Filter { get; init; }

    /// <summary>La RAM libre del sistema. Por defecto, la de cada sistema (<c>Platforms/</c>).</summary>
    public IMemoryProbe? Memory { get; init; }

    /// <summary>Cómo se pide que el equipo no se duerma (<see cref="EngineOptions.KeepAwake"/>). Por defecto, a cada sistema.</summary>
    public IKeepAwake? Awake { get; init; }

    /// <summary>Freno de diagnóstico de lecturas y escrituras. Por defecto, ninguno.</summary>
    public IIoThrottle? Throttle { get; init; }

    /// <summary>Dónde se guarda la sesión mientras copia (manda sobre <see cref="EngineOptions.JournalPath"/>).</summary>
    public IJournalStore? Journal { get; init; }

    /// <summary>Dónde va el historial (manda sobre <see cref="EngineOptions.HistoryDir"/>). Quien lo da, lo cierra.</summary>
    public IHistorySink? History { get; init; }

    /// <summary>La papelera, para mover con <see cref="SourceRemoval.Recycle"/>. Por defecto, ninguna.</summary>
    public IRecycleBin? RecycleBin { get; init; }

    /// <summary>Si el dispositivo de un destino está. Por defecto, el sistema de ficheros.</summary>
    public IDeviceProbe? Devices { get; init; }
}

/// <summary>Dónde queda en el destino lo que se tira.</summary>
internal enum StructureMode
{
    /// <summary>Lo tirado, sin lo de encima: una carpeta con su contenido; un fichero solo. Por defecto.</summary>
    NoStructure,

    /// <summary>La ruta entera desde la raíz del volumen de origen.</summary>
    Preserve,

    /// <summary>Lo tirado con su carpeta: una carpeta con su nombre; un fichero dentro de la suya.</summary>
    KeepFolder,

    /// <summary>Como <see cref="KeepFolder"/> con un nivel más por encima.</summary>
    TopFolder,

    /// <summary>Solo los ficheros, sin carpetas.</summary>
    OnlyFiles,

    /// <summary>Dentro de una carpeta con nombre propio, y debajo como <see cref="KeepFolder"/>.</summary>
    CustomFolder,
}

/// <summary>
/// Una estructura: el modo y, con <see cref="StructureMode.CustomFolder"/>, el nombre de la carpeta.
/// Una carpeta imposible se rechaza al crearla, no al copiar.
/// </summary>
internal sealed record Structure
{
    public Structure(StructureMode mode, string? customFolder = null)
    {
        Mode = mode;
        if (mode != StructureMode.CustomFolder)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(customFolder))
        {
            throw Texts.Error(m => new ArgumentException(m, nameof(customFolder)), TextKey.CustomFolderMissing);
        }

        CustomFolder = CheckFolder(customFolder);
    }

    public StructureMode Mode { get; }

    /// <summary>La carpeta, relativa al destino y con el separador del sistema (puede tener subcarpetas).</summary>
    public string? CustomFolder { get; }

    public static Structure NoStructure { get; } = new(StructureMode.NoStructure);

    /// <summary>La carpeta del destino en la que se suelta («»: su raíz): la estructura se aplica dentro de ella.</summary>
    [JsonInclude]
    public string Base { get; private init; } = "";

    /// <summary>
    /// La misma estructura, dentro de una carpeta del destino («» o null: en su raíz). Con <see cref="NoStructure"/>,
    /// como soltar en una carpeta abierta: un fichero queda suelto en ella, y una carpeta, con lo suyo.
    /// </summary>
    public Structure Within(string? folder) => this with { Base = string.IsNullOrWhiteSpace(folder) ? "" : CheckFolder(folder) };

    public static Structure Custom(string folder) => new(StructureMode.CustomFolder, folder);

    /// <summary>Relativa, sin «..», «.» ni nombres que el sistema no admite.</summary>
    private static string CheckFolder(string folder)
    {
        var trimmed = folder.Trim();
        var parts = trimmed.TrimEnd('/', '\\').Split('/', '\\');
        if (Path.IsPathRooted(trimmed) || trimmed.StartsWith('/') || trimmed.StartsWith('\\')
            || parts.Any(p => p is ".." or "." or "" || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw Texts.Error(m => new ArgumentException(m, nameof(folder)), TextKey.InvalidFolderName, folder);
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }
}

/// <summary>Ajustes de una tirada.</summary>
internal sealed record CopyOptions
{
    /// <summary>
    /// Copiar, o dejar el destino como el origen. Los modos que borran solo tocan la carpeta que ocupa cada
    /// carpeta tirada; si fuera la raíz del destino, no lo tocan. Antes: <see cref="DropPreview.PlanSyncAsync"/>.
    /// </summary>
    public CopyMode Mode { get; init; } = CopyMode.Copy;

    public Structure Structure { get; init; } = Structure.NoStructure;

    /// <summary>Estructura propia de algún destino; null usa <see cref="Structure"/>.</summary>
    [JsonIgnore]
    public Func<TargetId, Structure?>? StructureOf { get; init; }

    /// <summary>Clic derecho «solo ficheros»: aplana sea cual sea el modo, salvo la carpeta personalizada.</summary>
    public bool OnlyFiles { get; init; }

    /// <summary>Omitir lo que ya está igual en el destino (mismo tamaño y fecha). Por defecto, sí.</summary>
    public bool SkipIdentical { get; init; } = true;

    /// <summary>
    /// El mismo fichero hacia otra ruta de un destino que ya lo tiene en la sesión. Por defecto, no se repite. Los
    /// modos que dejan el destino como el origen no lo miran.
    /// </summary>
    public RepeatedFiles Repeats { get; init; } = RepeatedFiles.SkipAcrossDrops;

    /// <summary>Otro fichero hacia una ruta que ya ocupa uno de la sesión. Por defecto, queda el último que se tira.</summary>
    public PathConflicts Conflicts { get; init; } = PathConflicts.Replace;

    /// <summary>Con <see cref="SkipIdentical"/>, diferencia de fecha que aún cuenta como igual. Por defecto ±100 s, como Xpress.</summary>
    public TimeSpan IdenticalTolerance { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Lo mismo para <see cref="Repeats"/> y <see cref="Conflicts"/>. Por defecto ±2 s, lo que redondea la hora una
    /// memoria FAT: con más, dos ficheros distintos creados casi a la vez contarían como uno.
    /// </summary>
    public TimeSpan RepeatTolerance { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Reintentos por fichero tras un error que no es definitivo. Por defecto 2.</summary>
    public int Retries
    {
        get => _retries;
        init
        {
            if (value < 0)
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(Retries), m), TextKey.RetriesNegative);
            }

            _retries = value;
        }
    }

    /// <summary>
    /// Espera antes de cada reintento (el último valor se repite). Por defecto 1 s y 3 s, para aguantar
    /// cortes breves, como una memoria USB que se reinicia.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays
    {
        get => _retryDelays;
        init
        {
            if (value is null || value.Any(d => d < TimeSpan.Zero))
            {
                throw Texts.Error(m => new ArgumentOutOfRangeException(nameof(RetryDelays), m), TextKey.RetryDelaysNegative);
            }

            _retryDelays = [.. value];
        }
    }

    /// <summary>Mover: quitar cada origen cuando todos sus destinos lo tengan. Null, solo copiar (por defecto).</summary>
    public MoveOptions? Move { get; init; }

    private readonly int _retries = 2;
    private readonly IReadOnlyList<TimeSpan> _retryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    public Structure StructureFor(TargetId target) => StructureOf?.Invoke(target) ?? Structure;
}

/// <summary>Los tiempos de las sondas del motor. Valores fijos pensados para el uso normal; los tests los acortan.</summary>
internal sealed record EngineTimings
{
    /// <summary>Plazo de una sonda (¿responde esta carpeta?): pasado, se da por que no. Por defecto 2 s.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Con un origen que no está, cada cuánto se mira si volvió. Se espera sin límite. Por defecto 10 s.</summary>
    public TimeSpan SourceProbeEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Cada cuánto se mira si los destinos siguen ahí (y si volvieron los desconectados). Por defecto 1 s.</summary>
    public TimeSpan TargetWatchEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Tras un error de escritura, cuánto se vigila el destino antes de contarlo como intento. Por defecto 2 s.</summary>
    public TimeSpan DeviceProbeWindow { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Con el dispositivo ocupado con otra cosa, cuánto espera el fichero antes de volver a la cola. Por defecto 3 s.</summary>
    public TimeSpan BusyPause { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Durante esa vigilancia, cada cuánto se le pregunta. Por defecto 200 ms.</summary>
    public TimeSpan DeviceProbeEvery { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Cuánto puede tardar un destino en contestar a una escritura antes de avisar de que va lento. Por defecto 10 s.</summary>
    public TimeSpan SlowAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Lo mínimo entre dos guardados de la sesión: lo que se puede perder con un apagón. Por defecto 1 s.</summary>
    public TimeSpan JournalDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Cada cuánto se mira el espacio libre de cada destino, también parado: otro programa puede llenarlo o vaciarlo. Por defecto 5 s.</summary>
    public TimeSpan FreeSpaceInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Tras una sonda de destino colgada, cuánto se espera antes de volver a sondearlo. Por defecto 10 s.</summary>
    public TimeSpan ProbeBackoff { get; init; } = TimeSpan.FromSeconds(10);
}
