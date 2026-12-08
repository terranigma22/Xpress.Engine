using System.Net;
using System.Net.Http.Json;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Un disco de otro equipo, tal como lo cuenta su app.</summary>
public sealed record RemoteDevice(string Id, string Name, string Kind, long TotalBytes, long FreeBytes, string Format, string? Model);

/// <summary>Cómo está un equipo emparejado.</summary>
public sealed record PeerState(bool Online, string? Error, int Devices, DateTime? CheckedUtc);

/// <summary>
/// Los discos de los equipos emparejados, como dispositivos de esta app: salen visibles y se
/// enganchan como destino con <see cref="DriverFor"/> (la copia va por TLS a la app de ese equipo).
/// Su raíz es una ruta de este equipo que nunca existe (<see cref="RootOf"/>): solo es la clave.
/// Cada equipo se pregunta en segundo plano: la lista nunca espera a uno que no responde, como
/// <see cref="NetworkShareProvider"/>.
/// </summary>
public sealed class RemoteDeviceProvider(PeerStore store, XpressNetworkOptions options) : IDeviceProvider
{
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, Probe> _probes = [];
    private readonly Dictionary<string, string> _labels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string Base = Path.Combine(Path.GetTempPath(), "xpress-remote");

    /// <summary>La raíz local (que nunca existe) de un disco de otro equipo: estable entre sesiones.</summary>
    public static string RootOf(Guid peer, string device) =>
        Path.Combine(Base, peer.ToString("N"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(device)))[..16]);

    /// <summary>¿Es la raíz de un disco de otro equipo (esté o no ahora en la lista)?</summary>
    public static bool IsRemoteRoot(string root) =>
        root.StartsWith(Base + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>¿Es la raíz de un disco de otro equipo que está ahora en la lista?</summary>
    public bool Owns(string root) => Find(root) is not null;

    /// <summary>El driver para copiar a ese disco de otro equipo, o null si no está.</summary>
    public ITargetDriver? DriverFor(string root) =>
        Find(root) is var (peer, device) && store.Find(peer) is { } p
            ? new RemoteTargetDriver(p, device, root, listed: () => Listed(root))
            : null;

    /// <summary>Ese disco tal como salió en la última lista de su equipo, o null si ya no sale.</summary>
    internal RemoteDevice? Listed(string root)
    {
        var now = DateTime.UtcNow;
        lock (_sync)
            foreach (var probe in _probes.Values)
                // Una respuesta que tarda por la wifi no es un equipo que se fue: se da margen.
                if ((probe.Error is null || now - probe.OkUtc < Grace) && probe.Raw.TryGetValue(root, out var d)) return d;
        return null;
    }

    /// <summary>Cuánto se sigue dando por presente un disco cuyo equipo dejó de responder.</summary>
    private TimeSpan Grace => options.RefreshInterval * 3;

    /// <summary>El último nombre que tuvo ese disco de otro equipo («Datos (D:) · ALEX-PC»), aunque ya no esté.</summary>
    public string? LabelOf(string root)
    {
        lock (_sync) return _labels.GetValueOrDefault(root);
    }

    private (Guid Peer, string Device)? Find(string root)
    {
        lock (_sync)
            foreach (var (peer, probe) in _probes)
                foreach (var d in probe.Devices)
                    if (string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase)) return (peer, d.Identity.Values["device"]);
        return null;
    }

    public IReadOnlyList<DeviceInfo> List()
    {
        var peers = store.All;
        var now = DateTime.UtcNow;
        lock (_sync)
        {
            foreach (var gone in _probes.Keys.Where(id => peers.All(p => p.Id != id)).ToList()) _probes.Remove(gone);
            foreach (var peer in peers)
            {
                if (!_probes.TryGetValue(peer.Id, out var probe)) _probes[peer.Id] = probe = new Probe();
                if (probe.Running || now < probe.NextUtc) continue;
                probe.Running = true;
                _ = Task.Run(() => Check(peer, probe));   // nunca lanza: el fallo queda en el estado
            }
            return [.. _probes.Values.SelectMany(p => p.Devices)];
        }
    }

    /// <summary>El estado de ese equipo, o null si aún no se le preguntó.</summary>
    public PeerState? StateOf(Guid id)
    {
        lock (_sync)
            return _probes.TryGetValue(id, out var p) && p.CheckedUtc is not null
                ? new PeerState(p.Error is null, p.Error, p.Devices.Count, p.CheckedUtc)
                : null;
    }

    /// <summary>Que se le vuelva a preguntar ya (se acaba de emparejar o de quitar).</summary>
    public void Refresh(Guid id)
    {
        lock (_sync) if (_probes.TryGetValue(id, out var p)) p.NextUtc = DateTime.MinValue;
    }

    private async Task Check(Peer peer, Probe probe)
    {
        List<DeviceInfo> devices = [];
        Dictionary<string, RemoteDevice> raw = new(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        try
        {
            using var http = PeerHttp.Create(peer.CertificateHash, options.RequestTimeout, token: peer.Token);
            using var response = await http.GetAsync(PeerHttp.Url(peer.Address, peer.Port, "/agent/devices")).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new HttpRequestException(null, null, HttpStatusCode.Unauthorized);
            response.EnsureSuccessStatusCode();
            var remote = await response.Content.ReadFromJsonAsync<List<RemoteDevice>>().ConfigureAwait(false) ?? [];
            devices = [.. remote.Select(d => ToDevice(peer, d))];
            raw = remote.ToDictionary(d => RootOf(peer.Id, d.Id), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e)   // cualquier fallo es «no responde», con su motivo para enseñarlo
        {
            error = PeerHttp.Describe(e, peer.Name);
        }
        lock (_sync)
        {
            if (error is null)
            {
                probe.Raw = raw;
                probe.OkUtc = DateTime.UtcNow;
            }
            probe.Devices = devices;
            foreach (var d in devices) _labels[d.Root] = d.Label ?? d.Root;
            probe.Error = error;
            probe.CheckedUtc = DateTime.UtcNow;
            probe.NextUtc = probe.CheckedUtc.Value + options.RefreshInterval;
            probe.Running = false;
        }
    }

    internal static DeviceInfo ToDevice(Peer peer, RemoteDevice d) => new(
        Id: $"agent:{peer.Id:N}|{d.Id}",
        Root: RootOf(peer.Id, d.Id),
        Label: $"{d.Name} · {peer.Name}",
        Kind: d.Kind switch
        {
            "boot" => DeviceKind.Boot,
            "hdd" => DeviceKind.Internal,
            "external" => DeviceKind.External,
            "memory" => DeviceKind.Memory,
            "cell" => DeviceKind.Phone,
            _ => DeviceKind.Network,
        },
        Bus: DeviceBus.Network,
        IsRemovable: false,
        IsSystem: false,
        FileSystem: d.Format,
        TotalBytes: d.TotalBytes,
        FreeBytes: d.FreeBytes,
        Model: d.Model,
        Identity: DeviceIdentity.Of(("agent", peer.Id.ToString("N")), ("device", d.Id)));

    private sealed class Probe
    {
        public bool Running;
        public DateTime NextUtc;
        public DateTime? CheckedUtc;
        public string? Error;
        public List<DeviceInfo> Devices = [];
        public Dictionary<string, RemoteDevice> Raw = new(StringComparer.OrdinalIgnoreCase);
        public DateTime OkUtc;
    }
}
