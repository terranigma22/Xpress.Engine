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
    /// de los lectores): lo movido en estos últimos segundos, repartido en
    /// <see cref="SpeedSamples"/> muestras. Por defecto 3 s. La media de la sesión
    /// (<see cref="TargetSnapshot.BytesPerSecond"/>) no cambia: es la de las estadísticas y la ETA.
    /// </summary>
    public TimeSpan SpeedWindow { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Muestras de la velocidad del momento: la ventana (<see cref="SpeedWindow"/>) se parte en
    /// muestras iguales y la velocidad es la media de las ya cerradas, como en el Copier. Por
    /// defecto 3 (de 1 s con la ventana de 3 s): el número se actualiza al cerrar cada muestra, no
    /// con cada pulso de telemetría. Antes de cerrar la primera se usa la muestra abierta, así que
    /// no hay rampa al empezar.
    /// </summary>
    public int SpeedSamples { get; init; } = 3;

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

    /// <summary>
    /// Idioma de los textos del engine: razones de los eventos, resultados y mensajes de excepción.
    /// Hay inglés y español (<c>es</c>); otra cultura usa la más cercana o el inglés. Por defecto
    /// (null), inglés, sea cual sea el idioma del sistema. Los eventos llevan además un
    /// <see cref="ReasonCode"/> estable para traducir por cuenta propia. Lo que se valida sin engine
    /// (constructores de <see cref="Structure"/>, <see cref="MemoryPresets.Label(MemoryPreset)"/>) sigue
    /// <see cref="System.Globalization.CultureInfo.CurrentUICulture"/>, como la BCL. Una app con
    /// <c>InvariantGlobalization</c> necesita <c>PredefinedCulturesOnly=false</c> para crear <c>es</c>.
    /// </summary>
    public System.Globalization.CultureInfo? Culture { get; init; }
}
