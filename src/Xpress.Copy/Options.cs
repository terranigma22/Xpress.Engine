namespace Xpress.Copy;

/// <summary>Tamaños legibles: <c>7.MB()</c>, <c>1.GB()</c>.</summary>
public static class SizeExtensions
{
    public static long KB(this int value) => value * 1024L;
    public static long MB(this int value) => value * 1024L * 1024L;
    public static long GB(this int value) => value * 1024L * 1024L * 1024L;
}

/// <summary>Opciones globales del engine. Todo tiene un valor por defecto pensado para PCs modestos.</summary>
public sealed record EngineOptions
{
    /// <summary>RAM total para el reparto compartido (todos los orígenes). Por defecto 512 MB.</summary>
    public long SharedRam { get; init; } = 512.MB();

    /// <summary>
    /// Tamaño de trozo de los lectores compartidos (uno por volumen de origen). Es el mismo para
    /// todos sus destinos compartidos. Por defecto 7 MB, como Xpress.
    /// </summary>
    public long SharedChunk { get; init; } = 7.MB();

    /// <summary>RAM que siempre queda libre para el sistema. Por defecto 1 GB.</summary>
    public long KeepFreeRam { get; init; } = 1.GB();

    /// <summary>Cómo saber la RAM libre del sistema. <c>null</c> desactiva la reserva.</summary>
    public IMemoryProbe? MemoryProbe { get; init; } = Xpress.Copy.MemoryProbe.Default;

    /// <summary>Cada cuánto se recalculan velocidad y ETA.</summary>
    public TimeSpan TelemetryInterval { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>Cómo lee un destino: compartiendo el lector del origen o con un lector propio.</summary>
public abstract record ReadStrategy;

/// <summary>Lee del lector compartido del origen. El tamaño de trozo lo fija el origen.</summary>
/// <param name="MaxLag">Retraso máximo de este destino respecto al lector antes de esperar.</param>
public sealed record SharedRead(long MaxLag) : ReadStrategy;

/// <summary>Lee el origen por su cuenta, con su propio trozo y su propio tope de RAM.</summary>
public sealed record IsolatedRead(long Chunk, long MaxRam) : ReadStrategy;

/// <summary>Atajos para crear estrategias de lectura con valores por defecto.</summary>
public static class Read
{
    /// <summary>Lectura compartida. Retraso máximo por defecto: 64 MB.</summary>
    public static SharedRead Shared(long? maxLag = null) => new(maxLag ?? 64.MB());

    /// <summary>Lectura aislada. Por defecto trozo de 2 MB y 200 MB de RAM, como Xpress.</summary>
    public static IsolatedRead Isolated(long? chunk = null, long? maxRam = null) =>
        new(chunk ?? 2.MB(), maxRam ?? 200.MB());
}

public enum WriteMode
{
    /// <summary>Con caché del sistema. Funciona en cualquier destino.</summary>
    Buffered,
    /// <summary>Cada escritura va al dispositivo antes de continuar. Más lento, más seguro.</summary>
    WriteThrough,
}

public enum VerifyMode
{
    None,
    /// <summary>Comprueba que el tamaño final coincide con el origen.</summary>
    Size,
}

/// <summary>Configuración de un destino. Solo se escribe lo que se quiere cambiar.</summary>
public sealed record TargetConfig
{
    public ReadStrategy Read { get; init; } = Xpress.Copy.Read.Shared();
    public WriteMode WriteMode { get; init; } = WriteMode.Buffered;
    public VerifyMode Verify { get; init; } = VerifyMode.Size;

    /// <summary>
    /// Escribe en la raíz del dispositivo un fichero oculto con el id de la sesión mientras tenga
    /// trabajo pendiente, para reconocerlo con certeza si se desconecta y vuelve (aunque cambie de
    /// ruta). Se borra al terminar. Activada por defecto.
    /// </summary>
    public bool SessionMarker { get; init; } = true;
}

public enum Structure
{
    /// <summary>Se copia la carpeta seleccionada con todo su contenido.</summary>
    KeepFolder,
    /// <summary>Solo los ficheros, todos en la raíz del destino.</summary>
    FilesOnly,
}

/// <summary>Opciones de un trabajo de copia.</summary>
public sealed record CopyOptions
{
    public Structure Structure { get; init; } = Structure.KeepFolder;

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
