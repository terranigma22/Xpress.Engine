using System.Collections.Concurrent;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Lo que pide el otro equipo para empezar un fichero.</summary>
public sealed record AgentPartRequest(string Path, long Length, DateTime LastWriteUtc, VerifyMode Verify);

/// <summary>El parcial abierto, y los que hubo que dejar (si el de siempre no se podía usar).</summary>
public sealed record AgentPartOpened(Guid Id, string Path, IReadOnlyList<string> Abandoned);

/// <summary>Cómo está un disco de este equipo, para el que copia desde otro.</summary>
public sealed record AgentDeviceState(bool Exists, bool Responds, long? Free);

/// <summary>Lo que hay en una carpeta (null si no existe), envuelto para que null viaje como tal.</summary>
public sealed record AgentListing(IReadOnlyList<TargetEntry>? Entries);

/// <summary>Un fichero o carpeta, o null si no existe.</summary>
public sealed record AgentFound(TargetEntry? Entry);

/// <summary>Bytes libres y capacidad de un disco.</summary>
public sealed record AgentSpace(long Free, long Total);

/// <summary>Renombrar dentro del disco.</summary>
public sealed record AgentMove(string From, string To);

/// <summary>Lo que otro equipo está copiando (o acaba de copiar) a un disco de este.</summary>
/// <param name="Device">Id del disco de este equipo.</param>
/// <param name="DeviceName">Su nombre.</param>
/// <param name="File">El fichero que llega ahora, o null.</param>
/// <param name="FileBytes">Lo que ya llegó de ese fichero.</param>
/// <param name="FileLength">Su tamaño.</param>
/// <param name="Files">Ficheros completos en esta tanda.</param>
/// <param name="Bytes">Bytes recibidos en esta tanda.</param>
/// <param name="Active">Está llegando algo ahora.</param>
/// <param name="LastUtc">Lo último que llegó.</param>
public sealed record NetworkIncoming(string Device, string DeviceName, string? File, long FileBytes, long FileLength,
    int Files, long Bytes, bool Active, DateTime LastUtc);

/// <summary>
/// El lado del agente al copiar desde otro equipo: escribe en los discos de este equipo con el
/// driver de carpetas de siempre (<see cref="FileSystemTargetDriver"/>), así que vale todo lo de
/// un disco local: <c>.xpart</c>, verificar, renombrar al final y la marca de sesión. Solo en
/// discos que este equipo enseña (un disco oculto aquí no existe para los demás), y nunca fuera de su raíz.
/// </summary>
public sealed class AgentFiles(DeviceCatalog devices, EventFeed feed)
{
    private static readonly TimeSpan IdlePart = TimeSpan.FromMinutes(10);
    // Una tanda acaba si no llega nada en este tiempo; después se sigue enseñando un rato.
    private static readonly TimeSpan Burst = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);
    private readonly ConcurrentDictionary<Guid, OpenPart> _parts = new();
    private readonly Lock _sync = new();
    private readonly Dictionary<(Guid Peer, string Device), Activity> _activity = [];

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

    public AgentPartOpened Open(Peer peer, string device, FileSystemTargetDriver driver, AgentPartRequest request)
    {
        DropIdle();
        var abandoned = new List<string>();
        var part = driver.OpenPart(new TargetPartRequest(request.Path, request.Length, request.LastWriteUtc, WriteMode.Buffered, request.Verify), abandoned.Add);
        var id = Guid.NewGuid();
        _parts[id] = new OpenPart(peer.Id, part) { UsedUtc = DateTime.UtcNow, Device = device, File = request.Path, Length = request.Length };
        string? started = null;
        lock (_sync)
        {
            var now = DateTime.UtcNow;
            if (!_activity.TryGetValue((peer.Id, device), out var a) || now - a.LastUtc > Burst)
            {
                _activity[(peer.Id, device)] = a = new Activity();
                started = devices.Cached().FirstOrDefault(d => d.Id == device)?.Name ?? device;
            }
            a.LastUtc = now;
        }
        if (started is not null) feed.Note($"{peer.Name} está copiando a {started} por la red", "acc");
        return new AgentPartOpened(id, part.Path, abandoned);
    }

    /// <summary>Llegaron bytes de ese parcial.</summary>
    public void Wrote(Guid peer, Guid id, long bytes)
    {
        if (!_parts.TryGetValue(id, out var open) || open.Peer != peer) return;
        open.Written += bytes;
        lock (_sync)
            if (_activity.TryGetValue((peer, open.Device), out var a))
            {
                a.Bytes += bytes;
                a.LastUtc = DateTime.UtcNow;
            }
    }

    /// <summary>Ese fichero quedó completo en el disco.</summary>
    public void Completed(Guid peer, string device)
    {
        lock (_sync)
            if (_activity.TryGetValue((peer, device), out var a))
            {
                a.Files++;
                a.LastUtc = DateTime.UtcNow;
            }
    }

    /// <summary>Lo que ese equipo copia (o acaba de copiar) a los discos de este.</summary>
    public IReadOnlyList<NetworkIncoming> Incoming(Guid peer)
    {
        var now = DateTime.UtcNow;
        var open = _parts.Values.Where(p => p.Peer == peer).ToList();
        lock (_sync)
            return [.. _activity.Where(a => a.Key.Peer == peer && now - a.Value.LastUtc <= Burst).Select(a =>
            {
                var current = open.Where(p => p.Device == a.Key.Device).OrderByDescending(p => p.UsedUtc).FirstOrDefault();
                var name = devices.Cached().FirstOrDefault(d => d.Id == a.Key.Device)?.Name ?? a.Key.Device;
                return new NetworkIncoming(a.Key.Device, name, current?.File, current?.Written ?? 0, current?.Length ?? 0,
                    a.Value.Files, a.Value.Bytes, current is not null || now - a.Value.LastUtc <= Quiet, a.Value.LastUtc);
            })];
    }

    /// <summary>El parcial de ese equipo, o null.</summary>
    public ITargetPart? Part(Guid peer, Guid id)
    {
        if (!_parts.TryGetValue(id, out var open) || open.Peer != peer) return null;
        open.UsedUtc = DateTime.UtcNow;
        return open.Part;
    }

    /// <summary>Lo quita de los abiertos (completado o abortado), con el disco al que iba.</summary>
    public (ITargetPart Part, string Device)? Close(Guid peer, Guid id) =>
        _parts.TryGetValue(id, out var open) && open.Peer == peer && _parts.TryRemove(id, out _) ? (open.Part, open.Device) : null;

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
        public string Device { get; init; } = "";
        public string File { get; init; } = "";
        public long Length { get; init; }
        public long Written { get; set; }
    }

    private sealed class Activity
    {
        public int Files;
        public long Bytes;
        public DateTime LastUtc;
    }
}
