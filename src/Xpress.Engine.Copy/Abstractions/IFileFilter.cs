namespace Xpress.Engine.Copy;

/// <summary>
/// Decide qué se recorre al expandir una carpeta tirada. Un fichero tirado suelto siempre se copia:
/// el filtro solo mira lo que hay dentro de las carpetas. Se puede sustituir con
/// <see cref="EngineServices.FileFilter"/>.
/// </summary>
public interface IFileFilter
{
    /// <summary>¿Se entra en esta subcarpeta?</summary>
    bool IncludeFolder(string fullPath, FileAttributes attributes);

    /// <summary>¿Se copia este fichero?</summary>
    bool IncludeFile(string fullPath, FileAttributes attributes, long length);
}

/// <summary>
/// La pieza de serie: se salta lo oculto y lo de sistema (<c>Thumbs.db</c>, <c>desktop.ini</c>,
/// <c>.DS_Store</c>…), ficheros y carpetas.
/// </summary>
public sealed class HiddenAndSystemFilter : IFileFilter
{
    private const FileAttributes Skipped = FileAttributes.Hidden | FileAttributes.System;

    /// <summary>La instancia única: no tiene estado.</summary>
    public static HiddenAndSystemFilter Instance { get; } = new();

    private HiddenAndSystemFilter()
    {
    }

    public bool IncludeFolder(string fullPath, FileAttributes attributes) => (attributes & Skipped) == 0;

    public bool IncludeFile(string fullPath, FileAttributes attributes, long length) => (attributes & Skipped) == 0;
}
