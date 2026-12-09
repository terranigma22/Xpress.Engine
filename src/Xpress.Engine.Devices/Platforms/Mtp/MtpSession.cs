namespace Xpress.Engine.Devices.Platforms.Mtp;

/// <summary>
/// Abre teléfonos para escribir en ellos. En Windows es <see cref="WindowsWpd"/>; en los tests, uno
/// falso en memoria.
/// </summary>
internal interface IMtpConnector
{
    /// <summary>Abre el dispositivo para leer y escribir. Lanza si no se puede.</summary>
    IMtpSession Open(string pnpId);
}

/// <summary>
/// Una conexión abierta con un teléfono. MTP hace una operación a la vez: quien la usa
/// (MtpPhone) nunca la llama desde dos hilos a la vez. Todas las llamadas son
/// bloqueantes y pueden tardar; un error es una excepción.
/// </summary>
internal interface IMtpSession : IDisposable
{
    /// <summary>Los objetos de una carpeta (o de un almacenamiento).</summary>
    IReadOnlyList<MtpEntry> Children(string parentId);

    /// <summary>Crea una carpeta y devuelve su id.</summary>
    string CreateFolder(string parentId, string name);

    /// <summary>
    /// Empieza a subir un fichero con su tamaño final declarado. El objeto solo aparece al confirmar
    /// la subida con todo lo declarado.
    /// </summary>
    IMtpUpload CreateFile(string parentId, string name, long length, DateTime lastWriteUtc);

    /// <summary>Cambia el nombre de un objeto. El teléfono puede darle otro id: hay que volver a buscarlo.</summary>
    void Rename(string objectId, string name);

    /// <summary>Borra un objeto.</summary>
    void Delete(string objectId);

    /// <summary>Lee un fichero pequeño entero (la marca de sesión), hasta <paramref name="max"/> bytes.</summary>
    byte[] Read(string objectId, int max);

    /// <summary>Suelta la operación en curso (un teléfono colgado). Se puede llamar desde otro hilo.</summary>
    void Cancel();
}

/// <summary>Una subida abierta: datos en orden y, al final, confirmar o descartar.</summary>
internal interface IMtpUpload : IDisposable
{
    /// <summary>Tamaño de escritura que prefiere el teléfono (0 si no lo dijo).</summary>
    int OptimalBufferSize { get; }

    /// <summary>Escribe todo <paramref name="data"/> a continuación de lo ya escrito.</summary>
    void Write(ReadOnlySpan<byte> data);

    /// <summary>Confirma: el objeto aparece en el teléfono.</summary>
    void Commit();

    /// <summary>Descarta la subida: el teléfono no guarda el objeto (si el teléfono cumple).</summary>
    void Revert();
}

/// <summary>Un objeto de una carpeta del teléfono.</summary>
/// <param name="Id">Id del objeto en esta conexión.</param>
/// <param name="Name">Nombre del fichero o la carpeta.</param>
/// <param name="IsFolder">Carpeta (o almacenamiento) en vez de fichero.</param>
/// <param name="Length">Tamaño en bytes (0 en carpetas).</param>
/// <param name="LastWriteUtc">Fecha de modificación, si el teléfono la da.</param>
internal sealed record MtpEntry(string Id, string Name, bool IsFolder, long Length, DateTime? LastWriteUtc);
