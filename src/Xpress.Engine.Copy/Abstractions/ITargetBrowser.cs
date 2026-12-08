namespace Xpress.Engine.Copy;

/// <summary>Un fichero o carpeta del dispositivo, tal como lo cuenta un <see cref="ITargetBrowser"/>.</summary>
/// <param name="Path">Ruta dentro del destino, con <c>/</c>.</param>
/// <param name="IsFolder">Es una carpeta.</param>
/// <param name="Length">Tamaño en bytes (0 en carpetas).</param>
/// <param name="LastWriteUtc">Fecha de modificación.</param>
/// <param name="Hidden">Oculto o de sistema (el explorador no lo enseña, pero se borra con su carpeta).</param>
public sealed record TargetEntry(string Path, bool IsFolder, long Length, DateTime LastWriteUtc, bool Hidden = false);

/// <summary>
/// Lo que necesita el explorador de un destino cuyo driver no es una carpeta de este equipo (sin
/// <see cref="TargetDriverCapabilities.FileSystem"/>): mirar, crear carpetas, renombrar y borrar.
/// Lo implementa el mismo driver; si no, el explorador no entra en ese destino.
/// <para>Como en <see cref="ITargetDriver"/>, las rutas son relativas a la raíz, con <c>/</c>, y
/// nunca salen de ella; «» es la raíz, que nunca se renombra ni se borra. El engine lo llama fuera de
/// su candado. Sin memoria ni vigilancia: el explorador lo vuelve a leer de vez en cuando.</para>
/// </summary>
public interface ITargetBrowser
{
    /// <summary>
    /// Lo que hay en una carpeta (con <paramref name="recursive"/>, también en todas las de dentro),
    /// sin la marca de sesión. Sin <paramref name="hidden"/>, sin ocultos ni de sistema. Null si la
    /// carpeta no existe.
    /// </summary>
    IReadOnlyList<TargetEntry>? List(string folder, bool recursive = false, bool hidden = false);

    /// <summary>Ese fichero o carpeta, o null si no existe.</summary>
    TargetEntry? Entry(string path);

    /// <summary>Bytes libres y capacidad del dispositivo, o null si no se sabe.</summary>
    (long Free, long Total)? Space();

    /// <summary>Crea la carpeta (su carpeta de arriba ya existe).</summary>
    void CreateFolder(string path);

    /// <summary>Renombra un fichero o carpeta dentro de la misma carpeta.</summary>
    void Move(string from, string to);

    /// <summary>Borra un fichero, o una carpeta con todo lo que quede dentro.</summary>
    void Delete(string path);
}
