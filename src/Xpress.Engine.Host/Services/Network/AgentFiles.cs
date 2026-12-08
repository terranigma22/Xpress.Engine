using System.Collections.Concurrent;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Lo que pide el otro equipo para empezar un fichero.</summary>
public sealed record AgentPartRequest(string Path, long Length, DateTime LastWriteUtc, VerifyMode Verify);

/// <summary>El parcial abierto, y los que hubo que dejar (si el de siempre no se podía usar).</summary>
public sealed record AgentPartOpened(Guid Id, string Path, IReadOnlyList<string> Abandoned);

/// <summary>Cómo está un disco de este equipo, para el que copia desde otro.</summary>
public sealed record AgentDeviceState(bool Exists, bool Responds, long? Free);

/// <summary>
/// El lado del agente al copiar desde otro equipo: escribe en los discos de este equipo con el
/// driver de carpetas de siempre (<see cref="FileSystemTargetDriver"/>), así que vale todo lo de
/// un disco local: <c>.xpart</c>, verificar, renombrar al final y la marca de sesión. Solo en
/// discos que este equipo enseña (un disco oculto aquí no existe para los demás), y nunca fuera de su raíz.
/// </summary>
public sealed class AgentFiles(DeviceCatalog devices)
{
    private static readonly TimeSpan IdlePart = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, OpenPart> _parts = new();

    /// <summary>El driver del disco de este equipo con ese id, o null si no lo enseña (oculto aquí, o no está).</summary>
    public FileSystemTargetDriver? Driver(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || deviceId.StartsWith("agent:", StringComparison.Ordinal)) return null;
        var device = devices.Cached().FirstOrDefault(d => d.Id == deviceId);
        return device is null || !device.Visible || !DevicePaths.IsFolder(device.Root) ? null : new FileSystemTargetDriver(device.Root);
    }

    /// <summary>¿Es una ruta relativa que no sale de la raíz?</summary>
    public static bool SafePath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && !Path.IsPathRooted(path)
        && !path.Contains('\\')
        && !path.Contains(':')
        && path.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));

    public AgentPartOpened Open(Guid peer, FileSystemTargetDriver driver, AgentPartRequest request)
    {
        DropIdle();
        var abandoned = new List<string>();
        var part = driver.OpenPart(new TargetPartRequest(request.Path, request.Length, request.LastWriteUtc, WriteMode.Buffered, request.Verify), abandoned.Add);
        var id = Guid.NewGuid();
        _parts[id] = new OpenPart(peer, part) { UsedUtc = DateTime.UtcNow };
        return new AgentPartOpened(id, part.Path, abandoned);
    }

    /// <summary>El parcial de ese equipo, o null.</summary>
    public ITargetPart? Part(Guid peer, Guid id)
    {
        if (!_parts.TryGetValue(id, out var open) || open.Peer != peer) return null;
        open.UsedUtc = DateTime.UtcNow;
        return open.Part;
    }

    /// <summary>Lo quita de los abiertos (completado o abortado).</summary>
    public ITargetPart? Close(Guid peer, Guid id) =>
        _parts.TryGetValue(id, out var open) && open.Peer == peer && _parts.TryRemove(id, out _) ? open.Part : null;

    // Un equipo que se fue a mitad de fichero no vuelve a por su parcial: se descarta.
    private void DropIdle()
    {
        var now = DateTime.UtcNow;
        foreach (var (id, open) in _parts)
            if (now - open.UsedUtc > IdlePart && _parts.TryRemove(id, out _))
                _ = open.Part.AbortAsync().AsTask();   // AbortAsync nunca lanza
    }

    private sealed record OpenPart(Guid Peer, ITargetPart Part)
    {
        public DateTime UsedUtc { get; set; }
    }
}
