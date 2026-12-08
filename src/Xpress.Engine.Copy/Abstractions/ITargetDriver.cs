namespace Xpress.Engine.Copy;

/// <summary>
/// Cómo se habla con el dispositivo de un destino: comprobar que está, leer y dejar la marca de
/// sesión, el espacio libre, el tamaño y la fecha de lo que ya hay, y escribir cada fichero en su
/// parcial (<c>.xpart</c>) para renombrarlo al final. El de serie es <see cref="FileSystemTargetDriver"/>
/// (una carpeta del sistema); un teléfono por MTP o un PC remoto traerán el suyo.
/// <para>Un driver por destino, con su propia <see cref="Root"/>. Todas las rutas que recibe son
/// relativas a la raíz y van con <c>/</c>; nunca salen de ella. El engine nunca le pide crear la raíz.</para>
/// <para>El engine lo llama siempre fuera de su candado y, las sondas, con plazo: una llamada colgada
/// no lo bloquea. Un error de un fichero es una excepción (<see cref="EngineErrors.Reason"/> para dar
/// el motivo); si además el dispositivo ya no está (<see cref="RootExists"/> es false), el destino
/// pasa a desconectado sin gastar reintentos.</para>
/// </summary>
public interface ITargetDriver
{
    /// <summary>
    /// La raíz del destino: una ruta absoluta que lo identifica. El engine la usa como clave (rutas de
    /// destino, eventos, diario) y no la abre por su cuenta salvo que el driver declare
    /// <see cref="TargetDriverCapabilities.FileSystem"/>.
    /// </summary>
    string Root { get; }

    /// <summary>Lo que sabe hacer. No cambia mientras el driver vive.</summary>
    TargetDriverCapabilities Capabilities { get; }

    /// <summary>¿Está el dispositivo? Si no, el destino se da por desconectado.</summary>
    bool RootExists();

    /// <summary>
    /// ¿Responde? Está y se puede leer. Uno que se acaba de desconectar puede seguir «existiendo» un
    /// momento, pero ya no responde.
    /// </summary>
    bool Responds();

    /// <summary>Espacio libre en bytes, o null si no se sabe (entonces no se comprueba).</summary>
    long? FreeSpace();

    /// <summary>
    /// Tamaño y fecha de muchos ficheros a la vez (para omitir idénticos y reconocer el dispositivo).
    /// Devuelve uno por ruta, en el mismo orden: null si no existe o no es un fichero.
    /// </summary>
    IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths);

    /// <summary>
    /// Crea las carpetas que falten (nunca la raíz) y abre el parcial de <see cref="TargetPartRequest.Path"/>.
    /// Si el parcial de siempre no se puede usar (quedó dañado o retenido de un intento anterior),
    /// puede escribir en otro y avisar con <paramref name="abandoned"/> de la ruta del que dejó.
    /// </summary>
    ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null);

    /// <summary>Borra un parcial que quedó de antes. Devuelve si ya no está. Nunca lanza.</summary>
    bool DeletePart(string path);

    /// <summary>El id de sesión de la marca del dispositivo, o null si no hay marca legible. Nunca lanza.</summary>
    Guid? ReadMarker();

    /// <summary>Deja (o reescribe) la marca de sesión en la raíz.</summary>
    void WriteMarker(Guid sessionId);

    /// <summary>Quita la marca de sesión, si está.</summary>
    void DeleteMarker();
}

/// <summary>
/// Un parcial abierto: se escribe a trozos, en orden, y al final se completa (verificar, fecha y
/// renombrar al nombre final) o se aborta. Un fichero con su nombre final siempre está completo.
/// </summary>
public interface ITargetPart
{
    /// <summary>La ruta del parcial, relativa a la raíz.</summary>
    string Path { get; }

    /// <summary>
    /// Escribe un bloque en <paramref name="offset"/>. El engine escribe cada fichero en orden, sin
    /// huecos ni solapes, y una escritura tras otra. El bloque es del engine: se puede usar hasta
    /// que la escritura vuelve, nunca después.
    /// </summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken);

    /// <summary>
    /// Todo escrito: vuelca, verifica según <see cref="TargetPartRequest.Verify"/>, pone la fecha
    /// (si sabe) y renombra al nombre final, reemplazando el que hubiera.
    /// </summary>
    ValueTask CompleteAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Opcional: todo lo de <see cref="CompleteAsync"/> menos renombrar (volcar, cerrar, verificar y
    /// poner la fecha). Con varios ficheros pequeños a la vez (<see cref="TargetConfig.SmallFileWriters"/>),
    /// el engine lo llama sin esperar a los anteriores y luego, en el orden de la cola,
    /// <see cref="CompleteAsync"/>, que ya solo renombra. Por defecto no hace nada.
    /// </summary>
    ValueTask SealAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Cancelado o fallido: descarta el parcial. Devuelve si quedó borrado (si no, el engine lo
    /// borra cuando el dispositivo vuelva). Nunca lanza.
    /// </summary>
    ValueTask<bool> AbortAsync();
}

/// <summary>Lo que hay que escribir: dónde, cuánto y cómo.</summary>
/// <param name="Path">La ruta final del fichero, relativa a la raíz y con <c>/</c>.</param>
/// <param name="Length">Su tamaño final. Un driver que lo declara al abrir (MTP) lo puede usar ya.</param>
/// <param name="LastWriteUtc">La fecha del origen, para ponérsela al final.</param>
/// <param name="WriteMode">El modo de escritura efectivo del destino.</param>
/// <param name="Verify">Qué comprobar antes de renombrar.</param>
public sealed record TargetPartRequest(string Path, long Length, DateTime LastWriteUtc, WriteMode WriteMode, VerifyMode Verify);

/// <summary>Tamaño y fecha de un fichero del dispositivo.</summary>
public readonly record struct TargetFileStat(long Length, DateTime LastWriteUtc);

/// <summary>
/// Lo que sabe hacer un driver. Una configuración que pide algo que no sabe se rechaza al añadir
/// el destino (<see cref="CopyEngine.AddTarget(ITargetDriver, TargetConfig?, DeviceIdentity?)"/>),
/// con un error claro: el engine nunca lo cambia por su cuenta.
/// </summary>
public sealed record TargetDriverCapabilities
{
    /// <summary>Lo del disco de serie: todo.</summary>
    public static TargetDriverCapabilities FileSystemDefaults { get; } = new()
    {
        WritesInChunks = true,
        WritesAtOffset = true,
        Renames = true,
        SetsDate = true,
        Unbuffered = true,
        FileSystem = true,
        ManyOpenFiles = true,
    };

    /// <summary>
    /// Escribe un fichero a trozos, según llegan. El engine siempre escribe así: un driver que no
    /// sabe no se puede usar.
    /// </summary>
    public bool WritesInChunks { get; init; } = true;

    /// <summary>
    /// Escribe en una posición cualquiera de un fichero ya empezado (no solo a continuación). Lo
    /// necesitará reanudar desde un punto de control; MTP estándar no sabe.
    /// </summary>
    public bool WritesAtOffset { get; init; }

    /// <summary>
    /// Escribe en un parcial y lo renombra al final. Sin esto no se puede copiar de forma segura:
    /// el destino se rechaza.
    /// </summary>
    public bool Renames { get; init; } = true;

    /// <summary>
    /// Guarda la fecha del origen. Si no, «omitir idénticos» por tamaño y fecha nunca encuentra
    /// iguales: el cliente elige otra regla para ese destino.
    /// </summary>
    public bool SetsDate { get; init; }

    /// <summary>Sabe escribir sin la caché del sistema (<see cref="WriteMode.Unbuffered"/>).</summary>
    public bool Unbuffered { get; init; }

    /// <summary>
    /// La raíz es una carpeta del sistema de ficheros de este equipo. El explorador, su índice, mover,
    /// quitar tirando y los modos que borran (Diferencias, Espejo, Sincronizar) la usan directamente;
    /// sin esto, no están disponibles para ese destino.
    /// </summary>
    public bool FileSystem { get; init; }

    /// <summary>
    /// Admite varios ficheros abiertos a la vez (para <see cref="TargetConfig.SmallFileWriters"/> &gt; 1).
    /// Un driver como MTP, no.
    /// </summary>
    public bool ManyOpenFiles { get; init; }
}
