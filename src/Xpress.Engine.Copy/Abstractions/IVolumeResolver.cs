using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Dice a qué volumen de origen pertenece una ruta. Todo lo que se lee de un mismo volumen pasa por
/// un único lector, así que esto decide qué lecturas comparten lector. Se puede sustituir con
/// <see cref="EngineServices.VolumeResolver"/> (por ejemplo, si el cliente sabe que dos carpetas
/// están en el mismo disco físico).
/// </summary>
public interface IVolumeResolver
{
    /// <summary>
    /// Una foto de los volúmenes para resolver muchas rutas seguidas (al planificar una tirada).
    /// La de serie lee los puntos de montaje una sola vez por foto.
    /// </summary>
    IVolumeMap Snapshot();
}

/// <summary>Resuelve rutas a volúmenes con una foto tomada por <see cref="IVolumeResolver.Snapshot"/>.</summary>
public interface IVolumeMap
{
    /// <summary>El volumen de una ruta completa (por ejemplo <c>D:\</c> o un punto de montaje).</summary>
    string VolumeOf(string fullPath);
}

/// <summary>
/// La pieza de serie: en Windows, la raíz de la ruta (<c>D:\</c>, <c>\\servidor\carpeta\</c>); en
/// macOS y Linux, el punto de montaje más largo que la contiene.
/// </summary>
public sealed class MountVolumeResolver : IVolumeResolver
{
    /// <summary>La instancia única: no tiene estado.</summary>
    public static MountVolumeResolver Instance { get; } = new();

    private MountVolumeResolver()
    {
    }

    public IVolumeMap Snapshot() => new Map(Volumes.Mounts());

    private sealed class Map(IReadOnlyList<string> mounts) : IVolumeMap
    {
        public string VolumeOf(string fullPath) => Volumes.Of(fullPath, mounts);
    }
}
