namespace Xpress.Engine.Copy;

/// <summary>Tamaños legibles: <c>7.MB()</c>, <c>1.GB()</c>.</summary>
public static class SizeExtensions
{
    public static long KB(this int value) => value * 1024L;
    public static long MB(this int value) => value * 1024L * 1024L;
    public static long GB(this int value) => value * 1024L * 1024L * 1024L;
}

/// <summary>
/// Qué hace el lector compartido cuando un destino va lento a mitad de fichero.
/// </summary>
public enum MemoryMode
{
    /// <summary>
    /// El lector no espera a ningún destino: la cola de cada uno no tiene tope y solo limita el
    /// presupuesto compartido. Los rápidos se adelantan; la RAM puede subir hasta el presupuesto.
    /// Es el comportamiento anterior.
    /// </summary>
    Throughput,

    /// <summary>
    /// Como el Copier: cada destino tiene una cola acotada por fichero. Si el fichero cabe en la RAM
    /// libre (y <see cref="EngineOptions.LimitRam"/> está apagado) se encola entero y el lector no
    /// espera a ese destino; si no cabe, o se limita la RAM, la cola es
    /// <see cref="EngineOptions.ProcessRam"/> + <see cref="EngineOptions.ExtraRam"/> y el lector se
    /// para en el destino más lento de ese fichero. La RAM es predecible. Es el modo por defecto.
    /// </summary>
    Bounded,
}

/// <summary>Opciones globales del engine. Todo tiene un valor por defecto pensado para PCs modestos.</summary>
public sealed record EngineOptions
{
    /// <summary>
    /// RAM para el reparto compartido (todos los orígenes): los bloques leídos que esperan a que
    /// cada destino los escriba. Es un techo explícito, no una medición. <c>null</c> (por defecto)
    /// significa automático: la RAM total que ve el runtime menos <see cref="KeepFreeRam"/>. Se fija
    /// al crear el engine; para cambiarlo hay que crear otro.
    /// </summary>
    public long? SharedRam { get; init; }

    /// <summary>
    /// Nivel de memoria con el que se crea el engine. <see cref="MemoryPreset.Basic"/> e
    /// <see cref="MemoryPreset.Balanced"/> mandan sobre <see cref="SharedRam"/>,
    /// <see cref="MemoryMode"/>, <see cref="ProcessRam"/>, <see cref="ExtraRam"/>,
    /// <see cref="KeepFreeRam"/> y <see cref="LimitRam"/>: el engine los resuelve para la RAM del
    /// equipo. <see cref="MemoryPreset.Advanced"/> (por defecto) usa los valores explícitos de esta
    /// clase, como siempre.
    /// </summary>
    public MemoryPreset Preset { get; init; } = MemoryPreset.Advanced;

    /// <summary>
    /// Qué hace el lector con un destino lento a mitad de fichero (<see cref="MemoryMode"/>). Por
    /// defecto <see cref="MemoryMode.Bounded"/>, como el Copier: cola acotada y RAM predecible.
    /// Con <see cref="MemoryMode.Throughput"/> los destinos rápidos se adelantan y la RAM puede
    /// subir hasta <see cref="SharedRam"/>.
    /// </summary>
    public MemoryMode MemoryMode { get; init; } = MemoryMode.Bounded;

    /// <summary>
    /// Tamaño de trozo de los lectores compartidos (uno por volumen de origen). Es el mismo para
    /// todos sus destinos compartidos. Por defecto 7 MB, como Xpress.
    /// </summary>
    public long SharedChunk { get; init; } = 7.MB();

    /// <summary>
    /// «Memoria RAM libre» del Copier: RAM del sistema que la copia nunca ocupa. Si la libre baja de
    /// aquí, los lectores se paran hasta que suba. Por defecto 1 GB. Se puede cambiar en marcha
    /// (<see cref="CopyEngine.KeepFreeRam"/>).
    /// </summary>
    public long KeepFreeRam { get; init; } = 1.GB();

    /// <summary>Cómo saber la RAM libre del sistema. <c>null</c> desactiva la reserva.</summary>
    public IMemoryProbe? MemoryProbe { get; init; } = Xpress.Engine.Copy.MemoryProbe.Default;

    /// <summary>
    /// Vigilar con el sistema las carpetas que se miran con <see cref="Target.Watch"/> (FileSystemWatcher
    /// en Windows, macOS y Linux), para leerlas solo cuando cambian. Por defecto sí. Desactivado,
    /// <see cref="FolderWatch.IsWatching"/> es siempre false y quien las muestra las vuelve a leer de vez en cuando.
    /// </summary>
    public bool WatchFolders { get; init; } = true;

    /// <summary>
    /// Memoria del explorador: lo leído de cada carpeta de un destino se guarda, y lo ya visitado se
    /// muestra al instante (y se relee detrás). También lee por adelantado las subcarpetas de lo que se
    /// mira, para saber cuántos elementos tienen antes de entrar. Por defecto sí. Desactivado, cada
    /// <see cref="Target.Browse"/> lee el disco.
    /// </summary>
    public bool ExplorerCache { get; init; } = true;

    /// <summary>
    /// Con <see cref="ExplorerCache"/>: cuántas carpetas se recuerdan como mucho por dispositivo. Al
    /// pasarse, se olvidan las leídas hace más tiempo (nunca la raíz). Por defecto 20 000.
    /// </summary>
    public int ExplorerCacheMaxFolders { get; init; } = 20_000;

    /// <summary>
    /// Con <see cref="ExplorerCache"/>: anotar en el historial (<see cref="HistoryEvent.Deleted"/>, con
    /// motivo «Borrado fuera de la app») los ficheros que desaparecen del dispositivo sin que los borre
    /// el engine: desde el Finder, el Explorador o el propio teléfono. Se notan al releer una carpeta
    /// (la vigilada que se está mirando o cualquiera que se vuelva a visitar), nunca recorriendo el
    /// dispositivo entero por detrás. Lo que pasa con el dispositivo desconectado o el engine cerrado
    /// no se puede saber. Por defecto sí.
    /// </summary>
    public bool RecordOutsideDeletes { get; init; } = true;

    /// <summary>
    /// Con <see cref="ExplorerCache"/>: anotar en el historial (<see cref="HistoryEvent.Copied"/>, con
    /// motivo «Copiado fuera de la app») los ficheros que aparecen en una carpeta del destino sin que
    /// los copie el engine: desde el Finder, el Explorador o el propio teléfono. Se anotan cuando dejan
    /// de crecer, con su tamaño final; un renombrado no cuenta. Por defecto sí.
    /// </summary>
    public bool RecordOutsideCopies { get; init; } = true;

    /// <summary>
    /// Con <see cref="RecordOutsideCopies"/>: lo copiado desde fuera más pequeño que esto no se anota,
    /// para no llenar el día de miniaturas y cachés que crean los teléfonos. Por defecto 1 MB.
    /// </summary>
    public long OutsideCopyMinBytes { get; init; } = 1024 * 1024;

    /// <summary>Cada cuánto se recalculan velocidad y ETA.</summary>
    public TimeSpan TelemetryInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Ventana de la velocidad del momento (<see cref="TargetSnapshot.CurrentBytesPerSecond"/> y la
    /// de los lectores): lo movido en estos últimos segundos. Por defecto 3 s. La media de la sesión
    /// (<see cref="TargetSnapshot.BytesPerSecond"/>) no cambia: es la de las estadísticas y la ETA.
    /// </summary>
    public TimeSpan SpeedWindow { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Copiar ficheros vacíos (0 bytes). Por defecto no, como el Copier: suelen ser restos o
    /// marcadores. No se descartan en silencio: cada uno se omite con el motivo «fichero vacío».
    /// </summary>
    public bool CopyEmptyFiles { get; init; }

    /// <summary>
    /// «Limitar RAM», como la opción global del Copier. Desactivada (por defecto), un fichero que
    /// cabe en la RAM libre se encola entero y el lector no se para por el destino; si no cabe, la
    /// cola ya se acota a <see cref="ProcessRam"/> + <see cref="ExtraRam"/>. Activada, ese tope es
    /// duro también a mitad de fichero: ningún destino pasa nunca de
    /// <see cref="ProcessRam"/> + <see cref="ExtraRam"/> y el lector espera a los destinos a los que
    /// está tirando. Gasta menos RAM, pero el lento frena más.
    /// </summary>
    public bool LimitRam { get; init; }

    /// <summary>
    /// «Memoria RAM por proceso» del Copier (512 MB por defecto): lo que un destino compartido puede
    /// tener leído y sin escribir para aceptar un fichero nuevo. Con <see cref="LimitRam"/> es además
    /// su tope duro. Un <see cref="SharedRead.MaxRam"/> del destino manda sobre este valor; el único
    /// techo global es <see cref="SharedRam"/>.
    /// </summary>
    public long ProcessRam { get; init; } = 512L * 1024 * 1024;

    /// <summary>
    /// «Memoria RAM extra por proceso» del Copier (256 MB por defecto), «para aceptar ficheros»: un
    /// destino algo por encima de <see cref="ProcessRam"/>, pero dentro de este margen, se suma a la
    /// lectura que ya van a hacer otros, en vez de esperar a que se le vuelva a leer el fichero.
    /// </summary>
    public long ExtraRam { get; init; } = 256L * 1024 * 1024;

    /// <summary>
    /// Diario de la sesión (<see cref="JournalSession"/>): si se indica, el engine guarda ahí lo que
    /// le queda por copiar cada vez que cambia (con un segundo de margen) y al cerrarse. Sin trabajo
    /// pendiente, lo borra. Tras un apagón, se lee con <see cref="JournalSession.Read"/> y se
    /// continúa con <see cref="CopyEngine.Restore"/>. Por defecto, ninguno.
    /// </summary>
    public string? JournalPath { get; init; }

    /// <summary>
    /// Carpeta del historial (<see cref="DayHistory"/>): si se indica, cada fichero copiado o fallido
    /// se anota ahí, un fichero por día, volcado al disco al momento. Se lee con
    /// <see cref="DayHistory.Read"/>. Por defecto, ninguno.
    /// </summary>
    public string? HistoryDir { get; init; }
}

/// <summary>Cómo lee un destino: compartiendo el lector del origen o con un lector propio.</summary>
public abstract record ReadStrategy;

/// <summary>Lee del lector compartido del origen. El tamaño de trozo lo fija el origen.</summary>
/// <param name="MaxRam">
/// RAM compartida que puede tener este destino esperando a ser escrita. Mientras la tenga ocupada,
/// el lector sigue leyendo para los demás destinos y a este le llega lo siguiente después. En
/// <see cref="MemoryMode.Bounded"/> además acota la cola del fichero que se está leyendo.
/// <c>null</c>: se usa <see cref="EngineOptions.ProcessRam"/>.
/// </param>
public sealed record SharedRead(long? MaxRam = null) : ReadStrategy;

/// <summary>Lee el origen por su cuenta, con su propio trozo y su propio tope de RAM.</summary>
public sealed record IsolatedRead(long Chunk, long MaxRam) : ReadStrategy;

/// <summary>Atajos para crear estrategias de lectura con valores por defecto.</summary>
public static class Read
{
    /// <summary>Lectura compartida. Por defecto, cada destino puede ocupar <see cref="EngineOptions.ProcessRam"/>.</summary>
    public static SharedRead Shared(long? maxRam = null) => new(maxRam);

    /// <summary>Lectura aislada. Por defecto trozo de 2 MB y 200 MB de RAM, como Xpress.</summary>
    public static IsolatedRead Isolated(long? chunk = null, long? maxRam = null) =>
        new(chunk ?? 2.MB(), maxRam ?? 200.MB());
}

/// <summary>
/// Cómo escribe un destino. Lo elige el cliente al configurar el dispositivo, como en el Copier
/// (que escribe sin búfer en los discos y con búfer en el resto).
/// </summary>
public enum WriteMode
{
    /// <summary>Con la caché de disco del sistema. Funciona en cualquier destino.</summary>
    Buffered,

    /// <summary>
    /// Sin la caché de disco del sistema: lo escrito no se queda también en la caché, que con muchos
    /// dispositivos a la vez compite con todo lo demás. Escribe en bloques alineados a
    /// 4096 bytes y al final recorta al tamaño real.
    /// Windows: FILE_FLAG_NO_BUFFERING · Linux: O_DIRECT · macOS: F_NOCACHE.
    /// </summary>
    Unbuffered,
}

public enum VerifyMode
{
    None,
    /// <summary>Comprueba que el tamaño final coincide con el origen.</summary>
    Size,
}

/// <summary>
/// Cuánto indexa un dispositivo para el explorador. El recorrido se hace de fondo y con pausas
/// mientras el destino escribe; nunca quita velocidad a la copia. Lo que se visita siempre se lee,
/// aunque esté por debajo de la profundidad: esto solo limita el recorrido anticipado.
/// </summary>
public enum IndexDepth
{
    /// <summary>No se indexa: cada visita lee el disco.</summary>
    Off = 0,

    /// <summary>Solo la raíz (el primer nivel visible). Por defecto.</summary>
    Root = 1,

    /// <summary>La raíz y un nivel más de carpetas.</summary>
    Two = 2,

    /// <summary>Todo el dispositivo, poco a poco. Solo se elige a mano.</summary>
    Full = -1,
}

/// <summary>Profundidad efectiva como niveles de carpeta (raíz = 0).</summary>
internal static class IndexDepthExtensions
{
    public static int MaxFolderDepth(this IndexDepth depth) => depth switch
    {
        IndexDepth.Root => 0,
        IndexDepth.Two => 1,
        IndexDepth.Full => int.MaxValue,
        _ => -1,
    };
}

/// <summary>Configuración de un destino. Solo se escribe lo que se quiere cambiar.</summary>
public sealed record TargetConfig
{
    public ReadStrategy Read { get; init; } = Xpress.Engine.Copy.Read.Shared();
    public WriteMode WriteMode { get; init; } = WriteMode.Buffered;
    public VerifyMode Verify { get; init; } = VerifyMode.Size;

    /// <summary>
    /// Cuánto indexa el explorador para este dispositivo. Por defecto solo la raíz; recorrer todo
    /// (<see cref="IndexDepth.Full"/>) es una decisión manual, porque recorre el dispositivo entero.
    /// </summary>
    public IndexDepth IndexDepth { get; init; } = IndexDepth.Root;

    /// <summary>
    /// Escribe en la raíz del dispositivo un fichero oculto con el id de la sesión mientras tenga
    /// trabajo pendiente, para reconocerlo con certeza si se desconecta y vuelve (aunque cambie de
    /// ruta). Se borra al terminar. Activada por defecto.
    /// </summary>
    public bool SessionMarker { get; init; } = true;
}

/// <summary>Modos de estructura de destino, los mismos del Copier de la suite.</summary>
public enum StructureMode
{
    /// <summary>«Estructura»: el camino completo desde la raíz del volumen de origen.</summary>
    Preserve,
    /// <summary>«Carpetas»: lo tirado con su organización; un fichero suelto conserva su carpeta.</summary>
    KeepFolder,
    /// <summary>«Ficheros»: todo suelto en la raíz del destino.</summary>
    OnlyFiles,
    /// <summary>«Carpeta personalizada»: como Carpetas, dentro de una carpeta con nombre propio.</summary>
    CustomFolder,
    /// <summary>«Sin estructura»: como Carpetas si se tiró una carpeta; suelto si se tiró un fichero.</summary>
    NoStructure,
    /// <summary>«Carpeta superior»: como Carpetas, con la carpeta que contenía a lo tirado por encima.</summary>
    TopFolder,
    /// <summary>
    /// Dentro de una carpeta del destino, como si se soltara en ella en un explorador: un fichero
    /// queda suelto en esa carpeta y una carpeta queda dentro con lo suyo.
    /// </summary>
    Inside,
}

/// <summary>
/// Dónde queda en el destino lo que se tira. El engine no sabe de dispositivos: el cliente elige la
/// estructura de cada destino (por ejemplo, una por categoría, como el Copier).
/// </summary>
public sealed record Structure
{
    public Structure(StructureMode mode, string? folder = null)
    {
        if (mode == StructureMode.CustomFolder && string.IsNullOrWhiteSpace(folder))
            throw new ArgumentException("La carpeta personalizada necesita un nombre.", nameof(folder));
        Mode = mode;
        // Inside admite la raíz del destino (carpeta vacía): soltar en la raíz, como en un explorador.
        Folder = mode is StructureMode.CustomFolder or StructureMode.Inside ? CheckFolder(folder ?? "", nameof(folder)) : null;
    }

    /// <summary>Una carpeta dentro del destino: relativa, sin «..» ni nombres inválidos. Vacía es la raíz.</summary>
    private static string CheckFolder(string folder, string param)
    {
        folder = folder.Trim();
        if (folder.Length > 0 && Path.IsPathRooted(folder))
            throw new ArgumentException($"Nombre de carpeta no válido: '{folder}'.", param);
        folder = folder.TrimEnd('/', '\\');
        if (folder.Length == 0) return "";
        if (Path.IsPathRooted(folder)
            || folder.Split('/', '\\').Any(p => p is ".." or "." or "" || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException($"Nombre de carpeta no válido: '{folder}'.", param);
        return folder.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }

    public StructureMode Mode { get; }

    /// <summary>Solo con <see cref="StructureMode.CustomFolder"/> e <see cref="StructureMode.Inside"/>: la carpeta (puede tener subcarpetas).</summary>
    public string? Folder { get; }

    /// <summary>
    /// Carpeta del destino dentro de la que se aplica la estructura (vacía: la raíz). Para soltar en
    /// una carpeta del explorador manteniendo la estructura configurada: ver <see cref="Within"/>.
    /// </summary>
    public string Base { get; private init; } = "";

    /// <summary>
    /// La misma estructura, aplicada dentro de una carpeta del destino. Con <c>""</c>, en la raíz.
    /// </summary>
    public Structure Within(string folder) => this with { Base = CheckFolder(folder, nameof(folder)) };

    public static Structure Preserve { get; } = new(StructureMode.Preserve);
    public static Structure KeepFolder { get; } = new(StructureMode.KeepFolder);
    public static Structure OnlyFiles { get; } = new(StructureMode.OnlyFiles);
    public static Structure NoStructure { get; } = new(StructureMode.NoStructure);
    public static Structure TopFolder { get; } = new(StructureMode.TopFolder);
    public static Structure Custom(string folder) => new(StructureMode.CustomFolder, folder);
    /// <summary>
    /// Soltar dentro de una carpeta del destino (ruta dentro de él), como en un explorador: un fichero
    /// queda suelto y una carpeta, con lo suyo. Con <c>""</c>, en la raíz.
    /// </summary>
    public static Structure Inside(string folder) => new(StructureMode.Inside, folder);

    public override string ToString()
    {
        var text = Folder is null ? Mode.ToString() : $"{Mode}({Folder})";
        return Base.Length == 0 ? text : $"{text} en {Base}";
    }
}

/// <summary>Opciones de un trabajo de copia.</summary>
/// <summary>Qué hace una tirada en cada destino.</summary>
public enum CopyMode
{
    /// <summary>Copia lo tirado; no borra nada.</summary>
    Copy,
    /// <summary>
    /// «Eliminar diferencias»: borra del destino lo que no está en lo tirado, sin copiar nada. Solo
    /// dentro de la carpeta que cada carpeta tirada ocupa en el destino.
    /// </summary>
    Differences,
    /// <summary>«Espejo»: borra lo que sobra y copia lo que falta o cambió. El destino queda igual que lo tirado.</summary>
    Mirror,
    /// <summary>
    /// «Sincronización»: como Espejo, pero un fichero con el mismo nombre y tamaño que está en otro
    /// sitio se mueve a su sitio en vez de copiarse otra vez.
    /// </summary>
    Sync,
}

public sealed record CopyOptions
{
    /// <summary>
    /// Copiar (por defecto) o dejar el destino igual que lo tirado (<see cref="CopyMode"/>). Los
    /// modos que borran solo tocan la carpeta de cada carpeta tirada; si esa carpeta sería la raíz del
    /// dispositivo (estructura «Ficheros», o tirar una unidad entera), ese destino se rechaza. Para
    /// ver antes lo que se hará: <see cref="CopyEngine.PlanSync"/>.
    /// </summary>
    public CopyMode Mode { get; init; } = CopyMode.Copy;

    /// <summary>
    /// Estructura de destino por defecto: «Sin estructura» (una carpeta tirada mantiene su carpeta;
    /// un fichero tirado queda suelto), lo más natural si el cliente no elige.
    /// </summary>
    public Structure Structure { get; init; } = Structure.NoStructure;

    /// <summary>
    /// Estructura de cada destino, si el cliente quiere una distinta por destino (por ejemplo, según
    /// sea un disco, una memoria o un celular). Si devuelve null se usa <see cref="Structure"/>.
    /// </summary>
    public Func<Target, Structure?>? StructureOf { get; init; }

    /// <summary>
    /// Fuerza «Ficheros» en esta tirada, sea cual sea la estructura (el clic derecho del Copier).
    /// Con Carpeta personalizada se respeta la carpeta: los ficheros quedan sueltos dentro de ella.
    /// </summary>
    public bool OnlyFiles { get; init; }

    /// <summary>Omite ficheros que ya están en el destino con el mismo tamaño y fecha.</summary>
    public bool SkipIdentical { get; init; } = true;

    /// <summary>Diferencia de fecha tolerada al comparar idénticos. Por defecto ±100 s, como Xpress.</summary>
    public TimeSpan IdenticalTolerance { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>Reintentos por fichero tras un error. Por defecto 2.</summary>
    public int Retries { get; init; } = 2;

    /// <summary>
    /// Espera antes de cada reintento (el último valor se repite). Por defecto 1 s y 3 s, para
    /// aguantar cortes breves, como una memoria USB que se reinicia.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
}
