using System.Net;
using System.Net.Http.Json;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Un disco de otro equipo, tal como lo cuenta su app.</summary>
public sealed record RemoteDevice(string Id, string Name, string Kind, long TotalBytes, long FreeBytes, string Format, string? Model);

/// <summary>Cómo está un equipo emparejado.</summary>
public sealed record PeerState(bool Online, string? Error, int Devices, DateTime? CheckedUtc);

/// <summary>
/// Los discos de los equipos emparejados, como dispositivos de esta app (solo para verlos: la raíz
/// <c>agent://…</c> no es una carpeta y no se engancha como destino). Cada equipo se pregunta en
/// segundo plano: la lista nunca espera a uno que no responde, como <see cref="NetworkShareProvider"/>.
/// </summary>
public sealed class RemoteDeviceProvider(PeerStore store, XpressNetworkOptions options) : IDeviceProvider
{
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, Probe> _probes = [];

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
        }
        catch (Exception e)   // cualquier fallo es «no responde», con su motivo para enseñarlo
        {
            error = PeerHttp.Describe(e, peer.Name);
        }
        lock (_sync)
        {
            probe.Devices = devices;
            probe.Error = error;
            probe.CheckedUtc = DateTime.UtcNow;
            probe.NextUtc = probe.CheckedUtc.Value + options.RefreshInterval;
            probe.Running = false;
        }
    }

    internal static DeviceInfo ToDevice(Peer peer, RemoteDevice d) => new(
        Id: $"agent:{peer.Id:N}|{d.Id}",
        Root: $"agent://{peer.Id:N}/{Uri.EscapeDataString(d.Id)}/",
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
    }
}
