namespace Xpress.Engine.Copy;

/// <summary>
/// Comprueba si el dispositivo de un destino está. Con esto el engine decide que un destino se
/// desconectó (y espera sin gastar reintentos) o que volvió. Se puede sustituir con
/// <see cref="EngineServices.DeviceProbe"/>. El engine siempre la llama con un plazo: una sonda
/// colgada no lo bloquea.
/// </summary>
public interface IDeviceProbe
{
    /// <summary>¿Existe la raíz del destino? Si no, el dispositivo no está.</summary>
    bool RootExists(Target target);

    /// <summary>
    /// ¿Responde el dispositivo? La raíz existe y se puede leer. Uno que se acaba de desconectar
    /// puede seguir «existiendo» un momento, pero ya no deja leerla.
    /// </summary>
    bool Responds(Target target);
}

/// <summary>La pieza de serie: mira la raíz del destino en el sistema de ficheros.</summary>
public sealed class FileSystemDeviceProbe : IDeviceProbe
{
    /// <summary>La instancia única: no tiene estado.</summary>
    public static FileSystemDeviceProbe Instance { get; } = new();

    private FileSystemDeviceProbe()
    {
    }

    public bool RootExists(Target target) => Directory.Exists(target.Root);

    public bool Responds(Target target)
    {
        if (!RootExists(target)) return false;
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(target.Root).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e is UnauthorizedAccessException;   // sin permiso para listar, pero está
        }
    }
}
