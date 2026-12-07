using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Tests;

/// <summary>Volúmenes de mentira: una función decide el volumen de cada ruta (simula varios discos).</summary>
internal sealed class FakeVolumes(Func<string, string> volumeOf) : IVolumeResolver, IVolumeMap
{
    public IVolumeMap Snapshot() => this;

    public string VolumeOf(string fullPath) => volumeOf(fullPath);
}

/// <summary>
/// Sonda de dispositivos que permite «desenchufar» un destino sin mover su carpeta (Windows no deja
/// mover una carpeta con ficheros abiertos). Lo que no se desenchufa se mira en el disco de verdad.
/// </summary>
internal sealed class FakeDeviceProbe : IDeviceProbe
{
    private readonly ConcurrentDictionary<Target, Func<bool>> _unplugged = new();

    /// <summary>Mientras <paramref name="unplugged"/> diga true, el dispositivo de ese destino no está.</summary>
    public void Unplug(Target target, Func<bool> unplugged) => _unplugged[target] = unplugged;

    private bool IsUnplugged(Target target) => _unplugged.TryGetValue(target, out var f) && f();

    public bool RootExists(Target target) => !IsUnplugged(target) && FileSystemDeviceProbe.Instance.RootExists(target);

    public bool Responds(Target target) => !IsUnplugged(target) && FileSystemDeviceProbe.Instance.Responds(target);
}
